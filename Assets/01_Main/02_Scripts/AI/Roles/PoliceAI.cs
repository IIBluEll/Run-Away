using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.AI
{
    internal enum POLICE_STATE
    {
        ENTER,
        SELECT_ROOM,
        CLEAR_ROOM,
        CHASE,
        SEARCH,
        RECHECK
    }

    internal enum CLEAR_ROOM_PHASE
    {
        DOORWAY_CHECK,
        VANTAGE_MOVE,
        VANTAGE_SWEEP,
        RESIDUAL_MOVE,
        RESIDUAL_CHECK,
        CLOSET_INSPECT
    }

    internal sealed class PoliceAI : IHeistRoleBrain
    {
        private const float SWEEP_DURATION = 1.35f;
        private const float RESIDUAL_CHECK_DURATION = 0.9f;
        private const float CLOSET_CHECK_DURATION = 0.95f;
        private const float CLEAR_WALK_SPEED = 2.95f;

        private readonly int ACTOR_ID;
        private readonly ChaseAIConfig CONFIG;
        private readonly ChaseAIMovement MOVEMENT;
        private readonly ChaseAIPerception PERCEPTION;
        private readonly NavMeshAgent AGENT;
        private readonly HeistAIEnvironment MAP;
        private readonly HeistSearch SEARCH;
        private readonly PredictiveSearchBehavior PREDICTIVE_SEARCH;
        private readonly ObservedTargetTracker TARGET_TRACKER;
        private readonly PoliceDispatchSystem DISPATCH;
        private readonly PoliceTeamCoordinator COORDINATOR;
        private readonly Action ON_CAPTURE;
        private readonly HeistDebugLogBuffer LOG_BUFFER;
        private readonly NpcClueMemory CLUE_MEMORY;
        private readonly UtilityDecisionGovernor GOVERNOR = new();
        private readonly List<UtilityCandidate> CANDIDATE_SCRATCH = new(12);

        private POLICE_STATE _state = POLICE_STATE.ENTER;
        private CLEAR_ROOM_PHASE _clearPhase = CLEAR_ROOM_PHASE.DOORWAY_CHECK;
        private int _currentRoomId = -1;
        private int _interruptedRoomId = -1;
        private int _activeCheckPointIndex = -1;
        private float _phaseTimer;
        private Vector3 _sweepBaseForward;
        private bool _firstSweepCompleted;
        private float _nextRadioBroadcastAt;
        private float _nextSearchWeightTickAt;
        private bool _followingSearchSighting;
        private AIHidingSpot _witnessedHidingSpot;

        public int ActorId => ACTOR_ID;
        public HEIST_ROLE Role => HEIST_ROLE.POLICE;
        public POLICE_STATE CurrentState => _state;
        public string StateLabel => _state.ToString();
        public string AlertStageLabel => _firstSweepCompleted ? "RECHECK SWEEP" : "SYSTEMATIC CLEAR";
        public float SuspicionValue => 100f;
        public HeistSearch ActiveSearch => _state == POLICE_STATE.SEARCH && !_followingSearchSighting ? SEARCH : null;
        public HeistClue LatestClue => CLUE_MEMORY.LatestClue;
        public UtilityDecisionGovernor DecisionGovernor => GOVERNOR;
        public SEARCH_END_REASON LastSearchEndReason => PREDICTIVE_SEARCH.LastEndReason;
        public string ExtraDebugLine => COORDINATOR.BuildCompactSummary();

        public string SubStatusLabel
        {
            get
            {
                if (_witnessedHidingSpot != null)
                {
                    return "CHECKING WITNESSED CLOSET";
                }
                if (PREDICTIVE_SEARCH.Suspicious)
                {
                    return "OBSERVE (SIGHT)";
                }
                if (_state == POLICE_STATE.SEARCH && !_followingSearchSighting)
                {
                    return PREDICTIVE_SEARCH.Status;
                }
                if (_state == POLICE_STATE.CLEAR_ROOM && _currentRoomId >= 0)
                {
                    RoomSearchRecord rec = COORDINATOR.GetRoom(_currentRoomId);
                    string roomName = rec != null ? rec.RoomName : "ROOM";
                    int left = rec != null ? rec.UncheckedPoints : 0;
                    return _clearPhase == CLEAR_ROOM_PHASE.CLOSET_INSPECT ? $"CHECK CLOSET ({roomName})" : $"CLEAR {roomName} ({left} left)";
                }
                return _state.ToString();
            }
        }

        public PoliceAI(int actorId, ChaseAIConfig config, ChaseAIMovement movement, ChaseAIPerception perception, NavMeshAgent agent, HeistAIEnvironment map, HeistSearchMap searchMap, PoliceDispatchSystem dispatch, PoliceTeamCoordinator coordinator, GameObject lastSeenMarkerObj, Action onCapture, HeistDebugLogBuffer logBuffer)
        {
            ACTOR_ID = actorId;
            CONFIG = config;
            MOVEMENT = movement;
            PERCEPTION = perception;
            AGENT = agent;
            MAP = map;
            DISPATCH = dispatch;
            COORDINATOR = coordinator;
            ON_CAPTURE = onCapture;
            LOG_BUFFER = logBuffer;
            CLUE_MEMORY = new NpcClueMemory(map.Topology.SectionCount);
            SEARCH = new HeistSearch(searchMap);
            PREDICTIVE_SEARCH = new PredictiveSearchBehavior(config, movement, agent, perception.EyeTrans, SEARCH);
            TARGET_TRACKER = new ObservedTargetTracker(lastSeenMarkerObj);
            _phaseTimer = Time.time + 0.85f;
            _sweepBaseForward = movement.Forward;
            PERCEPTION.DetectionSpeedBonus = 1.35f;
            DISPATCH.PoliceRadioBroadcast += OnPoliceRadioReceivedActioned;
        }

        public void Dispose()
        {
            DISPATCH.PoliceRadioBroadcast -= OnPoliceRadioReceivedActioned;
            COORDINATOR.ReleaseOfficerReservation(ACTOR_ID);
        }

        public void Tick(ChaseAIVisualObservation observation, float deltaTime)
        {
            float now = Time.time;
            CLUE_MEMORY.PurgeExpired(now, deltaTime);
            TARGET_TRACKER.TickObservation(observation, now);
            COORDINATOR.UpdateVisualCheckPoints(ACTOR_ID, PERCEPTION, MAP.Topology.SectionAt(MOVEMENT.Position), now);

            if (_witnessedHidingSpot != null)
            {
                if (observation.HasLineOfSight)
                {
                    _witnessedHidingSpot = null;
                }
                else
                {
                    UpdateWitnessedHidingSpotPursuit(deltaTime, now);
                    return;
                }
            }

            bool wasChasing = _state == POLICE_STATE.CHASE;
            bool wasSearching = _state == POLICE_STATE.SEARCH;
            bool reacquired = TARGET_TRACKER.CanReacquireImmediately(observation, PERCEPTION.EyeTrans.position, wasSearching, now);
            bool lostSearchSighting = _followingSearchSighting && !observation.HasLineOfSight;
            _followingSearchSighting = false;

            if (reacquired || (wasChasing && observation.HasLineOfSight) || observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED)
            {
                TARGET_TRACKER.RefreshRecognitionWindow(now);
                PREDICTIVE_SEARCH.StopReactingToSight();
                if (wasSearching)
                {
                    PREDICTIVE_SEARCH.AbortForReason(SEARCH_END_REASON.DIRECT_SIGHT);
                }
                GOVERNOR.UnlockForEmergencyOrCompletion(now);
                PreserveInterruptedRoomBeforeChase();
                int sightedSec = MAP.Topology.SectionAt(observation.VisiblePosition);
                if (!wasChasing || now >= _nextRadioBroadcastAt)
                {
                    _nextRadioBroadcastAt = now + 1.15f;
                    DISPATCH.ReportFromPolice(ACTOR_ID, observation.VisiblePosition, TARGET_TRACKER.ObservedDirection, sightedSec, now, 0);
                }
                MOVEMENT.RotateTowardsDirection(observation.VisiblePosition - MOVEMENT.Position, CONFIG.AngularSpeed, deltaTime);
                UpdateChase(observation, now);
                return;
            }

            if (wasChasing || lostSearchSighting)
            {
                TARGET_TRACKER.GetPredictionSeed(now, out Vector3 lastSeenPos, out Vector3 dir, out float? speed);
                BeginPredictiveSearch(lastSeenPos, dir, speed, now, "Lost sight during police pursuit");
                TARGET_TRACKER.ShowMarker(lastSeenPos, now);
                return;
            }

            if (PREDICTIVE_SEARCH.ReactToSight(observation, deltaTime, wasSearching))
            {
                _followingSearchSighting = wasSearching;
                if (wasSearching)
                {
                    TARGET_TRACKER.HideMarker();
                }
                return;
            }

            switch (_state)
            {
                case POLICE_STATE.ENTER:
                    UpdateEnter(deltaTime, now);
                    break;
                case POLICE_STATE.SELECT_ROOM:
                    SelectNextRoom(isRecheckPass: false, now);
                    break;
                case POLICE_STATE.CLEAR_ROOM:
                    UpdateClearRoom(deltaTime, now);
                    break;
                case POLICE_STATE.SEARCH:
                    UpdateSearch(deltaTime, observation.HasLineOfSight, now);
                    break;
                case POLICE_STATE.RECHECK:
                    UpdateRecheck(deltaTime, now);
                    break;
            }
        }

        public void OnNoiseHeard(ChaseAIAudioObservation audio)
        {
            if (audio.PerceivedIntensity < 0.18f)
            {
                return;
            }
            float now = Time.time;
            int section = MAP.Topology.SectionAt(audio.NoiseData.Position);
            bool strong = audio.PerceivedIntensity >= CONFIG.StrongNoiseThreshold || audio.NoiseData.NoiseType == NOISE_TYPE.DECOY || audio.NoiseData.NoiseType == NOISE_TYPE.SCREAM || audio.NoiseData.NoiseType == NOISE_TYPE.RUN;
            CLUE_KIND kind = audio.NoiseData.NoiseType switch
            {
                NOISE_TYPE.SCREAM => CLUE_KIND.PANICKED_CIVILIAN,
                NOISE_TYPE.DECOY => CLUE_KIND.DECOY_NOISE,
                _ => strong ? CLUE_KIND.RUNNING_NOISE : CLUE_KIND.WEAK_NOISE
            };
            float duration = strong ? CONFIG.StrongNoiseEvidenceDuration : CONFIG.WeakNoiseEvidenceDuration;
            CLUE_MEMORY.RegisterAudioClue(ACTOR_ID, kind, audio.NoiseData, section, audio.PerceivedIntensity, duration, now, out _);

            RoomSearchRecord heardRoom = COORDINATOR.GetRoom(section);
            if (heardRoom != null)
            {
                heardRoom.LastClueTime = now;
            }
            if (_state == POLICE_STATE.CHASE)
            {
                return;
            }
            if (_state == POLICE_STATE.SEARCH)
            {
                SEARCH.AddEvidence(audio.NoiseData.Position, audio.PerceivedIntensity * 0.7f);
                PREDICTIVE_SEARCH.Hear(audio);
                return;
            }
            if (audio.IsStrongRunningLead(CONFIG) || (strong && audio.PerceivedIntensity >= 0.48f))
            {
                PreserveInterruptedRoomBeforeChase();
                BeginPredictiveSearch(audio.NoiseData.Position, Vector3.zero, null, now, "Strong audio lead");
            }
        }

        public void OnWitnessedTargetHide(AIHidingSpot hidingSpot)
        {
            if (hidingSpot == null)
            {
                return;
            }
            float now = Time.time;
            _witnessedHidingSpot = hidingSpot;
            PREDICTIVE_SEARCH.StopReactingToSight();
            GOVERNOR.UnlockForEmergencyOrCompletion(now);
            PreserveInterruptedRoomBeforeChase();
            MOVEMENT.SetPaused(false);
            int sec = MAP.Topology.SectionAt(hidingSpot.InspectionPosition);
            DISPATCH.ReportFromPolice(ACTOR_ID, hidingSpot.InspectionPosition, Vector3.zero, sec, now, 0);
            MOVEMENT.SetSpeed(CONFIG.ChaseSpeed + 0.3f);
            MOVEMENT.TrySetDestination(hidingSpot.InspectionPosition);
            TransitionTo(POLICE_STATE.CHASE, 0, "Saw intruder enter closet -> pursue closet");
        }

        private void UpdateWitnessedHidingSpotPursuit(float deltaTime, float now)
        {
            AIHidingSpot spot = _witnessedHidingSpot;
            CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
            PREDICTIVE_SEARCH.FaceMovement(deltaTime);
            Vector3 toCloset = spot.InspectionPosition - MOVEMENT.Position;
            toCloset.y = 0f;
            if (status == CHASE_AI_MOVE_STATUS.ARRIVED || (toCloset.sqrMagnitude <= 1.45f * 1.45f &&
                !Physics.Linecast(PERCEPTION.EyeTrans.position, spot.InspectionPosition + Vector3.up * 0.78f, MAP.ObstacleMask, QueryTriggerInteraction.Ignore)))
            {
                _witnessedHidingSpot = null;
                if (PERCEPTION.IsTargetInsideHidingSpot(spot))
                {
                    ON_CAPTURE?.Invoke();
                    return;
                }
                BeginPredictiveSearch(spot.InspectionPosition, Vector3.zero, null, now, "Witnessed closet empty -> search");
                TARGET_TRACKER.ShowMarker(spot.InspectionPosition, now);
                return;
            }
            if (status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.IDLE)
            {
                if (MOVEMENT.TrySetDestination(spot.InspectionPosition) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
                {
                    _witnessedHidingSpot = null;
                    BeginPredictiveSearch(spot.InspectionPosition, Vector3.zero, null, now, "Cannot reach closet -> search");
                }
            }
        }

        private void OnPoliceRadioReceivedActioned(RadioAlertMessage msg)
        {
            if (msg.SenderRole == HEIST_ROLE.POLICE && msg.SenderId == ACTOR_ID)
            {
                return;
            }
            float now = Time.time;
            CLUE_MEMORY.ReceiveRadioClue(msg.SenderId, msg.IncidentId, msg.Position, msg.Direction, msg.SectionId, msg.OccurredTime, now, 14f, 0.90f, msg.Summary, out _);
            if (_state != POLICE_STATE.CHASE && _state != POLICE_STATE.SEARCH && msg.IsDirectSighting && now - msg.OccurredTime <= 2.5f)
            {
                PreserveInterruptedRoomBeforeChase();
                BeginPredictiveSearch(msg.Position, msg.Direction, null, now, $"Radio sighting: {msg.Summary}");
                TARGET_TRACKER.ShowMarker(msg.Position, now);
            }
        }

        private void PreserveInterruptedRoomBeforeChase()
        {
            if (_currentRoomId < 0)
            {
                return;
            }
            RoomSearchRecord rec = COORDINATOR.GetRoom(_currentRoomId);
            if (rec != null && rec.UncheckedPoints > 0)
            {
                _interruptedRoomId = _currentRoomId;
            }
            COORDINATOR.ReleaseOfficerReservation(ACTOR_ID);
            _currentRoomId = -1;
        }

        private void UpdateEnter(float deltaTime, float now)
        {
            float angle = Mathf.Sin(now * 4f) * 32f;
            MOVEMENT.RotateTowardsDirection(Quaternion.AngleAxis(angle, Vector3.up) * _sweepBaseForward, 140f, deltaTime);
            if (now >= _phaseTimer)
            {
                TransitionTo(POLICE_STATE.SELECT_ROOM, 0, "Entry scan done -> select room");
            }
        }

        private void SelectNextRoom(bool isRecheckPass, float now)
        {
            GOVERNOR.ClearEvaluationBuffers();
            CANDIDATE_SCRATCH.Clear();

            if (_interruptedRoomId >= 0)
            {
                RoomSearchRecord interrupted = COORDINATOR.GetRoom(_interruptedRoomId);
                _interruptedRoomId = -1;
                if (interrupted != null && interrupted.UncheckedPoints > 0 && (interrupted.AssignedOfficerId < 0 || interrupted.AssignedOfficerId == ACTOR_ID))
                {
                    if (BeginRoomClear(interrupted.SectionId, resumeMidRoom: true, now, $"Resume interrupted {interrupted.RoomName}"))
                    {
                        return;
                    }
                }
            }

            int reportSection = DISPATCH.LatestSectionId >= 0 ? DISPATCH.LatestSectionId : DISPATCH.InitialSectionId;
            if (MAP.Topology.IsCorridor(reportSection))
            {
                IReadOnlyList<int> connected = MAP.Topology.GetSection(reportSection).ConnectedSections;
                for (int i = 0; i < connected.Count; i++)
                {
                    if (!MAP.Topology.IsCorridor(connected[i]))
                    {
                        reportSection = connected[i];
                        break;
                    }
                }
            }

            float reportFreshness = Mathf.Clamp01(1f - Mathf.Max(0f, now - DISPATCH.LatestOccurredTime) / 45f);
            for (int i = 0; i < COORDINATOR.Rooms.Count; i++)
            {
                RoomSearchRecord room = COORDINATOR.Rooms[i];
                if (room.AssignedOfficerId >= 0 && room.AssignedOfficerId != ACTOR_ID)
                {
                    GOVERNOR.RecordRejected(room.RoomName, "Reserved by teammate");
                    continue;
                }
                if (!isRecheckPass && room.Status == ROOM_SEARCH_STATUS.CLEARED)
                {
                    GOVERNOR.RecordRejected(room.RoomName, "Already CLEARED");
                    continue;
                }
                if (room.Status == ROOM_SEARCH_STATUS.DEFERRED && now < room.DeferredRetryAfter)
                {
                    GOVERNOR.RecordRejected(room.RoomName, "DEFERRED cooldown");
                    continue;
                }

                HeistSectionInfo secInfo = MAP.Topology.GetSection(room.SectionId);
                Vector3 doorPos = secInfo.DoorwayAnchors.Count > 0 ? secInfo.DoorwayAnchors[0] : secInfo.Center;
                if (!HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, doorPos, CONFIG.SampleRadius, out Vector3 sampledDoor, out float pathLen, out _))
                {
                    room.Status = ROOM_SEARCH_STATUS.DEFERRED;
                    room.DeferredRetryAfter = now + 8f;
                    GOVERNOR.RecordRejected(room.RoomName, "Door unreachable -> DEFERRED");
                    continue;
                }

                float score;
                if (!isRecheckPass)
                {
                    float relation = room.SectionId == reportSection ? 1.0f : MAP.Topology.AreRoomNeighborsViaCorridor(room.SectionId, reportSection) ? 0.5f : 0.0f;
                    float relevance = relation * reportFreshness;
                    if (relevance < 0.25f && room.SectionId == DISPATCH.InitialSectionId)
                    {
                        relevance = 0.30f;
                    }
                    float uncheckedRatio = room.TotalPoints > 0 ? room.UncheckedPoints / (float)room.TotalPoints : 1f;
                    score = HeistUtilityMath.ScorePoliceRoom(pathLen, relevance, uncheckedRatio);
                }
                else
                {
                    bool hasNewClue = room.LastClueTime > room.LastClearedTime;
                    float ageSinceClear = float.IsNegativeInfinity(room.LastClearedTime) ? 60f : Mathf.Max(0f, now - room.LastClearedTime);
                    float clueBoost = hasNewClue ? 1.0f : Mathf.Clamp01(ageSinceClear / 50f) * 0.6f;
                    float uncheckedRatio = room.Status == ROOM_SEARCH_STATUS.CLEARED ? 0.5f : 1.0f;
                    score = HeistUtilityMath.ScorePoliceRoom(pathLen, clueBoost, uncheckedRatio);
                }
                CANDIDATE_SCRATCH.Add(new UtilityCandidate((int)POLICE_STATE.CLEAR_ROOM, isRecheckPass ? "RECHECK_ROOM" : "SELECT_ROOM", room.SectionId, sampledDoor, pathLen, 0, score, $"{room.RoomName} ({room.UncheckedPoints}/{room.TotalPoints})"));
            }

            if (GOVERNOR.EvaluateAndDecide(CANDIDATE_SCRATCH, -1, -1, false, now, out UtilityCandidate chosen))
            {
                if (isRecheckPass)
                {
                    RoomSearchRecord rec = COORDINATOR.GetRoom(chosen.TargetId);
                    if (rec != null && rec.Status == ROOM_SEARCH_STATUS.CLEARED)
                    {
                        COORDINATOR.ReopenRoomForRecheck(chosen.TargetId);
                    }
                }
                BeginRoomClear(chosen.TargetId, resumeMidRoom: false, now, $"{chosen.Summary} ({chosen.Score:0.0}pt)");
                return;
            }

            _firstSweepCompleted = true;
            if (_state != POLICE_STATE.RECHECK)
            {
                TransitionTo(POLICE_STATE.RECHECK, 0, "All reachable rooms cleared/deferred -> RECHECK");
                MOVEMENT.SetSpeed(CLEAR_WALK_SPEED);
                MOVEMENT.TrySetDestination(MAP.CorridorHubPosition);
                _phaseTimer = now + 2.5f;
            }
        }

        private bool BeginRoomClear(int roomId, bool resumeMidRoom, float now, string reason)
        {
            RoomSearchRecord room = COORDINATOR.GetRoom(roomId);
            if (room == null)
            {
                return false;
            }
            HeistSectionInfo secInfo = MAP.Topology.GetSection(roomId);
            COORDINATOR.ReserveRoom(roomId, ACTOR_ID);
            _currentRoomId = roomId;
            _activeCheckPointIndex = -1;
            MOVEMENT.SetSpeed(CLEAR_WALK_SPEED);

            bool entranceDone = resumeMidRoom && room.CheckPoints.Count > 0 && room.CheckPoints[0].Definition.Kind == ROOM_CHECKPOINT_KIND.ENTRANCE && room.CheckPoints[0].IsCleared;
            if (!entranceDone)
            {
                Vector3 doorPos = secInfo.DoorwayAnchors.Count > 0 ? secInfo.DoorwayAnchors[0] : secInfo.Center;
                if (MOVEMENT.TrySetDestination(doorPos) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
                {
                    _clearPhase = CLEAR_ROOM_PHASE.DOORWAY_CHECK;
                    TransitionTo(POLICE_STATE.CLEAR_ROOM, 0, reason);
                    return true;
                }
            }
            TransitionTo(POLICE_STATE.CLEAR_ROOM, 0, reason);
            if (AdvanceToBestVantageOrResidual(room, now))
            {
                return true;
            }
            FinishOrDeferRoom(room, now);
            return false;
        }

        private void UpdateClearRoom(float deltaTime, float now)
        {
            RoomSearchRecord room = COORDINATOR.GetRoom(_currentRoomId);
            if (room == null)
            {
                _currentRoomId = -1;
                TransitionTo(POLICE_STATE.SELECT_ROOM, 0, "No active room");
                return;
            }
            if (room.UncheckedPoints == 0)
            {
                COORDINATOR.FinalizeRoomAttempt(_currentRoomId, ACTOR_ID, now);
                _currentRoomId = -1;
                TransitionTo(_firstSweepCompleted ? POLICE_STATE.RECHECK : POLICE_STATE.SELECT_ROOM, 0, $"Room {room.RoomName} CLEARED");
                return;
            }

            switch (_clearPhase)
            {
                case CLEAR_ROOM_PHASE.DOORWAY_CHECK:
                {
                    CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
                    PREDICTIVE_SEARCH.FaceMovement(deltaTime);
                    if (status != CHASE_AI_MOVE_STATUS.MOVING)
                    {
                        if (!AdvanceToBestVantageOrResidual(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                    }
                    break;
                }
                case CLEAR_ROOM_PHASE.VANTAGE_MOVE:
                {
                    CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
                    PREDICTIVE_SEARCH.FaceMovement(deltaTime);
                    if (status == CHASE_AI_MOVE_STATUS.ARRIVED)
                    {
                        _clearPhase = CLEAR_ROOM_PHASE.VANTAGE_SWEEP;
                        _phaseTimer = 0f;
                        _sweepBaseForward = ComputeDirectionTowardMostUnchecked(room);
                    }
                    else if (status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.IDLE)
                    {
                        if (!MoveToNextResidualPoint(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                    }
                    break;
                }
                case CLEAR_ROOM_PHASE.VANTAGE_SWEEP:
                {
                    _phaseTimer += deltaTime;
                    float p = Mathf.Clamp01(_phaseTimer / SWEEP_DURATION);
                    float yaw = p < 0.35f ? Mathf.Lerp(0f, -75f, p / 0.35f) : p < 0.80f ? Mathf.Lerp(-75f, 75f, (p - 0.35f) / 0.45f) : Mathf.Lerp(75f, 0f, (p - 0.80f) / 0.20f);
                    MOVEMENT.RotateTowardsDirection(Quaternion.AngleAxis(yaw, Vector3.up) * _sweepBaseForward, CONFIG.SearchRotationSpeed * 1.4f, deltaTime);
                    if (_phaseTimer >= SWEEP_DURATION && !MoveToNextResidualPoint(room, now))
                    {
                        FinishOrDeferRoom(room, now);
                    }
                    break;
                }
                case CLEAR_ROOM_PHASE.RESIDUAL_MOVE:
                {
                    CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
                    PREDICTIVE_SEARCH.FaceMovement(deltaTime);
                    if (_activeCheckPointIndex < 0 || _activeCheckPointIndex >= room.CheckPoints.Count)
                    {
                        if (!MoveToNextResidualPoint(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                        return;
                    }
                    RoomCheckPointState cp = room.CheckPoints[_activeCheckPointIndex];
                    if (cp.IsCleared)
                    {
                        if (!MoveToNextResidualPoint(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                        return;
                    }
                    if (status == CHASE_AI_MOVE_STATUS.ARRIVED)
                    {
                        _clearPhase = cp.Definition.RequiresInteraction ? CLEAR_ROOM_PHASE.CLOSET_INSPECT : CLEAR_ROOM_PHASE.RESIDUAL_CHECK;
                        _phaseTimer = 0f;
                    }
                    else if (status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.IDLE)
                    {
                        cp.IsBlocked = true;
                        if (!MoveToNextResidualPoint(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                    }
                    break;
                }
                case CLEAR_ROOM_PHASE.RESIDUAL_CHECK:
                {
                    RoomCheckPointState cp = room.CheckPoints[_activeCheckPointIndex];
                    MOVEMENT.RotateTowardsDirection(cp.Definition.Position - MOVEMENT.Position, 220f, deltaTime);
                    _phaseTimer += deltaTime;
                    if (cp.IsCleared || _phaseTimer >= RESIDUAL_CHECK_DURATION)
                    {
                        cp.IsBlocked = !cp.IsCleared;
                        if (!MoveToNextResidualPoint(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                    }
                    break;
                }
                case CLEAR_ROOM_PHASE.CLOSET_INSPECT:
                {
                    RoomCheckPointState cp = room.CheckPoints[_activeCheckPointIndex];
                    AIHidingSpot hidingSpot = cp.Definition.HidingSpot;
                    Vector3 lookCloset = hidingSpot != null ? hidingSpot.transform.position - MOVEMENT.Position : MOVEMENT.Forward;
                    MOVEMENT.RotateTowardsDirection(lookCloset, 220f, deltaTime);
                    _phaseTimer += deltaTime;
                    if (_phaseTimer >= CLOSET_CHECK_DURATION)
                    {
                        bool canInspect = hidingSpot != null && (hidingSpot.InspectionPosition - MOVEMENT.Position).sqrMagnitude <= 1.21f &&
                            !Physics.Linecast(PERCEPTION.EyeTrans.position, hidingSpot.InspectionPosition + Vector3.up * 0.78f, MAP.ObstacleMask, QueryTriggerInteraction.Ignore);
                        cp.IsBlocked = !canInspect;
                        if (canInspect)
                        {
                            cp.IsCleared = true;
                            cp.LastCheckedTime = now;
                            cp.CheckedByOfficerId = ACTOR_ID;
                            if (PERCEPTION.IsTargetInsideHidingSpot(hidingSpot))
                            {
                                ON_CAPTURE?.Invoke();
                                return;
                            }
                        }
                        if (!MoveToNextResidualPoint(room, now))
                        {
                            FinishOrDeferRoom(room, now);
                        }
                    }
                    break;
                }
            }
        }

        private Vector3 ComputeDirectionTowardMostUnchecked(RoomSearchRecord room)
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int i = 0; i < room.CheckPoints.Count; i++)
            {
                if (!room.CheckPoints[i].IsCleared)
                {
                    Vector3 dir = room.CheckPoints[i].Definition.Position - MOVEMENT.Position;
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 0.01f)
                    {
                        sum += dir.normalized;
                        count++;
                    }
                }
            }
            return count > 0 && sum.sqrMagnitude > 0.01f ? sum.normalized : MOVEMENT.Forward;
        }

        private bool AdvanceToBestVantageOrResidual(RoomSearchRecord room, float now)
        {
            int bestVisibleCount = 0;
            Vector3 bestPoint = Vector3.zero;
            float bestDist = float.PositiveInfinity;
            for (int i = 0; i < SEARCH.Points.Count; i++)
            {
                if (SEARCH.Map.GetPointSection(i) != room.SectionId)
                {
                    continue;
                }
                Vector3 candidate = SEARCH.Points[i];
                Vector3 eye = candidate + Vector3.up * 0.78f;
                int visibleUnchecked = 0;
                for (int c = 0; c < room.CheckPoints.Count; c++)
                {
                    RoomCheckPointState cp = room.CheckPoints[c];
                    if (cp.IsCleared || cp.Definition.RequiresInteraction)
                    {
                        continue;
                    }
                    Vector3 toCp = (cp.Definition.Position + Vector3.up * 0.35f) - eye;
                    float dist = toCp.magnitude;
                    if (dist <= PoliceTeamCoordinator.ROOM_CHECK_SIGHT_RANGE && (dist <= 0.2f || !Physics.Raycast(eye, toCp / dist, dist, MAP.ObstacleMask, QueryTriggerInteraction.Ignore)))
                    {
                        visibleUnchecked++;
                    }
                }
                if (visibleUnchecked <= 0)
                {
                    continue;
                }
                float d = Vector3.Distance(candidate, MOVEMENT.Position);
                if (visibleUnchecked > bestVisibleCount || (visibleUnchecked == bestVisibleCount && d < bestDist))
                {
                    if (HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, candidate, CONFIG.SampleRadius, out Vector3 sampled, out float pathLen, out _) &&
                        (visibleUnchecked > bestVisibleCount || pathLen < bestDist))
                    {
                        bestVisibleCount = visibleUnchecked;
                        bestPoint = sampled;
                        bestDist = pathLen;
                    }
                }
            }
            if (bestVisibleCount > 0 && MOVEMENT.TrySetDestination(bestPoint) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                _clearPhase = CLEAR_ROOM_PHASE.VANTAGE_MOVE;
                return true;
            }
            return MoveToNextResidualPoint(room, now);
        }

        private bool MoveToNextResidualPoint(RoomSearchRecord room, float now)
        {
            int bestIndex = -1;
            Vector3 bestDest = Vector3.zero;
            float bestLen = float.PositiveInfinity;
            Vector3 roomCenter = MAP.Topology.GetSectionCenter(room.SectionId);
            for (int i = 0; i < room.CheckPoints.Count; i++)
            {
                RoomCheckPointState cp = room.CheckPoints[i];
                if (cp.IsCleared || cp.IsBlocked)
                {
                    continue;
                }
                Vector3 target = cp.Definition.Position;
                if (!HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, target, CONFIG.SampleRadius, out Vector3 sampled, out float pathLen, out _))
                {
                    Vector3 fallback = Vector3.MoveTowards(target, roomCenter, 1.15f);
                    if (cp.Definition.RequiresInteraction || !HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, fallback, CONFIG.SampleRadius, out sampled, out pathLen, out _))
                    {
                        cp.IsBlocked = true;
                        continue;
                    }
                }
                if (pathLen < bestLen)
                {
                    bestLen = pathLen;
                    bestDest = sampled;
                    bestIndex = i;
                }
            }
            if (bestIndex < 0)
            {
                return false;
            }
            MOVEMENT.SetSpeed(CLEAR_WALK_SPEED);
            if (MOVEMENT.TrySetDestination(bestDest) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                room.CheckPoints[bestIndex].IsBlocked = true;
                return MoveToNextResidualPoint(room, now);
            }
            _activeCheckPointIndex = bestIndex;
            _clearPhase = CLEAR_ROOM_PHASE.RESIDUAL_MOVE;
            return true;
        }

        private void FinishOrDeferRoom(RoomSearchRecord room, float now)
        {
            COORDINATOR.FinalizeRoomAttempt(room.SectionId, ACTOR_ID, now);
            string outcome = room.Status == ROOM_SEARCH_STATUS.CLEARED ? "CLEARED" : "DEFERRED (blocked point)";
            _currentRoomId = -1;
            TransitionTo(_firstSweepCompleted ? POLICE_STATE.RECHECK : POLICE_STATE.SELECT_ROOM, 0, $"{room.RoomName} -> {outcome}");
        }

        private void UpdateRecheck(float deltaTime, float now)
        {
            CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
            if (status == CHASE_AI_MOVE_STATUS.MOVING)
            {
                PREDICTIVE_SEARCH.FaceMovement(deltaTime);
            }
            else
            {
                float yaw = Mathf.Sin(now * 2.2f) * 45f;
                MOVEMENT.RotateTowardsDirection(Quaternion.AngleAxis(yaw * deltaTime, Vector3.up) * MOVEMENT.Forward, 110f, deltaTime);
            }
            if (now >= _phaseTimer)
            {
                _phaseTimer = now + 1.5f;
                SelectNextRoom(isRecheckPass: true, now);
            }
        }

        private void UpdateChase(ChaseAIVisualObservation observation, float now)
        {
            bool entering = _state != POLICE_STATE.CHASE;
            if (entering)
            {
                TransitionTo(POLICE_STATE.CHASE, 0, "Intruder sighted");
                TARGET_TRACKER.ResetRepathTimer();
                MOVEMENT.SetPaused(false);
            }
            TARGET_TRACKER.ExecuteChaseStep(observation, MOVEMENT, CONFIG, CONFIG.ChaseSpeed + 0.3f, entering, now, ON_CAPTURE);
        }

        private void BeginPredictiveSearch(Vector3 position, Vector3 direction, float? observedSpeed, float now, string reason)
        {
            MOVEMENT.SetPaused(false);
            SEARCH.Begin(position, direction, observedSpeed);
            PREDICTIVE_SEARCH.Begin(position, direction, enforceTimeLimit: true, maxDurationSeconds: 18f);
            _nextSearchWeightTickAt = now;
            TransitionTo(POLICE_STATE.SEARCH, 0, reason);
        }

        private void UpdateSearch(float deltaTime, bool hasLineOfSight, float now)
        {
            if (now >= _nextSearchWeightTickAt)
            {
                SEARCH.UpdateWeights(PERCEPTION.EyeTrans.position, MOVEMENT.Forward, CONFIG, !hasLineOfSight);
                _nextSearchWeightTickAt = now + 0.10f;
            }
            if (!PREDICTIVE_SEARCH.Tick(deltaTime, hasLineOfSight))
            {
                MOVEMENT.Stop();
                GOVERNOR.UnlockForEmergencyOrCompletion(now);
                string resumeNote = _interruptedRoomId >= 0 ? $"Search ended ({PREDICTIVE_SEARCH.LastEndReason}) -> resume room#{_interruptedRoomId}" : $"Search ended ({PREDICTIVE_SEARCH.LastEndReason}) -> select room";
                TransitionTo(_firstSweepCompleted && _interruptedRoomId < 0 ? POLICE_STATE.RECHECK : POLICE_STATE.SELECT_ROOM, 0, resumeNote);
                SelectNextRoom(isRecheckPass: _firstSweepCompleted && _interruptedRoomId < 0, now);
            }
        }

        private void TransitionTo(POLICE_STATE next, int clueId, string reason)
        {
            string prev = _state.ToString();
            _state = next;
            LOG_BUFFER?.Record($"POLICE#{ACTOR_ID}", prev, next.ToString(), clueId, reason);
        }
    }
}
