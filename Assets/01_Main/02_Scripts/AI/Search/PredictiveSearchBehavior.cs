using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.AI
{
    internal enum SEARCH_END_REASON
    {
        NONE,
        DIRECT_SIGHT,
        STRONG_NEW_CLUE,
        CANDIDATES_EXHAUSTED,
        TIME_EXPIRED
    }

    // Evaluates vantage points over a live motion prediction map and reports its termination reason to role FSMs.
    internal sealed class PredictiveSearchBehavior
    {
        private const float MIN_COMMIT_TIME = 1.35f;
        private const float REVIEW_INTERVAL = 0.45f;
        private const float SWITCH_RATIO = 2f;
        private const float CLEARED_SECTION_DELAY = 0.8f;
        private const float MAX_SEARCH_TIME = 16f;
        private const float REMAINING_TIME_MARGIN = 0.30f;
        private const int SCAN_HEADING_COUNT = 8;
        private const float COVERAGE_WEIGHT = 0.7f;
        private const float MIN_SCAN_COVERAGE = 0.02f;
        private const float MIN_FOCUSED_SEARCH_TIME = 2f;
        private const float WEAK_LEAD_DURATION = 1.35f;
        private const float FOCUSED_CELL_WEIGHT = 0.04f;
        private const float FOCUSED_SECTION_WEIGHT = 0.30f;
        private const float MAX_NEARBY_PATH_LENGTH = 6f;
        private const float MIN_UNCHECKED_COVERAGE = 0.035f;
        private const int MAX_NEARBY_CHECKS = 2;

        private readonly ChaseAIConfig CONFIG;
        private readonly ChaseAIMovement MOVEMENT;
        private readonly NavMeshAgent AGENT;
        private readonly Transform EYE_TRANS;
        private readonly HeistSearch SEARCH;
        private readonly HeistMotionPrediction PREDICTION;
        private readonly NavMeshPath PATH = new();
        private readonly Vector3[] CORNERS = new Vector3[32];
        private readonly Vector3[] SCAN_HEADINGS = new Vector3[SCAN_HEADING_COUNT];
        private readonly float[] COVERAGE_BY_HEADING = new float[SCAN_HEADING_COUNT];
        private readonly List<Vector3> RECENTLY_VISITED_POINTS = new();
        private readonly float[] REVISIT_AFTER;
        private int _section;
        private int _challenger;
        private float _nextReview;
        private float _committedUntil;
        private float _searchDeadline;
        private float _searchStarted;
        private float _evidenceExpires;
        private float _weakLeadSince;
        private int _nearbyChecks;
        private float _scanTime;
        private float _scanDuration;
        private Vector3 _scanDirection;
        private Vector3 _plannedScanDirection;
        private Vector3 _focus;
        private bool _approaching;
        private bool _suspicious;
        private bool _strongEvidence;
        private bool _checkingNearby;
        private bool _enforceTimeLimit = true;

        public bool Suspicious => _suspicious;
        public SEARCH_END_REASON LastEndReason { get; private set; } = SEARCH_END_REASON.NONE;
        public float RemainingCommitTime => _section >= 0 ? Mathf.Max(0f, _committedUntil - Time.time) : 0f;

        public string Status
        {
            get
            {
                if (_section < 0)
                {
                    return "APPROACH";
                }
                string area = PREDICTION.Topology.GetSectionName(_section);
                if (_checkingNearby)
                {
                    return (_scanDuration > 0f ? "LOCAL SCAN  " : "LOCAL CHECK  ") + area;
                }
                return (_scanDuration > 0f ? "SCAN  " : "SEARCH  ") + area;
            }
        }

        public PredictiveSearchBehavior(ChaseAIConfig config, ChaseAIMovement movement, NavMeshAgent agent, Transform eyeTrans, HeistSearch search)
        {
            CONFIG = config;
            MOVEMENT = movement;
            AGENT = agent;
            EYE_TRANS = eyeTrans;
            SEARCH = search;
            PREDICTION = search.MotionPrediction;
            REVISIT_AFTER = new float[PREDICTION.SectionCount];
            for (int heading = 0; heading < SCAN_HEADING_COUNT; heading++)
            {
                SCAN_HEADINGS[heading] = Quaternion.AngleAxis(360f * heading / SCAN_HEADING_COUNT, Vector3.up) * Vector3.forward;
            }
            AGENT.updateRotation = false;
        }

        public void FaceMovement(float deltaTime)
        {
            MOVEMENT.RotateTowardsDirection(AGENT.desiredVelocity, CONFIG.AngularSpeed, deltaTime);
        }

        public bool ReactToSight(ChaseAIVisualObservation observation, float deltaTime, bool searching)
        {
            bool shouldReact = observation.HasLineOfSight && observation.State == CHASE_AI_VISUAL_STATE.SUSPICIOUS && (searching || _suspicious || observation.DetectionRatio >= CONFIG.VisualSuspicionReactionThreshold);
            if (!shouldReact)
            {
                StopReactingToSight();
                return false;
            }
            if (!_suspicious)
            {
                _suspicious = true;
                MOVEMENT.SetPaused(true);
            }
            MOVEMENT.RotateTowardsDirection(observation.VisiblePosition - MOVEMENT.Position, CONFIG.VisualSuspicionRotationSpeed, deltaTime);
            return true;
        }

        public void StopReactingToSight()
        {
            if (_suspicious)
            {
                _suspicious = false;
                MOVEMENT.SetPaused(false);
            }
        }

        public void AbortForReason(SEARCH_END_REASON reason)
        {
            StopReactingToSight();
            LastEndReason = reason;
            _scanDuration = 0f;
            _section = -1;
        }

        public void Begin(Vector3 position, Vector3 direction, bool enforceTimeLimit = true, float maxDurationSeconds = MAX_SEARCH_TIME)
        {
            _section = -1;
            _challenger = -1;
            _scanDuration = 0f;
            _strongEvidence = false;
            _checkingNearby = false;
            _nearbyChecks = 0;
            _weakLeadSince = float.PositiveInfinity;
            _enforceTimeLimit = enforceTimeLimit;
            LastEndReason = SEARCH_END_REASON.NONE;
            _searchStarted = Time.time;
            _searchDeadline = enforceTimeLimit ? Time.time + Mathf.Max(4f, maxDurationSeconds) : float.PositiveInfinity;
            _evidenceExpires = Time.time + CONFIG.VisualEvidenceDuration;
            _nextReview = Time.time + CONFIG.VisualLoseTime;
            RECENTLY_VISITED_POINTS.Clear();
            Array.Clear(REVISIT_AFTER, 0, REVISIT_AFTER.Length);
            MOVEMENT.SetSpeed(CONFIG.EvidenceApproachSpeed);

            position.y = MOVEMENT.Position.y;
            Vector3 approach = position;
            if (direction != Vector3.zero && NavMesh.SamplePosition(position, out NavMeshHit origin, CONFIG.SampleRadius, MOVEMENT.AreaMask))
            {
                Vector3 predicted = origin.position + direction * CONFIG.ChaseOcclusionPredictionDistance;
                if (!NavMesh.Raycast(origin.position, predicted, out _, MOVEMENT.AreaMask))
                {
                    approach = predicted;
                }
            }
            _approaching = MOVEMENT.TrySetDestination(approach) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED;
            if (!_approaching)
            {
                MOVEMENT.Stop();
            }
        }

        public void Hear(ChaseAIAudioObservation audio)
        {
            if (audio.PerceivedIntensity < CONFIG.StrongNoiseThreshold && !audio.IsStrongRunningLead(CONFIG))
            {
                return;
            }
            int section = PREDICTION.SectionAt(audio.NoiseData.Position);
            if (section >= 0 && section < REVISIT_AFTER.Length)
            {
                REVISIT_AFTER[section] = 0f;
            }
            _strongEvidence = true;
            _nextReview = Time.time;
            _evidenceExpires = Mathf.Max(_evidenceExpires, Time.time + CONFIG.StrongNoiseEvidenceDuration);
        }

        public bool Tick(float deltaTime, bool hasLineOfSight)
        {
            if (hasLineOfSight && _enforceTimeLimit)
            {
                _searchDeadline = Mathf.Max(_searchDeadline, Time.time + CONFIG.VisualLoseTime);
            }
            if (_enforceTimeLimit && Time.time >= _searchDeadline)
            {
                LastEndReason = SEARCH_END_REASON.TIME_EXPIRED;
                return false;
            }
            if (_scanDuration > 0f && !_strongEvidence)
            {
                UpdateScan(deltaTime);
                return true;
            }

            CHASE_AI_MOVE_STATUS status = MOVEMENT.UpdateMovement(deltaTime);
            if (_approaching)
            {
                FaceMovement(deltaTime);
                _approaching = status == CHASE_AI_MOVE_STATUS.MOVING;
                if (_approaching && !_strongEvidence)
                {
                    return true;
                }
            }
            if (_section >= 0 && !_strongEvidence)
            {
                if (status == CHASE_AI_MOVE_STATUS.ARRIVED)
                {
                    BeginScan();
                    return true;
                }
                if (status == CHASE_AI_MOVE_STATUS.STUCK || status == CHASE_AI_MOVE_STATUS.PATH_FAILED || status == CHASE_AI_MOVE_STATUS.IDLE)
                {
                    REVISIT_AFTER[_section] = Time.time + 2f;
                    _section = -1;
                    _nextReview = Time.time;
                }
                else
                {
                    LookAlongRoute(deltaTime);
                }
            }
            if (!_strongEvidence && (Time.time < _nextReview || (_section >= 0 && Time.time < _committedUntil)))
            {
                return true;
            }
            _nextReview = Time.time + REVIEW_INTERVAL;
            if (_strongEvidence)
            {
                _strongEvidence = false;
                _scanDuration = 0f;
                _section = -1;
                _checkingNearby = false;
                _nearbyChecks = 0;
                _weakLeadSince = float.PositiveInfinity;
                _searchStarted = Time.time;
            }

            if (!_checkingNearby && HasDiffusePrediction())
            {
                BeginNearbyChecks();
            }
            if (_checkingNearby)
            {
                if (_section >= 0)
                {
                    return true;
                }
                if (_nearbyChecks >= MAX_NEARBY_CHECKS)
                {
                    LastEndReason = SEARCH_END_REASON.CANDIDATES_EXHAUSTED;
                    return false;
                }
            }

            var candidate = SelectSearchPoint(out bool rejectedByTimeBudget);
            if (_section >= 0)
            {
                float coverage = MeasureScanCoverage(MOVEMENT.CurrentDestination, out _);
                bool cleared = PREDICTION.IsCleared(_section) && PREDICTION.SectionWeights[_section] < 0.04f && coverage < MIN_SCAN_COVERAGE;
                if (!cleared)
                {
                    float currentScore = ScoreSearchPoint(_section, coverage, AGENT.remainingDistance);
                    bool better = candidate.Section >= 0 && candidate.Score > currentScore * SWITCH_RATIO + 0.045f;
                    if (!better || _challenger != candidate.Section)
                    {
                        _challenger = better ? candidate.Section : -1;
                        return true;
                    }
                }
                REVISIT_AFTER[_section] = Time.time + (cleared ? CLEARED_SECTION_DELAY : MIN_COMMIT_TIME);
                _section = -1;
            }

            if (candidate.Section < 0 && Time.time - _searchStarted < MIN_COMMIT_TIME)
            {
                return true;
            }
            _approaching = false;
            if (!_checkingNearby && (candidate.Section < 0 || (Time.time >= _evidenceExpires && candidate.Score < 0.11f)))
            {
                BeginNearbyChecks();
                candidate = SelectSearchPoint(out bool nearbyRejectedByTime);
                rejectedByTimeBudget |= nearbyRejectedByTime;
            }
            if (candidate.Section < 0)
            {
                if (!hasLineOfSight)
                {
                    LastEndReason = rejectedByTimeBudget ? SEARCH_END_REASON.TIME_EXPIRED : SEARCH_END_REASON.CANDIDATES_EXHAUSTED;
                }
                return hasLineOfSight;
            }

            MOVEMENT.SetSpeed(SearchTravelSpeed);
            if (MOVEMENT.TrySetDestination(candidate.Position) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
            {
                REVISIT_AFTER[candidate.Section] = Time.time + 2f;
                MOVEMENT.Stop();
                return true;
            }
            _section = candidate.Section;
            if (_checkingNearby)
            {
                _nearbyChecks++;
            }
            _plannedScanDirection = candidate.Facing;
            _focus = candidate.Position + candidate.Facing * 1.5f;
            _challenger = -1;
            _committedUntil = Time.time + MIN_COMMIT_TIME;
            return true;
        }

        private bool HasDiffusePrediction()
        {
            float sectionFocusThreshold = Mathf.Max(FOCUSED_SECTION_WEIGHT, 2.2f / Mathf.Max(1, PREDICTION.SectionCount));
            bool focused = PREDICTION.PeakWeight >= FOCUSED_CELL_WEIGHT;
            IReadOnlyList<float> weights = PREDICTION.SectionWeights;
            for (int i = 0; i < weights.Count; i++)
            {
                focused |= weights[i] >= sectionFocusThreshold;
            }
            if (focused || Time.time - _searchStarted < MIN_FOCUSED_SEARCH_TIME)
            {
                _weakLeadSince = float.PositiveInfinity;
                return false;
            }
            _weakLeadSince = Mathf.Min(_weakLeadSince, Time.time);
            return Time.time - _weakLeadSince >= WEAK_LEAD_DURATION;
        }

        private void BeginNearbyChecks()
        {
            _checkingNearby = true;
            _section = -1;
            _approaching = false;
            MOVEMENT.SetSpeed(CONFIG.WalkSpeed);
        }

        private float GetExpectedScanDuration()
        {
            return Mathf.Max(
                CONFIG.SearchWaitTime * CONFIG.AreaSearchActionTimeMultiplier / Mathf.Max(1, CONFIG.MinimumAngerSearchPointCount),
                CONFIG.AreaSearchSweepAngle * 2f / Mathf.Max(1f, CONFIG.SearchRotationSpeed));
        }

        private float SearchTravelSpeed => _checkingNearby ? CONFIG.WalkSpeed : CONFIG.EvidenceApproachSpeed;

        private bool HasEnoughRemainingTime(float pathLength, Vector3 facing)
        {
            if (!_enforceTimeLimit || float.IsPositiveInfinity(_searchDeadline))
            {
                return true;
            }
            float speed = Mathf.Max(0.5f, SearchTravelSpeed);
            float travelTime = pathLength / speed;
            float turnTime = Vector3.Angle(MOVEMENT.Forward, facing) / Mathf.Max(30f, CONFIG.VisualSuspicionRotationSpeed);
            float scanDuration = GetExpectedScanDuration();
            float required = travelTime + turnTime + scanDuration + REMAINING_TIME_MARGIN;
            return Time.time + required <= _searchDeadline;
        }

        private (int Section, Vector3 Position, Vector3 Facing, float Score) SelectSearchPoint(out bool anyRejectedByTime)
        {
            bool rejectedByTime = false;
            (int Section, Vector3 Position, Vector3 Facing, float Score) best = (-1, default, default, 0f);
            int sectionCount = PREDICTION.SectionCount;
            for (int section = 0; section < sectionCount; section++)
            {
                int peakIndex = PREDICTION.SectionPeaks[section];
                if (peakIndex < 0 || PREDICTION.SectionWeights[section] < 0.037f)
                {
                    continue;
                }
                Vector3 peak = SEARCH.Points[peakIndex];
                Vector3 center = PREDICTION.Topology.GetSectionCenter(section);
                center.y = peak.y;
                Vector3 point = Vector3.MoveTowards(center, MOVEMENT.Position, 1.3f);
                ConsiderPoint(section, point, false);
                if ((peak - point).sqrMagnitude > 1f)
                {
                    ConsiderPoint(section, peak, false);
                }
            }
            foreach (int index in PREDICTION.DoorwayPoints)
            {
                Vector3 point = SEARCH.Points[index];
                ConsiderPoint(PREDICTION.SectionAt(point), point, true);
            }
            anyRejectedByTime = rejectedByTime;
            return best;

            void ConsiderPoint(int section, Vector3 point, bool doorway)
            {
                if (section < 0 || section >= sectionCount || section == _section || Time.time < REVISIT_AFTER[section] || !NavMesh.SamplePosition(point, out NavMeshHit hit, CONFIG.SampleRadius, MOVEMENT.AreaMask) || PREDICTION.SectionAt(hit.position) != section)
                {
                    return;
                }
                point = hit.position;
                bool recentlyVisited = IsTooCloseToRecentlyVisitedPoint(point);
                if (_checkingNearby && (recentlyVisited || (point - MOVEMENT.Position).sqrMagnitude > MAX_NEARBY_PATH_LENGTH * MAX_NEARBY_PATH_LENGTH))
                {
                    return;
                }
                if (!AGENT.CalculatePath(point, PATH) || PATH.status != NavMeshPathStatus.PathComplete)
                {
                    return;
                }

                int count = PATH.GetCornersNonAlloc(CORNERS);
                Vector3[] corners = count == CORNERS.Length ? PATH.corners : CORNERS;
                count = corners == CORNERS ? count : corners.Length;
                float length = 0f;
                for (int i = 1; i < count; i++)
                {
                    length += Vector3.Distance(corners[i - 1], corners[i]);
                }
                if (_checkingNearby && length > MAX_NEARBY_PATH_LENGTH)
                {
                    return;
                }
                float coverage = MeasureScanCoverage(point, out Vector3 facing);
                if (_checkingNearby ? coverage < MIN_UNCHECKED_COVERAGE : coverage < MIN_SCAN_COVERAGE && PREDICTION.SectionWeights[section] < 0.037f)
                {
                    return;
                }
                if (!HasEnoughRemainingTime(length, facing))
                {
                    rejectedByTime = true;
                    return;
                }
                float score = _checkingNearby ? coverage * (doorway ? 1.25f : 1f) / (1f + length * 0.45f) : ScoreSearchPoint(section, coverage, length);
                if (recentlyVisited)
                {
                    score *= CONFIG.PatrolRecentPointWeightMultiplier;
                }
                if (score > best.Score)
                {
                    best = (section, point, facing, score);
                }
            }
        }

        private float ScoreSearchPoint(int section, float coverage, float distance)
        {
            float weight = Mathf.Lerp(PREDICTION.SectionWeights[section], coverage, COVERAGE_WEIGHT);
            return weight / (1f + distance * 0.12f);
        }

        private float MeasureScanCoverage(Vector3 position, out Vector3 facing)
        {
            Array.Clear(COVERAGE_BY_HEADING, 0, COVERAGE_BY_HEADING.Length);
            Vector3 eye = position + Vector3.up * (EYE_TRANS.position.y - MOVEMENT.Position.y);
            float halfSweep = (CONFIG.HorizontalSightAngle + CONFIG.AreaSearchSweepAngle) * 0.5f;
            float cosine = Mathf.Cos(Mathf.Min(180f, halfSweep) * Mathf.Deg2Rad);
            float rangeSquared = CONFIG.SightRange * CONFIG.SightRange;
            for (int i = 0; i < SEARCH.Points.Count; i++)
            {
                float weight = SEARCH.Weights[i];
                if (weight < 0.0005f || (_checkingNearby ? PREDICTION.WasChecked(i) : PREDICTION.IsCurrentlyVisible(i)))
                {
                    continue;
                }
                Vector3 offset = SEARCH.Points[i] - eye;
                offset.y = 0f;
                float squaredDistance = offset.sqrMagnitude;
                if (squaredDistance > rangeSquared || (squaredDistance > 0.001f && Physics.Raycast(eye, offset, Mathf.Sqrt(squaredDistance), SEARCH.Map.ObstacleMask, QueryTriggerInteraction.Ignore)))
                {
                    continue;
                }
                Vector3 direction = squaredDistance > 0.0001f ? offset.normalized : Vector3.forward;
                for (int heading = 0; heading < SCAN_HEADING_COUNT; heading++)
                {
                    if (squaredDistance < 0.25f || Vector3.Dot(direction, SCAN_HEADINGS[heading]) >= cosine)
                    {
                        COVERAGE_BY_HEADING[heading] += weight;
                    }
                }
            }
            facing = MOVEMENT.Forward;
            float best = 0f;
            for (int heading = 0; heading < SCAN_HEADING_COUNT; heading++)
            {
                float coverage = COVERAGE_BY_HEADING[heading];
                bool sameCoverage = coverage > 0f && Mathf.Approximately(coverage, best);
                if (coverage > best || (sameCoverage && Vector3.Dot(SCAN_HEADINGS[heading], MOVEMENT.Forward) > Vector3.Dot(facing, MOVEMENT.Forward)))
                {
                    best = coverage;
                    facing = SCAN_HEADINGS[heading];
                }
            }
            return best;
        }

        private void LookAlongRoute(float deltaTime)
        {
            Vector3 direction = AGENT.desiredVelocity;
            Vector3 toFocus = _focus - EYE_TRANS.position;
            toFocus.y = 0f;
            if (Vector3.Dot(direction, toFocus) > 0f && toFocus.sqrMagnitude > 0.25f && toFocus.magnitude <= CONFIG.SightRange && !Physics.Raycast(EYE_TRANS.position, toFocus, toFocus.magnitude, SEARCH.Map.ObstacleMask, QueryTriggerInteraction.Ignore))
            {
                direction = Vector3.RotateTowards(direction.normalized, toFocus.normalized, 55f * Mathf.Deg2Rad, 0f);
            }
            MOVEMENT.RotateTowardsDirection(direction, CONFIG.VisualSuspicionRotationSpeed, deltaTime);
        }

        private void BeginScan()
        {
            MOVEMENT.SetSpeed(CONFIG.WalkSpeed);
            if (MeasureScanCoverage(MOVEMENT.Position, out _scanDirection) <= 0f)
            {
                _scanDirection = _plannedScanDirection;
            }
            _scanTime = 0f;
            _scanDuration = GetExpectedScanDuration();
        }

        private void UpdateScan(float deltaTime)
        {
            if (_scanTime == 0f && Vector3.Angle(MOVEMENT.Forward, _scanDirection) > 3f)
            {
                MOVEMENT.RotateTowardsDirection(_scanDirection, CONFIG.VisualSuspicionRotationSpeed, deltaTime);
                return;
            }
            _scanTime += deltaTime;
            float progress = _scanTime / _scanDuration;
            float halfSweepAngle = CONFIG.AreaSearchSweepAngle * 0.5f;
            float angle;
            if (progress < 0.25f)
            {
                angle = Mathf.Lerp(0f, -halfSweepAngle, progress / 0.25f);
            }
            else if (progress < 0.75f)
            {
                angle = Mathf.Lerp(-halfSweepAngle, halfSweepAngle, (progress - 0.25f) / 0.5f);
            }
            else
            {
                angle = Mathf.Lerp(halfSweepAngle, 0f, (progress - 0.75f) / 0.25f);
            }
            MOVEMENT.RotateTowardsDirection(Quaternion.AngleAxis(angle, Vector3.up) * _scanDirection, CONFIG.SearchRotationSpeed, deltaTime);
            if (_scanTime >= _scanDuration)
            {
                RECENTLY_VISITED_POINTS.Add(MOVEMENT.Position);
                while (RECENTLY_VISITED_POINTS.Count > CONFIG.RecentSearchPointHistoryCapacity)
                {
                    RECENTLY_VISITED_POINTS.RemoveAt(0);
                }
                REVISIT_AFTER[_section] = Time.time + CLEARED_SECTION_DELAY;
                _section = -1;
                _scanDuration = 0f;
                _nextReview = Time.time;
            }
        }

        private bool IsTooCloseToRecentlyVisitedPoint(Vector3 candidatePosition)
        {
            float squaredAvoidanceDistance = CONFIG.RecentSearchPointAvoidanceDistance * CONFIG.RecentSearchPointAvoidanceDistance;
            foreach (Vector3 recent in RECENTLY_VISITED_POINTS)
            {
                Vector3 offset = recent - candidatePosition;
                offset.y = 0f;
                if (offset.sqrMagnitude < squaredAvoidanceDistance)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
