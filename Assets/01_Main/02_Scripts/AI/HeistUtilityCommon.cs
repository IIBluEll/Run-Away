using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.AI
{
    internal enum CIVILIAN_PERSONALITY
    {
        TIMID,
        FEARFUL,
        REPORTER
    }

    internal readonly struct UtilityCandidate
    {
        public int ActionCode { get; }
        public string ActionName { get; }
        public int TargetId { get; }
        public Vector3 Destination { get; }
        public float PathLength { get; }
        public int SourceClueId { get; }
        public float Score { get; }
        public string Summary { get; }

        public UtilityCandidate(
            int actionCode,
            string actionName,
            int targetId,
            Vector3 destination,
            float pathLength,
            int sourceClueId,
            float score,
            string summary)
        {
            ActionCode = actionCode;
            ActionName = actionName;
            TargetId = targetId;
            Destination = destination;
            PathLength = pathLength;
            SourceClueId = sourceClueId;
            Score = score;
            Summary = summary;
        }

        public bool Matches(int actionCode, int targetId)
        {
            return ActionCode == actionCode && TargetId == targetId;
        }
    }

    internal readonly struct RejectedCandidateInfo
    {
        public string Summary { get; }
        public string Reason { get; }

        public RejectedCandidateInfo(string summary, string reason)
        {
            Summary = summary;
            Reason = reason;
        }
    }

    internal readonly struct StateTransitionRecord
    {
        public float Time { get; }
        public string ActorName { get; }
        public string FromState { get; }
        public string ToState { get; }
        public int ClueId { get; }
        public string Reason { get; }

        public StateTransitionRecord(float time, string actorName, string fromState, string toState, int clueId, string reason)
        {
            Time = time;
            ActorName = actorName;
            FromState = fromState;
            ToState = toState;
            ClueId = clueId;
            Reason = reason;
        }
    }

    internal sealed class HeistDebugLogBuffer
    {
        private const int CAPACITY = 12;
        private readonly List<StateTransitionRecord> _records = new(CAPACITY + 1);

        public IReadOnlyList<StateTransitionRecord> Records => _records;

        public void Clear()
        {
            _records.Clear();
        }

        public void Record(string actorName, string fromState, string toState, int clueId, string reason)
        {
            if (fromState == toState)
            {
                return;
            }
            StateTransitionRecord entry = new(Time.time, actorName, fromState, toState, clueId, reason);
            _records.Add(entry);
            while (_records.Count > CAPACITY)
            {
                _records.RemoveAt(0);
            }
        }
    }

    internal static class HeistUtilityMath
    {
        private static readonly NavMeshPath SCRATCH_PATH = new();
        private static readonly Vector3[] SCRATCH_CORNERS = new Vector3[32];

        // Section 4.2: Score = 100 * (0.40 * Strength + 0.25 * Freshness + 0.20 * Accessibility + 0.15 * RoleFit)
        public static float ScoreInvestigationOrAlert(float strength, float freshness, float pathLength, float roleFit)
        {
            float accessibility = 1f / (1f + Mathf.Max(0f, pathLength) / 6f);
            return 100f * (0.40f * Mathf.Clamp01(strength)
                         + 0.25f * Mathf.Clamp01(freshness)
                         + 0.20f * accessibility
                         + 0.15f * Mathf.Clamp01(roleFit));
        }

        // Section 6.1: Score = 100 * (0.60 * Need + 0.25 * Preference + 0.15 * Accessibility)
        public static float ScoreCivilianRoutine(float need, float preference, float pathLength)
        {
            float accessibility = 1f / (1f + Mathf.Max(0f, pathLength) / 6f);
            return 100f * (0.60f * Mathf.Clamp01(need)
                         + 0.25f * Mathf.Clamp01(preference)
                         + 0.15f * accessibility);
        }

        // Section 6.3: SafeScore = 100 * (0.45 * Occlusion + 0.35 * RouteSafety + 0.20 * Accessibility)
        public static float ScoreSafeSpot(float occlusion, float routeSafety, float pathLength)
        {
            float accessibility = 1f / (1f + Mathf.Max(0f, pathLength) / 8f);
            return 100f * (0.45f * Mathf.Clamp01(occlusion)
                         + 0.35f * Mathf.Clamp01(routeSafety)
                         + 0.20f * accessibility);
        }

        // Section 8.2: RoomScore = 100 * (0.40 * Accessibility + 0.35 * ReportRelevance + 0.25 * UncheckedRatio)
        public static float ScorePoliceRoom(float pathLength, float reportRelevance, float uncheckedRatio)
        {
            float accessibility = 1f / (1f + Mathf.Max(0f, pathLength) / 8f);
            return 100f * (0.40f * accessibility
                         + 0.35f * Mathf.Clamp01(reportRelevance)
                         + 0.25f * Mathf.Clamp01(uncheckedRatio));
        }

        public static bool TryComputeNavMeshPathLength(
            NavMeshAgent agent,
            Vector3 destination,
            float sampleRadius,
            out Vector3 sampledDestination,
            out float pathLength,
            out float minDistanceToThreat,
            Vector3? threatReference = null)
        {
            sampledDestination = destination;
            pathLength = float.PositiveInfinity;
            minDistanceToThreat = float.PositiveInfinity;

            if (agent == null || !agent.isActiveAndEnabled || !agent.isOnNavMesh)
            {
                return false;
            }
            if (!NavMesh.SamplePosition(destination, out NavMeshHit hit, Mathf.Max(0.4f, sampleRadius), agent.areaMask))
            {
                return false;
            }
            sampledDestination = hit.position;
            SCRATCH_PATH.ClearCorners();
            if (!agent.CalculatePath(sampledDestination, SCRATCH_PATH) || SCRATCH_PATH.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            int count = SCRATCH_PATH.GetCornersNonAlloc(SCRATCH_CORNERS);
            Vector3[] corners = count == SCRATCH_CORNERS.Length ? SCRATCH_PATH.corners : SCRATCH_CORNERS;
            count = corners == SCRATCH_CORNERS ? count : corners.Length;
            float total = 0f;
            if (threatReference.HasValue)
            {
                Vector3 threat = threatReference.Value;
                threat.y = 0f;
                for (int i = 0; i < count; i++)
                {
                    Vector3 corner = corners[i];
                    corner.y = 0f;
                    minDistanceToThreat = Mathf.Min(minDistanceToThreat, Vector3.Distance(corner, threat));
                    if (i > 0)
                    {
                        Vector3 prev = corners[i - 1];
                        prev.y = 0f;
                        minDistanceToThreat = Mathf.Min(minDistanceToThreat, DistancePointToSegment(threat, prev, corner));
                    }
                }
            }
            for (int i = 1; i < count; i++)
            {
                total += Vector3.Distance(corners[i - 1], corners[i]);
            }
            pathLength = total;
            return true;
        }

        private static float DistancePointToSegment(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq <= 0.0001f)
            {
                return Vector3.Distance(p, a);
            }
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / lenSq);
            return Vector3.Distance(p, a + ab * t);
        }
    }

    // Enforces Section 4.3 anti-oscillation rules: 0.25s review interval, 1.0s minimum hold, +12 margin for 2 consecutive evaluations, 2s unreachable exclusion.
    internal sealed class UtilityDecisionGovernor
    {
        public const float REVIEW_INTERVAL = 0.25f;
        public const float DEFAULT_HOLD_DURATION = 1.0f;
        public const float SWITCH_SCORE_MARGIN = 12.0f;
        public const int REQUIRED_CONSECUTIVE_WINS = 2;
        public const float UNREACHABLE_COOLDOWN = 2.0f;

        private readonly Dictionary<(int ActionCode, int TargetId), float> _excludedUntil = new();
        private readonly List<UtilityCandidate> _topCandidates = new(4);
        private readonly List<RejectedCandidateInfo> _rejectedCandidates = new(4);

        private int _challengerAction = -1;
        private int _challengerTarget = -1;
        private int _consecutiveWins;
        private float _nextEvaluationTime;
        private float _lockedUntil;

        public IReadOnlyList<UtilityCandidate> TopCandidates => _topCandidates;
        public IReadOnlyList<RejectedCandidateInfo> RejectedCandidates => _rejectedCandidates;
        public float RemainingLockTime => Mathf.Max(0f, _lockedUntil - Time.time);
        public int ConsecutiveChallengerWins => _consecutiveWins;

        public void ExcludeFailedTarget(int actionCode, int targetId, float now)
        {
            _excludedUntil[(actionCode, targetId)] = now + UNREACHABLE_COOLDOWN;
            _nextEvaluationTime = now;
            _lockedUntil = 0f;
            ResetChallenger();
        }

        public bool IsExcluded(int actionCode, int targetId, float now)
        {
            return _excludedUntil.TryGetValue((actionCode, targetId), out float until) && now < until;
        }

        public void UnlockForEmergencyOrCompletion(float now)
        {
            _lockedUntil = 0f;
            _nextEvaluationTime = now;
            ResetChallenger();
        }

        public void NotifyCommitted(float now, float holdDuration = DEFAULT_HOLD_DURATION)
        {
            _lockedUntil = now + Mathf.Max(0f, holdDuration);
            _nextEvaluationTime = now + REVIEW_INTERVAL;
            ResetChallenger();
        }

        public void ClearEvaluationBuffers()
        {
            _topCandidates.Clear();
            _rejectedCandidates.Clear();
        }

        public void RecordRejected(string summary, string reason)
        {
            if (_rejectedCandidates.Count < 4)
            {
                _rejectedCandidates.Add(new RejectedCandidateInfo(summary, reason));
            }
        }

        public bool IsReadyToEvaluate(float now, bool forceImmediate)
        {
            return forceImmediate || now >= _nextEvaluationTime;
        }

        public bool EvaluateAndDecide(
            List<UtilityCandidate> candidates,
            int currentActionCode,
            int currentTargetId,
            bool currentActionStillValid,
            float now,
            out UtilityCandidate chosen)
        {
            _nextEvaluationTime = now + REVIEW_INTERVAL;
            candidates.Sort((a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0)
                {
                    return cmp;
                }
                // Tie-breaking (Section 4.3): current action first, then shorter path, then fixed TargetId.
                bool aCurrent = a.Matches(currentActionCode, currentTargetId);
                bool bCurrent = b.Matches(currentActionCode, currentTargetId);
                if (aCurrent != bCurrent)
                {
                    return aCurrent ? -1 : 1;
                }
                int pathCmp = a.PathLength.CompareTo(b.PathLength);
                if (pathCmp != 0)
                {
                    return pathCmp;
                }
                int targetCmp = a.TargetId.CompareTo(b.TargetId);
                return targetCmp != 0 ? targetCmp : a.ActionCode.CompareTo(b.ActionCode);
            });

            _topCandidates.Clear();
            for (int i = 0; i < Mathf.Min(3, candidates.Count); i++)
            {
                _topCandidates.Add(candidates[i]);
            }

            if (candidates.Count == 0)
            {
                chosen = default;
                ResetChallenger();
                return false;
            }

            UtilityCandidate best = candidates[0];
            if (!currentActionStillValid)
            {
                ResetChallenger();
                chosen = best;
                return true;
            }

            float currentScore = 0f;
            UtilityCandidate currentCandidate = best;
            bool foundCurrent = false;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Matches(currentActionCode, currentTargetId))
                {
                    currentScore = candidates[i].Score;
                    currentCandidate = candidates[i];
                    foundCurrent = true;
                    break;
                }
            }

            if (!foundCurrent)
            {
                ResetChallenger();
                chosen = best;
                return true;
            }

            if (best.Matches(currentActionCode, currentTargetId))
            {
                ResetChallenger();
                chosen = currentCandidate;
                return false;
            }

            // Still inside minimum commitment window: remember observation only, do not increment consecutive wins yet (Section 4.4).
            if (now < _lockedUntil)
            {
                chosen = currentCandidate;
                return false;
            }

            if (best.Score >= currentScore + SWITCH_SCORE_MARGIN)
            {
                if (_challengerAction == best.ActionCode && _challengerTarget == best.TargetId)
                {
                    _consecutiveWins++;
                }
                else
                {
                    _challengerAction = best.ActionCode;
                    _challengerTarget = best.TargetId;
                    _consecutiveWins = 1;
                }

                if (_consecutiveWins >= REQUIRED_CONSECUTIVE_WINS)
                {
                    ResetChallenger();
                    chosen = best;
                    return true;
                }
            }
            else
            {
                ResetChallenger();
            }

            chosen = currentCandidate;
            return false;
        }

        private void ResetChallenger()
        {
            _challengerAction = -1;
            _challengerTarget = -1;
            _consecutiveWins = 0;
        }
    }
}
