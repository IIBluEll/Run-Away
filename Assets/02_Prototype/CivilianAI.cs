using System;
using System.Collections.Generic;
using HideSeek.AI;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.Prototype
{
    internal enum CIVILIAN_STATE
    {
        ROUTINE,
        NOTICE,
        SURRENDER,
        FLEE,
        REPORT,
        HIDE
    }

    internal sealed class CivilianAI : IHeistRoleBrain
    {
        private const float REPORT_CHANNEL_DURATION = 2.0f;
        private const float SURRENDER_SAFE_WAIT = 4.0f;
        private const float NOTICE_INSPECT_DURATION = 2.3f;
        private const float DEPARTURE_TELEGRAPH_DURATION = 1.35f;
        private const float FLEE_SPEED = 3.65f;
        private const float ROUTINE_WALK_SPEED = 1.45f;

        private readonly int _actorId;
        private readonly GameObject _ownerObj;
        private readonly ChaseAIConfig _config;
        private readonly ChaseAIMovement _movement;
        private readonly ChaseAIPerception _perception;
        private readonly NavMeshAgent _agent;
        private readonly HeistMap _map;
        private readonly PoliceDispatchSystem _dispatch;
        private readonly HeistDebugLogBuffer _logBuffer;
        private readonly Action<int, Vector3, int, int> _onScreamCallback;
        private readonly System.Random _random;
        private readonly NpcClueMemory _clueMemory;
        private readonly UtilityDecisionGovernor _governor = new();
        private readonly List<UtilityCandidate> _candidateScratch = new(8);
        private readonly float[] _facilityLastCompletedAt;

        private CIVILIAN_STATE _state = CIVILIAN_STATE.ROUTINE;
        private int _currentFacilityIndex;
        private bool _atFacility;
        private bool _telegraphingDeparture;
        private float _telegraphEndsAt;
        private int _pendingFacilityIndex = -1;
        private float _nextRoutineDecisionAt;
        private float _nextPostureShiftAt;
        private float _postureYawOffset;

        private Vector3 _noticeTarget;
        private float _noticeEndsAt;
        private int _recentSleepNoiseCount;
        private float _lastSleepNoiseAt = float.NegativeInfinity;

        private Vector3 _lastThreatPosition;
        private int _lastThreatSection = -1;
        private float _lastThreatTime = float.NegativeInfinity;
        private bool _hasThreatMemory;
        private float _surrenderCalmTimer;
        private float _reportProgress;
        private bool _hasCompletedReport;
        private bool _hasScreamed;
        private Vector3 _currentSafeDestination;
        private bool _fleeingToReport;

        public int ActorId => _actorId;
        public HEIST_ROLE Role => HEIST_ROLE.CIVILIAN;
        public CIVILIAN_PERSONALITY Personality { get; }
        public CIVILIAN_STATE CurrentState => _state;
        public bool IsInCrisisState =>
            _state == CIVILIAN_STATE.SURRENDER ||
            _state == CIVILIAN_STATE.FLEE ||
            _state == CIVILIAN_STATE.REPORT ||
            _state == CIVILIAN_STATE.HIDE;
        public int CrisisIncidentId { get; private set; }
        public Vector3 Position => _movement.Position;
        public bool HasFreshThreatTestimony => _hasThreatMemory && Time.time - _lastThreatTime <= 15f;
        public Vector3 LastKnownThreatPosition => _lastThreatPosition;
        public int LastKnownThreatSection => _lastThreatSection;
        public float LastKnownThreatTime => _lastThreatTime;

        public string StateLabel => _state.ToString();
        public string SubStatusLabel
        {
            get
            {
                if (_state == CIVILIAN_STATE.ROUTINE)
                {
                    if (_telegraphingDeparture)
                    {
                        return "GETTING UP";
                    }
                    CivilianFacilitySpot spot = _map.Facilities[_currentFacilityIndex];
                    return _atFacility ? spot.ActivityKind.ToString() : $"TO {spot.Label.ToUpperInvariant()}";
                }
                if (_state == CIVILIAN_STATE.REPORT)
                {
                    return $"CALLING ({_reportProgress:0.0}/{REPORT_CHANNEL_DURATION:0.0}s)";
                }
                if (_state == CIVILIAN_STATE.SURRENDER)
                {
                    return "HANDS UP";
                }
                return _state.ToString();
            }
        }
        public string AlertStageLabel => IsInCrisisState ? $"CRISIS ({Personality})" : $"CALM ({Personality})";
        public float SuspicionValue => IsInCrisisState ? 100f : (_state == CIVILIAN_STATE.NOTICE ? 45f : 0f);
        public HeistSearch ActiveSearch => null;
        public HeistClue LatestClue => _clueMemory.LatestClue;
        public UtilityDecisionGovernor DecisionGovernor => _governor;
        public SEARCH_END_REASON LastSearchEndReason => SEARCH_END_REASON.NONE;
        public string ExtraDebugLine =>
            $"Personality: {Personality} | ReportDone: {_hasCompletedReport} | Activity: {_map.Facilities[_currentFacilityIndex].Label}";

        public CivilianAI(
            int actorId,
            GameObject ownerObj,
            ChaseAIConfig config,
            ChaseAIMovement movement,
            ChaseAIPerception perception,
            NavMeshAgent agent,
            HeistMap map,
            PoliceDispatchSystem dispatch,
            HeistDebugLogBuffer logBuffer,
            int seed,
            Action<int, Vector3, int, int> onScreamCallback)
        {
            _actorId = actorId;
            _ownerObj = ownerObj;
            _config = config;
            _movement = movement;
            _perception = perception;
            _agent = agent;
            _map = map;
            _dispatch = dispatch;
            _logBuffer = logBuffer;
            _onScreamCallback = onScreamCallback;
            _random = new System.Random(unchecked(seed * 31 + 17));
            _clueMemory = new NpcClueMemory(map.Topology.SectionCount);

            Personality = map.SeededCivilianPersonality;
            _currentFacilityIndex = Mathf.Clamp(map.InitialCivilianFacilityIndex, 0, map.Facilities.Count - 1);
            _facilityLastCompletedAt = new float[map.Facilities.Count];
            for (int i = 0; i < _facilityLastCompletedAt.Length; i++)
            {
                _facilityLastCompletedAt[i] = Time.time - (i == _currentFacilityIndex ? 0f : 12f + i * 11f);
            }

            _atFacility = true;
            _nextRoutineDecisionAt = Time.time + map.SeededInitialRoutineHoldSeconds;
            _nextPostureShiftAt = Time.time + 5f;
            _agent.updateRotation = false;
            ApplyRoutineSensoryProfile();
        }

        public void Dispose()
        {
            _perception.VisualEnabled = true;
            _perception.HearingSensitivityMultiplier = 1f;
        }

        public void Tick(ChaseAIVisualObservation observation, float deltaTime)
        {
            float now = Time.time;
            _clueMemory.PurgeExpired(now, deltaTime);

            // Step 1: Record direct visual threat observations (never reading hidden player transform).
            if (observation.HasLineOfSight && (observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED || IsInCrisisState))
            {
                RecordThreatPosition(observation.VisiblePosition, now);
            }

            // Step 2: Immediate crisis trigger on confirmed intruder sighting during calm/notice states.
            if (!IsInCrisisState && observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED)
            {
                EnterCrisisFromSighting(observation.VisiblePosition, now);
                return;
            }

            // Step 3: Suspicious visual glimpse while in ROUTINE triggers NOTICE.
            if (_state == CIVILIAN_STATE.ROUTINE &&
                observation.HasLineOfSight &&
                observation.State == CHASE_AI_VISUAL_STATE.SUSPICIOUS &&
                observation.DetectionRatio >= 0.25f)
            {
                BeginNotice(observation.VisiblePosition, now, "Visual glimpse");
                return;
            }

            switch (_state)
            {
                case CIVILIAN_STATE.ROUTINE:
                    UpdateRoutine(deltaTime, now);
                    break;
                case CIVILIAN_STATE.NOTICE:
                    UpdateNotice(observation, deltaTime, now);
                    break;
                case CIVILIAN_STATE.SURRENDER:
                    UpdateSurrender(observation, deltaTime, now);
                    break;
                case CIVILIAN_STATE.FLEE:
                    UpdateFlee(observation, deltaTime, now);
                    break;
                case CIVILIAN_STATE.REPORT:
                    UpdateReport(observation, deltaTime, now);
                    break;
                case CIVILIAN_STATE.HIDE:
                    UpdateHide(observation, deltaTime, now);
                    break;
            }
        }

        public void OnNoiseHeard(ChaseAIAudioObservation audio)
        {
            if (audio.NoiseData.SourceObj == _ownerObj)
            {
                return;
            }
            float now = Time.time;
            int section = _map.Topology.SectionAt(audio.NoiseData.Position);
            bool loud = audio.PerceivedIntensity >= _config.StrongNoiseThreshold * 0.72f ||
                        audio.NoiseData.NoiseType == NOISE_TYPE.DECOY ||
                        audio.NoiseData.NoiseType == NOISE_TYPE.SCREAM;

            CLUE_KIND kind = loud ? CLUE_KIND.RUNNING_NOISE : CLUE_KIND.WEAK_NOISE;
            float duration = loud ? _config.StrongNoiseEvidenceDuration : _config.WeakNoiseEvidenceDuration;
            _clueMemory.RegisterAudioClue(_actorId, kind, audio.NoiseData.Position, section, audio.PerceivedIntensity, duration, now, 0, out _);

            if (_state == CIVILIAN_STATE.ROUTINE)
            {
                CivilianFacilitySpot currentSpot = _map.Facilities[_currentFacilityIndex];
                if (_atFacility && currentSpot.ActivityKind == FACILITY_ACTIVITY_KIND.SLEEP)
                {
                    if (now - _lastSleepNoiseAt <= 4.0f)
                    {
                        _recentSleepNoiseCount++;
                    }
                    else
                    {
                        _recentSleepNoiseCount = 1;
                    }
                    _lastSleepNoiseAt = now;
                    // Sleeping resident wakes only on strong noise or repeated noises.
                    if (!loud && _recentSleepNoiseCount < 2)
                    {
                        return;
                    }
                }
                else if (_atFacility && currentSpot.ActivityKind == FACILITY_ACTIVITY_KIND.WATCH_TV)
                {
                    // Watching TV ignores faint sounds.
                    if (audio.PerceivedIntensity < 0.28f)
                    {
                        return;
                    }
                }
                else if (audio.PerceivedIntensity < 0.18f)
                {
                    return;
                }

                BeginNotice(audio.NoiseData.Position, now, "Heard anomalous sound");
                return;
            }

            if (_state == CIVILIAN_STATE.NOTICE)
            {
                if (loud)
                {
                    _noticeTarget = audio.NoiseData.Position;
                    _noticeEndsAt = Mathf.Max(_noticeEndsAt, now + 1.6f);
                }
                return;
            }

            if (_state == CIVILIAN_STATE.SURRENDER)
            {
                if (audio.Distance <= 6.5f && audio.PerceivedIntensity >= 0.20f)
                {
                    _surrenderCalmTimer = 0f;
                    RecordThreatPosition(audio.NoiseData.Position, now);
                }
                return;
            }

            // Section 6.2 & 6.3: Re-approaching threat interrupts phone reporting immediately.
            if (_state == CIVILIAN_STATE.REPORT && audio.Distance <= 3.8f && audio.PerceivedIntensity >= 0.26f)
            {
                RecordThreatPosition(audio.NoiseData.Position, now);
                InterruptReport(now, "Heard intruder approaching");
            }
        }

        public void OnWitnessedTargetHide(AIHidingSpot hidingSpot)
        {
            if (hidingSpot == null)
            {
                return;
            }
            float now = Time.time;
            if (!IsInCrisisState)
            {
                EnterCrisisFromSighting(hidingSpot.InspectionPosition, now);
            }
            else
            {
                RecordThreatPosition(hidingSpot.InspectionPosition, now);
            }
        }

        private void RecordThreatPosition(Vector3 position, float now)
        {
            _lastThreatPosition = position;
            _lastThreatSection = _map.Topology.SectionAt(position);
            _lastThreatTime = now;
            _hasThreatMemory = true;
        }

        private void EnterCrisisFromSighting(Vector3 visiblePosition, float now)
        {
            RecordThreatPosition(visiblePosition, now);
            _perception.VisualEnabled = true;
            _perception.HearingSensitivityMultiplier = 1f;
            _telegraphingDeparture = false;
            if (CrisisIncidentId == 0)
            {
                CrisisIncidentId = HeistIncidentIds.NextIncidentId();
            }

            switch (Personality)
            {
                case CIVILIAN_PERSONALITY.TIMID:
                    TransitionTo(CIVILIAN_STATE.SURRENDER, 0, "Timid resident confirmed intruder");
                    _movement.Stop();
                    _surrenderCalmTimer = 0f;
                    break;

                case CIVILIAN_PERSONALITY.FEARFUL:
                    EmitScreamOnce(now);
                    if (!TryBeginFleeToSafeSpot(forReport: false, currentlySeeingThreat: true, now, "Fearful flee after scream"))
                    {
                        TransitionTo(CIVILIAN_STATE.SURRENDER, 0, "Escape blocked -> surrender");
                        _movement.Stop();
                        _surrenderCalmTimer = 0f;
                    }
                    break;

                case CIVILIAN_PERSONALITY.REPORTER:
                    if (!TryBeginFleeToSafeSpot(forReport: true, currentlySeeingThreat: true, now, "Reporter fleeing to call police"))
                    {
                        TransitionTo(CIVILIAN_STATE.SURRENDER, 0, "Escape unsafe -> temporary surrender");
                        _movement.Stop();
                        _surrenderCalmTimer = 0f;
                    }
                    break;
            }
        }

        private void EmitScreamOnce(float now)
        {
            if (_hasScreamed)
            {
                return;
            }
            _hasScreamed = true;
            Vector3 pos = _movement.Position;
            int section = _map.Topology.SectionAt(pos);
            NoiseProvider.Emit(new NoiseData(pos, 13.5f, 1.0f, NOISE_TYPE.SCREAM, now, _ownerObj));
            _onScreamCallback?.Invoke(_actorId, pos, section, CrisisIncidentId);
        }

        private void BeginNotice(Vector3 targetPos, float now, string reason)
        {
            _telegraphingDeparture = false;
            _movement.Stop();
            _perception.VisualEnabled = true;
            _perception.HearingSensitivityMultiplier = 1f;
            _noticeTarget = targetPos;
            _noticeEndsAt = now + NOTICE_INSPECT_DURATION;
            TransitionTo(CIVILIAN_STATE.NOTICE, _clueMemory.LatestClue?.ClueId ?? 0, reason);
        }

        private void UpdateRoutine(float deltaTime, float now)
        {
            ApplyRoutineSensoryProfile();
            CivilianFacilitySpot currentSpot = _map.Facilities[_currentFacilityIndex];

            if (_telegraphingDeparture)
            {
                _movement.Stop();
                if (_pendingFacilityIndex >= 0)
                {
                    Vector3 toNext = _map.Facilities[_pendingFacilityIndex].StandPosition - _movement.Position;
                    _movement.RotateTowardsDirection(toNext, _config.AngularSpeed * 0.6f, deltaTime);
                }
                if (now >= _telegraphEndsAt)
                {
                    _telegraphingDeparture = false;
                    StartMovingToFacility(_pendingFacilityIndex, now);
                }
                return;
            }

            if (!_atFacility)
            {
                CHASE_AI_MOVE_STATUS status = _movement.UpdateMovement(deltaTime);
                _movement.RotateTowardsDirection(_agent.desiredVelocity, _config.AngularSpeed, deltaTime);
                if (status == CHASE_AI_MOVE_STATUS.ARRIVED)
                {
                    _atFacility = true;
                    _facilityLastCompletedAt[_currentFacilityIndex] = now;
                    float hold = currentSpot.ActivityKind == FACILITY_ACTIVITY_KIND.DRINK_WATER
                        ? 6f + (float)_random.NextDouble() * 4f
                        : 18f + (float)_random.NextDouble() * 16f;
                    _nextRoutineDecisionAt = now + hold;
                    ApplyRoutineSensoryProfile();
                }
                else if (status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.IDLE)
                {
                    _governor.ExcludeFailedTarget((int)CIVILIAN_STATE.ROUTINE, _currentFacilityIndex, now);
                    _atFacility = true;
                    _nextRoutineDecisionAt = now + 1f;
                }
                return;
            }

            // At facility: maintain facing (with occasional subtle posture shift when watching TV).
            if (now >= _nextPostureShiftAt)
            {
                _postureYawOffset = currentSpot.ActivityKind == FACILITY_ACTIVITY_KIND.WATCH_TV
                    ? ((float)_random.NextDouble() - 0.5f) * 24f
                    : 0f;
                _nextPostureShiftAt = now + 5f + (float)_random.NextDouble() * 4f;
            }
            Vector3 desiredLook = Quaternion.AngleAxis(_postureYawOffset, Vector3.up) * currentSpot.LookDirection;
            _movement.RotateTowardsDirection(desiredLook, 150f, deltaTime);

            if (now < _nextRoutineDecisionAt)
            {
                return;
            }

            // Evaluate daily life utility candidates every 4~10s once current activity hold finishes (Section 6.1).
            _nextRoutineDecisionAt = now + 4f + (float)_random.NextDouble() * 6f;
            _governor.ClearEvaluationBuffers();
            _candidateScratch.Clear();

            for (int i = 0; i < _map.Facilities.Count; i++)
            {
                CivilianFacilitySpot spot = _map.Facilities[i];
                if (_governor.IsExcluded((int)CIVILIAN_STATE.ROUTINE, i, now))
                {
                    _governor.RecordRejected(spot.Label, "Path cooldown");
                    continue;
                }
                if (!HeistUtilityMath.TryComputeNavMeshPathLength(_agent, spot.StandPosition, _config.SampleRadius, out Vector3 sampled, out float pathLen, out _))
                {
                    _governor.RecordRejected(spot.Label, "Unreachable");
                    continue;
                }

                float elapsed = Mathf.Max(0f, now - _facilityLastCompletedAt[i]);
                float needCycle = spot.ActivityKind == FACILITY_ACTIVITY_KIND.DRINK_WATER ? 42f : 65f;
                float need = i == _currentFacilityIndex ? 0.22f : Mathf.Clamp01(elapsed / needCycle);
                float score = HeistUtilityMath.ScoreCivilianRoutine(need, spot.BasePreference, pathLen);
                _candidateScratch.Add(new UtilityCandidate(
                    (int)CIVILIAN_STATE.ROUTINE,
                    "ROUTINE",
                    i,
                    sampled,
                    pathLen,
                    0,
                    score,
                    $"{spot.ActivityKind} @ {spot.Label}"));
            }

            if (_governor.EvaluateAndDecide(
                    _candidateScratch,
                    (int)CIVILIAN_STATE.ROUTINE,
                    _currentFacilityIndex,
                    currentActionStillValid: false,
                    now,
                    out UtilityCandidate chosen) &&
                chosen.TargetId != _currentFacilityIndex)
            {
                _facilityLastCompletedAt[_currentFacilityIndex] = now;
                _pendingFacilityIndex = chosen.TargetId;
                _telegraphingDeparture = true;
                _telegraphEndsAt = now + DEPARTURE_TELEGRAPH_DURATION;
                _perception.VisualEnabled = true;
                _perception.HearingSensitivityMultiplier = 1f;
            }
        }

        private void StartMovingToFacility(int facilityIndex, float now)
        {
            if (facilityIndex < 0 || facilityIndex >= _map.Facilities.Count)
            {
                return;
            }
            CivilianFacilitySpot target = _map.Facilities[facilityIndex];
            _movement.SetSpeed(ROUTINE_WALK_SPEED);
            if (_movement.TrySetDestination(target.StandPosition) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                _currentFacilityIndex = facilityIndex;
                _atFacility = false;
                _governor.NotifyCommitted(now, 2.0f);
                ApplyRoutineSensoryProfile();
            }
            else
            {
                _governor.ExcludeFailedTarget((int)CIVILIAN_STATE.ROUTINE, facilityIndex, now);
                _atFacility = true;
            }
        }

        private void ApplyRoutineSensoryProfile()
        {
            if (_state != CIVILIAN_STATE.ROUTINE || !_atFacility || _telegraphingDeparture)
            {
                _perception.VisualEnabled = true;
                _perception.HearingSensitivityMultiplier = 1f;
                return;
            }
            FACILITY_ACTIVITY_KIND kind = _map.Facilities[_currentFacilityIndex].ActivityKind;
            _perception.VisualEnabled = kind != FACILITY_ACTIVITY_KIND.SLEEP;
            _perception.HearingSensitivityMultiplier = kind == FACILITY_ACTIVITY_KIND.WATCH_TV
                ? 0.55f
                : kind == FACILITY_ACTIVITY_KIND.SLEEP
                    ? 0.85f
                    : 1f;
        }

        private void UpdateNotice(ChaseAIVisualObservation observation, float deltaTime, float now)
        {
            Vector3 lookTarget = observation.HasLineOfSight ? observation.VisiblePosition : _noticeTarget;
            _movement.RotateTowardsDirection(lookTarget - _movement.Position, _config.VisualSuspicionRotationSpeed, deltaTime);
            if (!observation.HasLineOfSight && now >= _noticeEndsAt)
            {
                TransitionTo(CIVILIAN_STATE.ROUTINE, 0, "False alarm -> resume routine");
                ApplyRoutineSensoryProfile();
            }
        }

        private void UpdateSurrender(ChaseAIVisualObservation observation, float deltaTime, float now)
        {
            _movement.Stop();
            if (observation.HasLineOfSight)
            {
                _surrenderCalmTimer = 0f;
                _movement.RotateTowardsDirection(observation.VisiblePosition - _movement.Position, 180f, deltaTime);
                return;
            }

            _surrenderCalmTimer += deltaTime;
            if (_surrenderCalmTimer < SURRENDER_SAFE_WAIT)
            {
                return;
            }

            // Section 6.2 & Confirmed A4: After 4s without sight or nearby threat sound, relocate to a safe spot.
            // Timid/Fearful only hide; Reporter flees to report if they haven't reported yet.
            bool wantsReport = Personality == CIVILIAN_PERSONALITY.REPORTER && !_hasCompletedReport;
            if (!TryBeginFleeToSafeSpot(wantsReport, currentlySeeingThreat: false, now, "Threat clear 4s -> evacuate"))
            {
                _surrenderCalmTimer = 1.5f;
            }
        }

        private void UpdateFlee(ChaseAIVisualObservation observation, float deltaTime, float now)
        {
            // If intruder blocks our path right in front of us while fleeing, surrender immediately.
            if (observation.HasLineOfSight)
            {
                Vector3 toThreat = observation.VisiblePosition - _movement.Position;
                toThreat.y = 0f;
                if (toThreat.sqrMagnitude <= 3.2f && Vector3.Dot(_movement.Forward, toThreat.normalized) > 0.45f)
                {
                    _movement.Stop();
                    _surrenderCalmTimer = 0f;
                    TransitionTo(CIVILIAN_STATE.SURRENDER, 0, "Cornered during flee -> surrender");
                    return;
                }
            }

            CHASE_AI_MOVE_STATUS status = _movement.UpdateMovement(deltaTime);
            _movement.RotateTowardsDirection(_agent.desiredVelocity, _config.AngularSpeed, deltaTime);
            if (status == CHASE_AI_MOVE_STATUS.ARRIVED)
            {
                if (_fleeingToReport && !_hasCompletedReport)
                {
                    _reportProgress = 0f;
                    TransitionTo(CIVILIAN_STATE.REPORT, 0, "Reached safe spot -> start 2s call");
                }
                else
                {
                    TransitionTo(CIVILIAN_STATE.HIDE, 0, "Reached safe spot -> hide");
                }
            }
            else if (status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.IDLE)
            {
                _movement.Stop();
                _surrenderCalmTimer = 0f;
                TransitionTo(CIVILIAN_STATE.SURRENDER, 0, "Flee path failed -> surrender");
            }
        }

        private void UpdateReport(ChaseAIVisualObservation observation, float deltaTime, float now)
        {
            _movement.Stop();
            if (observation.HasLineOfSight)
            {
                RecordThreatPosition(observation.VisiblePosition, now);
                InterruptReport(now, "Spotted intruder re-approaching");
                return;
            }

            if (_hasThreatMemory)
            {
                _movement.RotateTowardsDirection(_lastThreatPosition - _movement.Position, 150f, deltaTime);
            }

            _reportProgress += deltaTime;
            if (_reportProgress >= REPORT_CHANNEL_DURATION)
            {
                _hasCompletedReport = true;
                Vector3 reportPos = _hasThreatMemory ? _lastThreatPosition : _movement.Position;
                int reportSection = _hasThreatMemory && _lastThreatSection >= 0
                    ? _lastThreatSection
                    : _map.Topology.SectionAt(_movement.Position);
                float sightTime = _hasThreatMemory ? _lastThreatTime : now;
                _dispatch.ReportFromCivilian(_actorId, reportPos, reportSection, sightTime, CrisisIncidentId);
                TransitionTo(CIVILIAN_STATE.HIDE, 0, "Completed 2s 911 report -> hide");
            }
        }

        private void InterruptReport(float now, string reason)
        {
            _reportProgress = 0f;
            if (!TryBeginFleeToSafeSpot(forReport: true, currentlySeeingThreat: true, now, reason))
            {
                _movement.Stop();
                _surrenderCalmTimer = 0f;
                TransitionTo(CIVILIAN_STATE.SURRENDER, 0, reason + " (no safe route -> surrender)");
            }
        }

        private void UpdateHide(ChaseAIVisualObservation observation, float deltaTime, float now)
        {
            _movement.Stop();
            int mySection = _map.Topology.SectionAt(_movement.Position);
            Vector3 roomCenter = _map.Topology.GetSectionCenter(mySection);
            _movement.RotateTowardsDirection(roomCenter - _movement.Position, 120f, deltaTime);

            if (observation.HasLineOfSight)
            {
                Vector3 toThreat = observation.VisiblePosition - _movement.Position;
                toThreat.y = 0f;
                if (toThreat.sqrMagnitude <= 20f)
                {
                    bool wantsReport = Personality == CIVILIAN_PERSONALITY.REPORTER && !_hasCompletedReport;
                    if (!TryBeginFleeToSafeSpot(wantsReport, currentlySeeingThreat: true, now, "Found while hiding -> relocate"))
                    {
                        _surrenderCalmTimer = 0f;
                        TransitionTo(CIVILIAN_STATE.SURRENDER, 0, "Cornered in hiding spot -> surrender");
                    }
                }
            }
        }

        private bool TryBeginFleeToSafeSpot(bool forReport, bool currentlySeeingThreat, float now, string reason)
        {
            _governor.ClearEvaluationBuffers();
            _candidateScratch.Clear();

            Vector3 threatRef = _hasThreatMemory ? _lastThreatPosition : _movement.Position;
            Vector3 threatEye = new(threatRef.x, 0.78f, threatRef.z);

            for (int i = 0; i < _map.SafeRetreatAnchors.Count; i++)
            {
                Vector3 anchor = _map.SafeRetreatAnchors[i];
                if ((anchor - _movement.Position).sqrMagnitude < 1.8f && currentlySeeingThreat)
                {
                    _governor.RecordRejected($"SafeSpot#{i}", "Too close to current exposed spot");
                    continue;
                }
                if (!HeistUtilityMath.TryComputeNavMeshPathLength(
                        _agent,
                        anchor,
                        _config.SampleRadius,
                        out Vector3 sampled,
                        out float pathLen,
                        out float minDistToThreat,
                        threatRef))
                {
                    _governor.RecordRejected($"SafeSpot#{i}", "Unreachable");
                    continue;
                }

                if (currentlySeeingThreat && minDistToThreat < 1.45f)
                {
                    _governor.RecordRejected($"SafeSpot#{i}", "Route blocked by intruder");
                    continue;
                }

                Vector3 toSpot = new Vector3(sampled.x, 0.78f, sampled.z) - threatEye;
                float distFromThreat = toSpot.magnitude;
                bool occluded = distFromThreat > 0.25f &&
                                Physics.Raycast(threatEye, toSpot / distFromThreat, distFromThreat, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore);
                float occlusionScore = occluded
                    ? Mathf.Clamp01(0.75f + distFromThreat / 30f)
                    : Mathf.Clamp01(distFromThreat / 24f) * 0.25f;
                float routeSafety = Mathf.Clamp01(minDistToThreat / 6.0f);
                float score = HeistUtilityMath.ScoreSafeSpot(occlusionScore, routeSafety, pathLen);

                _candidateScratch.Add(new UtilityCandidate(
                    (int)CIVILIAN_STATE.FLEE,
                    "FLEE",
                    i,
                    sampled,
                    pathLen,
                    0,
                    score,
                    $"SafeSpot#{i} ({_map.Topology.GetSectionName(_map.Topology.SectionAt(sampled))})"));
            }

            if (!_governor.EvaluateAndDecide(_candidateScratch, -1, -1, false, now, out UtilityCandidate best))
            {
                return false;
            }

            _movement.SetSpeed(FLEE_SPEED);
            if (_movement.TrySetDestination(best.Destination) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                return false;
            }

            _currentSafeDestination = best.Destination;
            _fleeingToReport = forReport;
            TransitionTo(CIVILIAN_STATE.FLEE, 0, reason);
            return true;
        }

        private void TransitionTo(CIVILIAN_STATE next, int clueId, string reason)
        {
            string prev = _state.ToString();
            _state = next;
            _logBuffer?.Record($"CIV#{_actorId}", prev, next.ToString(), clueId, reason);
        }
    }
}
