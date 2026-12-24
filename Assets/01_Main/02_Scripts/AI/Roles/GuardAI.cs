using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.AI
{
    internal enum GUARD_ALERT_STAGE
    {
        NORMAL,
        SUSPICIOUS,
        ALERT,
        CONFIRMED
    }

    internal enum GUARD_STATE
    {
        PATROL,
        OBSERVE,
        INVESTIGATE,
        CHASE,
        SEARCH,
        ALERT_PATROL
    }

    internal sealed class GuardAI : IHeistRoleBrain
    {
        private const float SUSPICION_DECAY_DELAY = 5.0f;
        private const float SUSPICION_DECAY_PER_SEC = 4.0f;
        private const float PATROL_BASELINE_SCORE = 35.0f;
        private const float ALERT_PATROL_SPEED = 3.0f;
        private const float INSPECT_SWEEP_DURATION = 1.45f;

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
        private readonly IReadOnlyList<CivilianAI> CIVILIANS;
        private readonly Action ON_CAPTURE;
        private readonly HeistDebugLogBuffer LOG_BUFFER;
        private readonly NpcClueMemory CLUE_MEMORY;
        private readonly UtilityDecisionGovernor GOVERNOR = new();
        private readonly List<UtilityCandidate> CANDIDATE_SCRATCH = new(16);
        private readonly Vector3[] PATROL_ROUTE;
        private readonly List<(int SpotId, Vector3 Position, int SectionId, string Label, bool IsValuable)> ALERT_ANCHORS = new();
        private readonly Dictionary<int, float> ALERT_ANCHOR_VISITED_AT = new();
        private readonly HashSet<int> PENDING_VALUABLE_CHECKS = new();
        private readonly bool CONFIRM_MANAGED_LOSS;

        private GUARD_ALERT_STAGE _alertStage = GUARD_ALERT_STAGE.NORMAL;
        private GUARD_STATE _state = GUARD_STATE.PATROL;
        private float _suspicion;
        private bool _hasReportedIntrusion;
        private float _lastInvestigationEndTime = float.NegativeInfinity;
        private int _patrolIndex;
        private float _patrolWaitUntil;
        private bool _patrolMoving;
        private Vector3 _observeTarget;
        private float _observeEndsAt;
        private int _activeTargetId = -1;
        private int _activeClueId;
        private Vector3 _activeCluePosition;
        private float _nextInvestigationRetargetAt;
        private bool _inspectingAtTarget;
        private float _inspectTimer;
        private Vector3 _inspectBaseForward;
        private float _nextRadioUpdateAt;
        private float _nextSearchWeightTickAt;
        private bool _followingSearchSighting;
        private AIHidingSpot _witnessedHidingSpot;

        public int ActorId => ACTOR_ID;
        public HEIST_ROLE Role => HEIST_ROLE.GUARD;
        public GUARD_ALERT_STAGE AlertStage => _alertStage;
        public GUARD_STATE CurrentState => _state;
        public string StateLabel => _state.ToString();
        public string AlertStageLabel => $"{_alertStage} ({_suspicion:0})";
        public float SuspicionValue => _suspicion;
        public HeistSearch ActiveSearch => _state == GUARD_STATE.SEARCH && !_followingSearchSighting ? SEARCH : null;
        public HeistClue LatestClue => CLUE_MEMORY.LatestClue;
        public UtilityDecisionGovernor DecisionGovernor => GOVERNOR;
        public SEARCH_END_REASON LastSearchEndReason => PREDICTIVE_SEARCH.LastEndReason;
        public float RemainingCommitTime => _state == GUARD_STATE.SEARCH ? PREDICTIVE_SEARCH.RemainingCommitTime : GOVERNOR.RemainingLockTime;
        public string ExtraDebugLine => $"StrongEv: {CLUE_MEMORY.DistinctStrongEvidenceCount} | Lock: {RemainingCommitTime:0.00}s | End: {PREDICTIVE_SEARCH.LastEndReason}";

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
                if (_state == GUARD_STATE.SEARCH && !_followingSearchSighting)
                {
                    return PREDICTIVE_SEARCH.Status;
                }
                if (_state == GUARD_STATE.INVESTIGATE)
                {
                    return _inspectingAtTarget ? "INSPECTING" : "APPROACHING CLUE";
                }
                return _state.ToString();
            }
        }

        public GuardAI(int actorId, ChaseAIConfig config, ChaseAIMovement movement, ChaseAIPerception perception, NavMeshAgent agent, HeistAIEnvironment map, HeistSearchMap searchMap, Vector3[] patrolRoute, PoliceDispatchSystem dispatch, IReadOnlyList<CivilianAI> civilians, GameObject lastSeenMarkerObj, Action onCapture, HeistDebugLogBuffer logBuffer, bool confirmManagedLoss = false)
        {
            ACTOR_ID = actorId;
            CONFIG = config;
            MOVEMENT = movement;
            PERCEPTION = perception;
            AGENT = agent;
            MAP = map;
            PATROL_ROUTE = patrolRoute;
            DISPATCH = dispatch;
            CIVILIANS = civilians;
            ON_CAPTURE = onCapture;
            LOG_BUFFER = logBuffer;
            CONFIRM_MANAGED_LOSS = confirmManagedLoss;
            CLUE_MEMORY = new NpcClueMemory(map.Topology.SectionCount);
            SEARCH = new HeistSearch(searchMap);
            PREDICTIVE_SEARCH = new PredictiveSearchBehavior(config, movement, agent, perception.EyeTrans, SEARCH);
            TARGET_TRACKER = new ObservedTargetTracker(lastSeenMarkerObj);
            BuildAlertPatrolAnchors();
            DISPATCH.GuardRadioBroadcast += OnRadioReceivedActioned;
        }

        public void Dispose()
        {
            DISPATCH.GuardRadioBroadcast -= OnRadioReceivedActioned;
        }

        private void BuildAlertPatrolAnchors()
        {
            int spotId = 1000;
            for (int i = 0; i < MAP.EvidenceObjects.Count; i++)
            {
                EvidenceObject ev = MAP.EvidenceObjects[i];
                if (ev.BaselineHasValuable)
                {
                    ALERT_ANCHORS.Add((spotId, ev.InspectStandPosition, ev.SectionId, $"Valuable:{ev.Label}", true));
                    ALERT_ANCHOR_VISITED_AT[spotId] = -30f;
                    spotId++;
                }
            }
            for (int s = 0; s < MAP.Topology.Sections.Count; s++)
            {
                HeistSectionInfo sec = MAP.Topology.Sections[s];
                if (!sec.IsCorridor && sec.DoorwayAnchors.Count > 0)
                {
                    ALERT_ANCHORS.Add((spotId, sec.DoorwayAnchors[0], sec.Id, $"Door:{sec.Name}", false));
                    ALERT_ANCHOR_VISITED_AT[spotId] = -20f;
                    spotId++;
                }
            }
        }

        public void Tick(ChaseAIVisualObservation observation, float deltaTime)
        {
            float now = Time.time;
            PERCEPTION.DetectionSpeedBonus = _alertStage >= GUARD_ALERT_STAGE.ALERT ? 1.35f : 1.0f;
            CLUE_MEMORY.PurgeExpired(now, deltaTime);
            TARGET_TRACKER.TickObservation(observation, now);
            ScanEnvironmentAndResidents(now);
            UpdateSuspicionDecay(deltaTime, now);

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

            bool wasChasing = _state == GUARD_STATE.CHASE;
            bool wasSearching = _state == GUARD_STATE.SEARCH;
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
                int sec = MAP.Topology.SectionAt(observation.VisiblePosition);
                ConfirmIntrusion(observation.VisiblePosition, TARGET_TRACKER.ObservedDirection, sec, now, isDirectSight: true, incidentId: 0, reason: "Direct visual confirmation");
                MOVEMENT.RotateTowardsDirection(observation.VisiblePosition - MOVEMENT.Position, CONFIG.AngularSpeed, deltaTime);
                UpdateChase(observation, now);
                return;
            }

            if (wasChasing || lostSearchSighting)
            {
                TARGET_TRACKER.GetPredictionSeed(now, out Vector3 lastSeenPos, out Vector3 dir, out float? speed);
                BeginPredictiveSearch(lastSeenPos, dir, speed, now, "Lost line of sight");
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
                else if (_state != GUARD_STATE.SEARCH && _state != GUARD_STATE.OBSERVE)
                {
                    TransitionTo(GUARD_STATE.OBSERVE, 0, "Suspicious visual glimpse");
                    _observeTarget = observation.VisiblePosition;
                    _observeEndsAt = now + 1.15f;
                }
                return;
            }

            if (_state == GUARD_STATE.SEARCH)
            {
                UpdateSearch(deltaTime, observation.HasLineOfSight, now);
                return;
            }
            if (_state == GUARD_STATE.OBSERVE)
            {
                UpdateObserve(deltaTime, now);
                return;
            }

            bool actionCompletedOrInvalid = StepActiveNonEmergencyAction(deltaTime, now);
            bool finishingInspection = _state == GUARD_STATE.INVESTIGATE && _inspectingAtTarget;
            if (!finishingInspection && GOVERNOR.IsReadyToEvaluate(now, actionCompletedOrInvalid))
            {
                EvaluateAndSelectUtilityAction(actionCompletedOrInvalid, now);
            }
        }

        public void OnNoiseHeard(ChaseAIAudioObservation audio)
        {
            if (audio.PerceivedIntensity < 0.16f)
            {
                return;
            }
            float now = Time.time;
            int section = MAP.Topology.SectionAt(audio.NoiseData.Position);
            CLUE_KIND kind;
            float duration;
            if (audio.NoiseData.NoiseType == NOISE_TYPE.SCREAM)
            {
                kind = CLUE_KIND.PANICKED_CIVILIAN;
                duration = 25f;
            }
            else if (audio.NoiseData.NoiseType == NOISE_TYPE.DECOY)
            {
                kind = CLUE_KIND.DECOY_NOISE;
                duration = CONFIG.StrongNoiseEvidenceDuration;
            }
            else if (audio.NoiseData.NoiseType == NOISE_TYPE.RUN || audio.PerceivedIntensity >= CONFIG.StrongNoiseThreshold)
            {
                kind = CLUE_KIND.RUNNING_NOISE;
                duration = CONFIG.StrongNoiseEvidenceDuration;
            }
            else
            {
                kind = CLUE_KIND.WEAK_NOISE;
                duration = CONFIG.WeakNoiseEvidenceDuration;
            }

            HeistClue clue = CLUE_MEMORY.RegisterAudioClue(ACTOR_ID, kind, audio.NoiseData, section, audio.PerceivedIntensity, duration, now, out float suspicionGain);
            if (suspicionGain > 0f)
            {
                ApplySuspicionGain(suspicionGain, clue.Position, section, clue.RootIncidentId, now);
            }
            if (_state == GUARD_STATE.CHASE)
            {
                return;
            }
            if (_state == GUARD_STATE.SEARCH)
            {
                SEARCH.AddEvidence(audio.NoiseData.Position, audio.PerceivedIntensity * 0.65f);
                PREDICTIVE_SEARCH.Hear(audio);
                return;
            }
            if (_state == GUARD_STATE.PATROL && audio.NoiseData.NoiseType == NOISE_TYPE.RUN && suspicionGain > 0f)
            {
                GOVERNOR.UnlockForEmergencyOrCompletion(now);
            }
            if (kind == CLUE_KIND.WEAK_NOISE && _state == GUARD_STATE.PATROL)
            {
                MOVEMENT.SetPaused(true);
                _observeTarget = audio.NoiseData.Position;
                _observeEndsAt = now + 1.1f;
                TransitionTo(GUARD_STATE.OBSERVE, clue.ClueId, "Heard faint sound -> turn head");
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
            MOVEMENT.SetPaused(false);
            int sec = MAP.Topology.SectionAt(hidingSpot.InspectionPosition);
            ConfirmIntrusion(hidingSpot.InspectionPosition, Vector3.zero, sec, now, isDirectSight: true, incidentId: 0, reason: "Saw intruder enter closet");
            MOVEMENT.SetSpeed(CONFIG.ChaseSpeed);
            MOVEMENT.TrySetDestination(hidingSpot.InspectionPosition);
            TransitionTo(GUARD_STATE.CHASE, 0, "Witnessed closet hide -> pursue closet");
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

        private void OnRadioReceivedActioned(RadioAlertMessage msg)
        {
            if (msg.SenderRole == HEIST_ROLE.GUARD && msg.SenderId == ACTOR_ID)
            {
                return;
            }
            float now = Time.time;
            HeistClue clue = CLUE_MEMORY.ReceiveRadioClue(msg.SenderId, msg.IncidentId, msg.Position, msg.Direction, msg.SectionId, msg.OccurredTime, now, 14f, 0.92f, msg.Summary, out _);
            if (msg.ConfirmsIntrusion)
            {
                _hasReportedIntrusion = true;
                if (_alertStage != GUARD_ALERT_STAGE.CONFIRMED)
                {
                    _alertStage = GUARD_ALERT_STAGE.CONFIRMED;
                    _suspicion = 100f;
                    LOG_BUFFER?.Record($"GUARD#{ACTOR_ID}", "ALERT", "CONFIRMED", clue?.ClueId ?? 0, msg.Summary);
                }
            }
            if (_state != GUARD_STATE.CHASE && clue != null)
            {
                GOVERNOR.UnlockForEmergencyOrCompletion(now);
                BeginPredictiveSearch(msg.Position, msg.Direction, null, now, $"Radio: {msg.Summary}");
                TARGET_TRACKER.ShowMarker(msg.Position, now);
            }
        }

        private void ScanEnvironmentAndResidents(float now)
        {
            for (int i = 0; i < MAP.EvidenceObjects.Count; i++)
            {
                EvidenceObject ev = MAP.EvidenceObjects[i];
                if (!PERCEPTION.CanSeePoint(ev.ObservePosition))
                {
                    continue;
                }
                if (ev.HasOpenDrawerAnomaly)
                {
                    HeistClue drawerClue = CLUE_MEMORY.TryRegisterEnvironmentTrace(ACTOR_ID, ev, CLUE_KIND.OPEN_DRAWER, ev.OpenRevision, ev.OpenIncidentId, now, out float gain);
                    if (drawerClue != null)
                    {
                        if (gain > 0f)
                        {
                            ApplySuspicionGain(gain, ev.ObservePosition, ev.SectionId, ev.OpenIncidentId, now);
                        }
                        QueueRoomValuableVerification(ev.SectionId);
                    }
                }
                if (ev.IsMissingValuableExternallyVisible)
                {
                    float maxSeeDist = ev.ValuableInsideDrawer ? 3.2f : CONFIG.SightRange;
                    if (PERCEPTION.CanSeePoint(ev.ObservePosition, maxSeeDist))
                    {
                        HeistClue missingClue = CLUE_MEMORY.TryRegisterEnvironmentTrace(ACTOR_ID, ev, CLUE_KIND.MISSING_VALUABLE, ev.MissingRevision, ev.MissingIncidentId, now, out float gain);
                        if (missingClue != null)
                        {
                            PENDING_VALUABLE_CHECKS.Remove(ev.ObjectId);
                            HandleManagedLoss(ev, gain, now);
                        }
                    }
                }
            }

            if (CIVILIANS == null)
            {
                return;
            }
            for (int i = 0; i < CIVILIANS.Count; i++)
            {
                CivilianAI civ = CIVILIANS[i];
                if (!civ.IsInCrisisState || !PERCEPTION.CanSeePoint(civ.Position + Vector3.up * 0.7f))
                {
                    continue;
                }
                HeistClue panicClue = CLUE_MEMORY.RegisterPanickedCivilianSighting(ACTOR_ID, civ.ActorId, civ.CrisisIncidentId, civ.Position, MAP.Topology.SectionAt(civ.Position), now, out float gain);
                if (panicClue != null)
                {
                    if (gain > 0f)
                    {
                        ApplySuspicionGain(gain, civ.Position, panicClue.SectionId, civ.CrisisIncidentId, now);
                    }
                    if (civ.HasFreshThreatTestimony)
                    {
                        CLUE_MEMORY.ReceiveRadioClue(civ.ActorId, civ.CrisisIncidentId, civ.LastSightPosition, Vector3.zero, civ.LastSightSection, civ.LastSightTime, now, 16f, 0.88f, "Resident testimony", out _);
                    }
                }
            }
        }

        private void QueueRoomValuableVerification(int sectionId)
        {
            for (int i = 0; i < MAP.EvidenceObjects.Count; i++)
            {
                EvidenceObject ev = MAP.EvidenceObjects[i];
                if (ev.SectionId == sectionId && ev.BaselineHasValuable)
                {
                    PENDING_VALUABLE_CHECKS.Add(ev.ObjectId);
                }
            }
        }

        private void ApplySuspicionGain(float gain, Vector3 cluePos, int sectionId, int incidentId, float now)
        {
            if (_alertStage == GUARD_ALERT_STAGE.CONFIRMED)
            {
                return;
            }
            _suspicion += gain;
            if (_suspicion >= 100f && CLUE_MEMORY.DistinctStrongEvidenceCount >= 2)
            {
                ConfirmIntrusion(cluePos, Vector3.zero, sectionId, now, isDirectSight: false, incidentId, "Cumulative strong evidence");
                return;
            }
            _suspicion = Mathf.Min(_suspicion, 99f);
            if (_suspicion >= 40f && _alertStage < GUARD_ALERT_STAGE.ALERT)
            {
                _alertStage = GUARD_ALERT_STAGE.ALERT;
            }
            else if (_suspicion >= 10f && _alertStage < GUARD_ALERT_STAGE.SUSPICIOUS)
            {
                _alertStage = GUARD_ALERT_STAGE.SUSPICIOUS;
            }
        }

        private void HandleManagedLoss(EvidenceObject evidence, float gain, float now)
        {
            if (CONFIRM_MANAGED_LOSS && _alertStage != GUARD_ALERT_STAGE.CONFIRMED)
            {
                ConfirmIntrusion(evidence.ObservePosition, Vector3.zero, evidence.SectionId, now, isDirectSight: false, evidence.MissingIncidentId, "Confirmed missing valuable");
            }
            else if (gain > 0f)
            {
                ApplySuspicionGain(gain, evidence.ObservePosition, evidence.SectionId, evidence.MissingIncidentId, now);
            }
        }

        private void UpdateSuspicionDecay(float deltaTime, float now)
        {
            if (_alertStage == GUARD_ALERT_STAGE.CONFIRMED || _state == GUARD_STATE.CHASE || _state == GUARD_STATE.SEARCH || _state == GUARD_STATE.INVESTIGATE || _suspicion <= 0f)
            {
                return;
            }
            float lastActivity = Mathf.Max(_lastInvestigationEndTime, CLUE_MEMORY.LastNewClueTime);
            if (float.IsNegativeInfinity(lastActivity))
            {
                lastActivity = 0f;
            }
            if (now - lastActivity < SUSPICION_DECAY_DELAY)
            {
                return;
            }
            _suspicion = Mathf.Max(0f, _suspicion - SUSPICION_DECAY_PER_SEC * deltaTime);
            if (_alertStage == GUARD_ALERT_STAGE.ALERT && _suspicion < 30f)
            {
                _alertStage = GUARD_ALERT_STAGE.SUSPICIOUS;
            }
            if (_alertStage == GUARD_ALERT_STAGE.SUSPICIOUS && _suspicion < 5f)
            {
                _alertStage = GUARD_ALERT_STAGE.NORMAL;
            }
        }

        private void ConfirmIntrusion(Vector3 position, Vector3 direction, int sectionId, float now, bool isDirectSight, int incidentId, string reason)
        {
            bool firstConfirmation = _alertStage != GUARD_ALERT_STAGE.CONFIRMED;
            _alertStage = GUARD_ALERT_STAGE.CONFIRMED;
            _suspicion = 100f;
            CLUE_MEMORY.BoostSectionHazard(sectionId, 0.75f);
            if (!_hasReportedIntrusion)
            {
                _hasReportedIntrusion = true;
                DISPATCH.ReportFromGuard(ACTOR_ID, position, direction, sectionId, now, isDirectSight, incidentId);
                LOG_BUFFER?.Record($"GUARD#{ACTOR_ID}", "REPORT", "DISPATCHED", incidentId, reason);
            }
            else if (isDirectSight && now >= _nextRadioUpdateAt)
            {
                _nextRadioUpdateAt = now + 1.25f;
                DISPATCH.ReportFromGuard(ACTOR_ID, position, direction, sectionId, now, true, incidentId);
            }
            else if (firstConfirmation)
            {
                LOG_BUFFER?.Record($"GUARD#{ACTOR_ID}", "STAGE", "CONFIRMED", incidentId, reason);
            }
        }

        private void UpdateChase(ChaseAIVisualObservation observation, float now)
        {
            bool entering = _state != GUARD_STATE.CHASE;
            if (entering)
            {
                TransitionTo(GUARD_STATE.CHASE, 0, "Direct target lock");
                TARGET_TRACKER.ResetRepathTimer();
                _inspectingAtTarget = false;
                MOVEMENT.SetPaused(false);
            }
            TARGET_TRACKER.ExecuteChaseStep(observation, MOVEMENT, CONFIG, CONFIG.ChaseSpeed, entering, now, ON_CAPTURE);
        }

        private void BeginPredictiveSearch(Vector3 position, Vector3 direction, float? observedSpeed, float now, string reason)
        {
            _inspectingAtTarget = false;
            MOVEMENT.SetPaused(false);
            float episodeDuration = _alertStage == GUARD_ALERT_STAGE.CONFIRMED ? 20f : 16f;
            SEARCH.Begin(position, direction, observedSpeed);
            PREDICTIVE_SEARCH.Begin(position, direction, enforceTimeLimit: true, maxDurationSeconds: episodeDuration);
            _nextSearchWeightTickAt = now;
            TransitionTo(GUARD_STATE.SEARCH, 0, reason);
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
                _lastInvestigationEndTime = now;
                GOVERNOR.UnlockForEmergencyOrCompletion(now);
                _activeTargetId = -1;
                if (_alertStage == GUARD_ALERT_STAGE.CONFIRMED)
                {
                    TransitionTo(GUARD_STATE.ALERT_PATROL, 0, $"Search ended ({PREDICTIVE_SEARCH.LastEndReason}) -> alert patrol");
                }
                else
                {
                    TransitionTo(GUARD_STATE.PATROL, 0, $"Search ended ({PREDICTIVE_SEARCH.LastEndReason}) -> resume patrol");
                }
                EvaluateAndSelectUtilityAction(forceImmediate: true, now);
            }
        }

        private void UpdateObserve(float deltaTime, float now)
        {
            MOVEMENT.SetPaused(true);
            MOVEMENT.RotateTowardsDirection(_observeTarget - MOVEMENT.Position, CONFIG.VisualSuspicionRotationSpeed, deltaTime);
            if (now >= _observeEndsAt)
            {
                MOVEMENT.SetPaused(false);
                GOVERNOR.UnlockForEmergencyOrCompletion(now);
                TransitionTo(_alertStage == GUARD_ALERT_STAGE.CONFIRMED ? GUARD_STATE.ALERT_PATROL : GUARD_STATE.PATROL, 0, "Observe finished");
                EvaluateAndSelectUtilityAction(forceImmediate: true, now);
            }
        }

        private bool StepActiveNonEmergencyAction(float deltaTime, float now)
        {
            if (_state == GUARD_STATE.INVESTIGATE)
            {
                if (_activeTargetId < 0)
                {
                    return true;
                }
                if (!_inspectingAtTarget)
                {
                    RetargetRunningFootsteps(now);
                    CHASE_AI_MOVE_STATUS move = MOVEMENT.UpdateMovement(deltaTime);
                    PREDICTIVE_SEARCH.FaceMovement(deltaTime);
                    if (move == CHASE_AI_MOVE_STATUS.ARRIVED)
                    {
                        BeginArrivalInspection(now);
                        return false;
                    }
                    if (move == CHASE_AI_MOVE_STATUS.PATH_FAILED || move == CHASE_AI_MOVE_STATUS.STUCK || move == CHASE_AI_MOVE_STATUS.IDLE)
                    {
                        GOVERNOR.ExcludeFailedTarget((int)GUARD_STATE.INVESTIGATE, _activeTargetId, now);
                        _activeTargetId = -1;
                        return true;
                    }
                    return false;
                }
                return UpdateSweepAtCurrentSpot(deltaTime, now, finishInvestigation: true);
            }

            if (_state == GUARD_STATE.ALERT_PATROL)
            {
                if (_activeTargetId < 0)
                {
                    return true;
                }
                if (!_inspectingAtTarget)
                {
                    CHASE_AI_MOVE_STATUS move = MOVEMENT.UpdateMovement(deltaTime);
                    PREDICTIVE_SEARCH.FaceMovement(deltaTime);
                    if (move == CHASE_AI_MOVE_STATUS.ARRIVED)
                    {
                        ALERT_ANCHOR_VISITED_AT[_activeTargetId] = now;
                        InspectNearbyEvidenceObjectsAtSpot(now);
                        _inspectingAtTarget = true;
                        _inspectTimer = 0f;
                        _inspectBaseForward = MOVEMENT.Forward;
                        return false;
                    }
                    if (move == CHASE_AI_MOVE_STATUS.PATH_FAILED || move == CHASE_AI_MOVE_STATUS.STUCK || move == CHASE_AI_MOVE_STATUS.IDLE)
                    {
                        GOVERNOR.ExcludeFailedTarget((int)GUARD_STATE.ALERT_PATROL, _activeTargetId, now);
                        _activeTargetId = -1;
                        return true;
                    }
                    return false;
                }
                return UpdateSweepAtCurrentSpot(deltaTime, now, finishInvestigation: false);
            }

            if (_alertStage == GUARD_ALERT_STAGE.CONFIRMED)
            {
                return true;
            }
            UpdateFixedPatrol(deltaTime, now);
            return false;
        }

        private void BeginArrivalInspection(float now)
        {
            _inspectingAtTarget = true;
            _inspectTimer = 0f;
            _inspectBaseForward = MOVEMENT.Forward;
            InspectNearbyEvidenceObjectsAtSpot(now);
            CheckNearbyHidingSpotsAtSpot();
        }

        private void InspectNearbyEvidenceObjectsAtSpot(float now)
        {
            for (int i = 0; i < MAP.EvidenceObjects.Count; i++)
            {
                EvidenceObject ev = MAP.EvidenceObjects[i];
                if ((ev.InspectStandPosition - MOVEMENT.Position).sqrMagnitude > 3.2f ||
                    Physics.Linecast(PERCEPTION.EyeTrans.position, ev.ObservePosition, MAP.ObstacleMask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }
                PENDING_VALUABLE_CHECKS.Remove(ev.ObjectId);
                _inspectBaseForward = ev.ObservePosition - MOVEMENT.Position;
                _inspectBaseForward.y = 0f;
                if (_inspectBaseForward.sqrMagnitude < 0.01f)
                {
                    _inspectBaseForward = MOVEMENT.Forward;
                }
                else
                {
                    _inspectBaseForward.Normalize();
                }

                if (ev.HasMissingValuable)
                {
                    HeistClue missingClue = CLUE_MEMORY.TryRegisterEnvironmentTrace(ACTOR_ID, ev, CLUE_KIND.MISSING_VALUABLE, ev.MissingRevision, ev.MissingIncidentId, now, out float gain);
                    if (missingClue != null)
                    {
                        missingClue.IsInvestigated = true;
                        HandleManagedLoss(ev, gain, now);
                    }
                }
                if (ev.Kind == EVIDENCE_OBJECT_KIND.DRAWER && ev.CurrentOpen != ev.BaselineOpen)
                {
                    ev.SetDrawerOpen(ev.BaselineOpen, byResident: true);
                }
            }
        }

        private void CheckNearbyHidingSpotsAtSpot()
        {
            if (_alertStage < GUARD_ALERT_STAGE.ALERT)
            {
                return;
            }
            for (int i = 0; i < MAP.HidingSpots.Count; i++)
            {
                AIHidingSpot spot = MAP.HidingSpots[i];
                if ((spot.InspectionPosition - MOVEMENT.Position).sqrMagnitude <= 4.0f &&
                    !Physics.Linecast(PERCEPTION.EyeTrans.position, spot.InspectionPosition + Vector3.up * 0.78f, MAP.ObstacleMask, QueryTriggerInteraction.Ignore) &&
                    PERCEPTION.IsTargetInsideHidingSpot(spot))
                {
                    ON_CAPTURE?.Invoke();
                    return;
                }
            }
        }

        private bool UpdateSweepAtCurrentSpot(float deltaTime, float now, bool finishInvestigation)
        {
            _inspectTimer += deltaTime;
            float progress = Mathf.Clamp01(_inspectTimer / INSPECT_SWEEP_DURATION);
            float sweepAngle = progress < 0.35f ? Mathf.Lerp(0f, -48f, progress / 0.35f) : progress < 0.80f ? Mathf.Lerp(-48f, 48f, (progress - 0.35f) / 0.45f) : Mathf.Lerp(48f, 0f, (progress - 0.80f) / 0.20f);
            Vector3 lookDir = Quaternion.AngleAxis(sweepAngle, Vector3.up) * _inspectBaseForward;
            MOVEMENT.RotateTowardsDirection(lookDir, CONFIG.SearchRotationSpeed * 1.25f, deltaTime);
            if (_inspectTimer < INSPECT_SWEEP_DURATION)
            {
                return false;
            }
            _inspectingAtTarget = false;
            _activeTargetId = -1;
            if (finishInvestigation)
            {
                HeistClue clue = CLUE_MEMORY.FindClue(_activeClueId);
                if (clue != null && (clue.Kind != CLUE_KIND.RUNNING_NOISE || (clue.InspectDestination - _activeCluePosition).sqrMagnitude <= CONFIG.SameSourceRetargetDistance * CONFIG.SameSourceRetargetDistance))
                {
                    clue.IsInvestigated = true;
                }
                _lastInvestigationEndTime = now;
            }
            return true;
        }

        private void UpdateFixedPatrol(float deltaTime, float now)
        {
            if (_patrolMoving)
            {
                CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
                PREDICTIVE_SEARCH.FaceMovement(deltaTime);
                if (status == CHASE_AI_MOVE_STATUS.ARRIVED)
                {
                    _patrolMoving = false;
                    _patrolWaitUntil = now + 0.85f;
                }
                else if (status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.IDLE)
                {
                    _patrolMoving = false;
                    _patrolIndex = (_patrolIndex + 1) % PATROL_ROUTE.Length;
                    _patrolWaitUntil = now + 0.2f;
                }
                return;
            }
            if (now < _patrolWaitUntil)
            {
                float glance = Mathf.Sin(now * 2.5f) * 35f;
                MOVEMENT.RotateTowardsDirection(Quaternion.AngleAxis(glance * deltaTime, Vector3.up) * MOVEMENT.Forward, 95f, deltaTime);
                return;
            }
            MOVEMENT.SetSpeed(CONFIG.WalkSpeed);
            Vector3 waypoint = PATROL_ROUTE[_patrolIndex];
            if (MOVEMENT.TrySetDestination(waypoint) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                _patrolMoving = true;
                _patrolIndex = (_patrolIndex + 1) % PATROL_ROUTE.Length;
            }
            else
            {
                _patrolIndex = (_patrolIndex + 1) % PATROL_ROUTE.Length;
                _patrolWaitUntil = now + 0.25f;
            }
        }

        private void EvaluateAndSelectUtilityAction(bool forceImmediate, float now)
        {
            GOVERNOR.ClearEvaluationBuffers();
            CANDIDATE_SCRATCH.Clear();

            for (int i = 0; i < CLUE_MEMORY.Clues.Count; i++)
            {
                HeistClue clue = CLUE_MEMORY.Clues[i];
                if (!clue.IsValid(now))
                {
                    GOVERNOR.RecordRejected(clue.Label, "Expired");
                    continue;
                }
                if (clue.IsInvestigated)
                {
                    GOVERNOR.RecordRejected(clue.Label, "Already checked");
                    continue;
                }
                int targetKey = clue.TargetObjectId > 0 ? clue.TargetObjectId : 500 + clue.ClueId;
                if (GOVERNOR.IsExcluded((int)GUARD_STATE.INVESTIGATE, targetKey, now))
                {
                    GOVERNOR.RecordRejected(clue.Label, "Unreachable (2s)");
                    continue;
                }
                if (!HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, clue.InspectDestination, CONFIG.SampleRadius, out Vector3 sampled, out float pathLen, out _))
                {
                    GOVERNOR.RecordRejected(clue.Label, "No path");
                    continue;
                }
                float score = HeistUtilityMath.ScoreInvestigationOrAlert(clue.Strength, clue.GetFreshness(now), pathLen, clue.RoleFit);
                CANDIDATE_SCRATCH.Add(new UtilityCandidate((int)GUARD_STATE.INVESTIGATE, "INVESTIGATE", targetKey, sampled, pathLen, clue.ClueId, score, $"INV: {clue.Label}"));
            }

            for (int i = 0; i < MAP.EvidenceObjects.Count; i++)
            {
                EvidenceObject ev = MAP.EvidenceObjects[i];
                if (!PENDING_VALUABLE_CHECKS.Contains(ev.ObjectId) || GOVERNOR.IsExcluded((int)GUARD_STATE.INVESTIGATE, ev.ObjectId, now))
                {
                    continue;
                }
                bool alreadyListed = false;
                for (int c = 0; c < CANDIDATE_SCRATCH.Count; c++)
                {
                    if (CANDIDATE_SCRATCH[c].ActionCode == (int)GUARD_STATE.INVESTIGATE && CANDIDATE_SCRATCH[c].TargetId == ev.ObjectId)
                    {
                        alreadyListed = true;
                        break;
                    }
                }
                if (alreadyListed)
                {
                    continue;
                }
                if (HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, ev.InspectStandPosition, CONFIG.SampleRadius, out Vector3 sampled, out float pathLen, out _))
                {
                    float score = HeistUtilityMath.ScoreInvestigationOrAlert(0.58f, 0.85f, pathLen, 1.00f);
                    CANDIDATE_SCRATCH.Add(new UtilityCandidate((int)GUARD_STATE.INVESTIGATE, "INVESTIGATE", ev.ObjectId, sampled, pathLen, 0, score, $"CHECK LOOT: {ev.Label}"));
                }
            }

            if (_alertStage != GUARD_ALERT_STAGE.CONFIRMED)
            {
                int currentWp = (_patrolIndex + PATROL_ROUTE.Length - 1) % PATROL_ROUTE.Length;
                Vector3 wp = PATROL_ROUTE[_patrolMoving ? currentWp : _patrolIndex];
                HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, wp, CONFIG.SampleRadius, out Vector3 sampledWp, out float wpLen, out _);
                CANDIDATE_SCRATCH.Add(new UtilityCandidate((int)GUARD_STATE.PATROL, "PATROL", 0, sampledWp, float.IsInfinity(wpLen) ? 0f : wpLen, 0, PATROL_BASELINE_SCORE, "PATROL route"));
            }
            else
            {
                for (int i = 0; i < ALERT_ANCHORS.Count; i++)
                {
                    var anchor = ALERT_ANCHORS[i];
                    if (GOVERNOR.IsExcluded((int)GUARD_STATE.ALERT_PATROL, anchor.SpotId, now))
                    {
                        continue;
                    }
                    if (!HeistUtilityMath.TryComputeNavMeshPathLength(AGENT, anchor.Position, CONFIG.SampleRadius, out Vector3 sampled, out float pathLen, out _))
                    {
                        continue;
                    }
                    float sinceVisit = now - ALERT_ANCHOR_VISITED_AT[anchor.SpotId];
                    float freshness = Mathf.Clamp01(sinceVisit / 22f);
                    float hazard = Mathf.Max(anchor.IsValuable ? 0.55f : 0.40f, CLUE_MEMORY.GetSectionHazard(anchor.SectionId));
                    float roleFit = anchor.IsValuable ? 1.0f : 0.75f;
                    float score = HeistUtilityMath.ScoreInvestigationOrAlert(hazard, freshness, pathLen, roleFit);
                    if (sinceVisit < 5f)
                    {
                        score *= 0.35f;
                    }
                    CANDIDATE_SCRATCH.Add(new UtilityCandidate((int)GUARD_STATE.ALERT_PATROL, "ALERT_PATROL", anchor.SpotId, sampled, pathLen, 0, score, $"ALERT: {anchor.Label}"));
                }
            }

            int currentAction = (int)_state;
            int currentTarget = _state == GUARD_STATE.PATROL ? 0 : _activeTargetId;
            bool currentValid = !forceImmediate && ((_state == GUARD_STATE.PATROL && _alertStage != GUARD_ALERT_STAGE.CONFIRMED) || ((_state == GUARD_STATE.INVESTIGATE || _state == GUARD_STATE.ALERT_PATROL) && _activeTargetId >= 0));
            if (GOVERNOR.EvaluateAndDecide(CANDIDATE_SCRATCH, currentAction, currentTarget, currentValid, now, out UtilityCandidate chosen))
            {
                ApplyChosenUtilityCandidate(chosen, now);
            }
        }

        private void ApplyChosenUtilityCandidate(UtilityCandidate chosen, float now)
        {
            GUARD_STATE nextState = (GUARD_STATE)chosen.ActionCode;
            if (nextState == GUARD_STATE.PATROL)
            {
                _inspectingAtTarget = false;
                _activeTargetId = 0;
                _activeClueId = 0;
                TransitionTo(GUARD_STATE.PATROL, 0, "Resume fixed patrol");
                return;
            }
            float speed = nextState == GUARD_STATE.INVESTIGATE ? CONFIG.EvidenceApproachSpeed : ALERT_PATROL_SPEED;
            MOVEMENT.SetSpeed(speed);
            if (MOVEMENT.TrySetDestination(chosen.Destination) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                GOVERNOR.ExcludeFailedTarget(chosen.ActionCode, chosen.TargetId, now);
                return;
            }
            _patrolMoving = false;
            _inspectingAtTarget = false;
            _activeTargetId = chosen.TargetId;
            _activeClueId = chosen.SourceClueId;
            _activeCluePosition = CLUE_MEMORY.FindClue(_activeClueId)?.InspectDestination ?? chosen.Destination;
            _nextInvestigationRetargetAt = now + CONFIG.SameSourceRetargetInterval;
            GOVERNOR.NotifyCommitted(now, UtilityDecisionGovernor.DEFAULT_HOLD_DURATION);
            TransitionTo(nextState, chosen.SourceClueId, $"{chosen.Summary} ({chosen.Score:0.0}pt)");
        }

        private void RetargetRunningFootsteps(float now)
        {
            if (now < _nextInvestigationRetargetAt)
            {
                return;
            }
            HeistClue clue = CLUE_MEMORY.FindClue(_activeClueId);
            float minDistance = CONFIG.SameSourceRetargetDistance;
            if (clue == null || clue.Kind != CLUE_KIND.RUNNING_NOISE || (clue.InspectDestination - _activeCluePosition).sqrMagnitude <= minDistance * minDistance)
            {
                return;
            }
            _nextInvestigationRetargetAt = now + CONFIG.SameSourceRetargetInterval;
            if (MOVEMENT.TrySetDestination(clue.InspectDestination) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                _activeCluePosition = clue.InspectDestination;
            }
        }

        private void TransitionTo(GUARD_STATE next, int clueId, string reason)
        {
            string prev = _state.ToString();
            string nextLabel = next == GUARD_STATE.INVESTIGATE || next == GUARD_STATE.ALERT_PATROL ? $"{next}#{_activeTargetId}" : next.ToString();
            _state = next;
            LOG_BUFFER?.Record($"GUARD#{ACTOR_ID}", prev, nextLabel, clueId, reason);
        }
    }
}
