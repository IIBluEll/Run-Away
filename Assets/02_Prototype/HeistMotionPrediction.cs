using System;
using System.Collections.Generic;
using HideSeek.AI;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class HeistMotionPrediction
    {
        private static readonly Vector3[] HEADINGS = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
        private const float CHECK_MEMORY = 0.8f;
        private const float CHECK_VISUAL_TIME = 2.2f;
        private const float UNOBSERVED_TRAVEL_SPEED = 3.25f;
        private const int STOPPING_TRAVEL_STEPS = 7;
        public const int SECTION_COUNT = 12;
        private readonly float[] SECTION_WEIGHTS = new float[SECTION_COUNT];
        private readonly int[] SECTION_PEAKS = new int[SECTION_COUNT];
        private readonly int[] SECTION_SIZES = new int[SECTION_COUNT];
        private readonly int[] CHECKED_COUNTS = new int[SECTION_COUNT];
        private readonly int[] SECTIONS;
        private readonly bool[] DOORWAY_OR_JUNCTION;
        private readonly float[] STOP_CHANCES;
        private readonly float[] STOPPED_WEIGHTS;
        private readonly List<int> DOORWAY_POINTS = new();
        private readonly HeistSearchMap MAP;
        private readonly float[] LAST_VISIBLE;
        private readonly float[] LAST_REDUCED;
        private float[] _headings;
        private float[] _nextHeadings;
        private float _previousTick;
        private float _travelCredit;
        private int _travelSteps;

        public float? ObservedSpeed { get; private set; }
        public Vector3 ObservedDirection { get; private set; }
        public IReadOnlyList<float> LastReduced => LAST_REDUCED;
        public static float CheckVisualTime => CHECK_VISUAL_TIME;
        public bool IsCurrentlyVisible(int point) => LAST_VISIBLE[point] == _previousTick;
        public bool WasChecked(int point) => LAST_VISIBLE[point] != float.NegativeInfinity;
        public IReadOnlyList<float> SectionWeights => SECTION_WEIGHTS;
        public IReadOnlyList<int> SectionPeaks => SECTION_PEAKS;
        public IReadOnlyList<int> DoorwayPoints => DOORWAY_POINTS;
        public IReadOnlyList<float> StoppedWeights => STOPPED_WEIGHTS;
        public float PeakWeight { get; private set; }
        public float StoppedShare { get; private set; }
        public bool IsCleared(int section) => SECTION_SIZES[section] > 0 && CHECKED_COUNTS[section] >= SECTION_SIZES[section] * 0.8f;

        public static int SectionAt(Vector3 point)
        {
            int column = Mathf.Clamp((int)(point.x / 6f), 0, 3);
            int row = point.z < 6f ? 0 : point.z < 10f ? 1 : 2;
            return row * 4 + column;
        }

        public HeistMotionPrediction(HeistSearchMap map)
        {
            MAP = map;
            LAST_VISIBLE = new float[map.Points.Count];
            LAST_REDUCED = new float[map.Points.Count];
            SECTIONS = new int[map.Points.Count];
            DOORWAY_OR_JUNCTION = new bool[map.Points.Count];
            STOP_CHANCES = new float[map.Points.Count];
            STOPPED_WEIGHTS = new float[map.Points.Count];
            _headings = new float[map.Points.Count * HEADINGS.Length];
            _nextHeadings = new float[_headings.Length];
            BuildTopology();
        }

        private void BuildTopology()
        {
            int[] exitCounts = new int[MAP.Points.Count];
            for (int point = 0; point < MAP.Points.Count; point++)
            {
                SECTIONS[point] = SectionAt(MAP.Points[point]);
                SECTION_SIZES[SECTIONS[point]]++;
            }
            var doorwaySides = new Dictionary<(int Section, int Neighbor), List<int>>();
            for (int point = 0; point < MAP.Points.Count; point++)
            {
                int section = SECTIONS[point];
                for (int heading = 0; heading < HEADINGS.Length; heading++)
                {
                    int next = MAP.GetNeighbor(point, heading);
                    if (next < 0)
                    {
                        continue;
                    }
                    exitCounts[point]++;
                    int neighbor = SECTIONS[next];
                    // Adjacent hall sections are partitions of the same corridor.
                    if (section == neighbor || (section / 4 == 1 && neighbor / 4 == 1))
                    {
                        continue;
                    }
                    DOORWAY_OR_JUNCTION[point] = true;
                    if (!doorwaySides.TryGetValue((section, neighbor), out List<int> points))
                    {
                        points = new List<int>();
                        doorwaySides.Add((section, neighbor), points);
                    }
                    points.Add(point);
                }
            }
            for (int point = 0; point < exitCounts.Length; point++)
            {
                if (exitCounts[point] < 3 || DOORWAY_OR_JUNCTION[point])
                {
                    continue;
                }
                // A narrow passage feeding into multiple routes is a junction.
                for (int heading = 0; heading < HEADINGS.Length; heading++)
                {
                    int next = MAP.GetNeighbor(point, heading);
                    if (next >= 0 && exitCounts[next] <= 2)
                    {
                        DOORWAY_OR_JUNCTION[point] = true;
                        break;
                    }
                }
            }
            for (int point = 0; point < exitCounts.Length; point++)
            {
                STOP_CHANCES[point] = DOORWAY_OR_JUNCTION[point] ? 0.14f : exitCounts[point] < HEADINGS.Length ? 0.10f : 0.025f;
            }
            foreach (List<int> points in doorwaySides.Values)
            {
                Vector3 center = Vector3.zero;
                foreach (int point in points)
                {
                    center += MAP.Points[point];
                }
                center /= points.Count;
                int closest = points[0];
                foreach (int point in points)
                {
                    if ((MAP.Points[point] - center).sqrMagnitude < (MAP.Points[closest] - center).sqrMagnitude)
                    {
                        closest = point;
                    }
                }
                DOORWAY_POINTS.Add(closest);
            }
        }

        public void Begin(int point, Vector3 direction, float? speed, float[] weights)
        {
            Array.Clear(_headings, 0, _headings.Length);
            Array.Clear(STOPPED_WEIGHTS, 0, STOPPED_WEIGHTS.Length);
            Array.Fill(LAST_VISIBLE, float.NegativeInfinity);
            Array.Fill(LAST_REDUCED, float.NegativeInfinity);
            ObservedSpeed = speed;
            ObservedDirection = direction;
            _previousTick = Time.time;
            _travelCredit = 0f;
            _travelSteps = 0;
            if (point < 0)
            {
                UpdateSections(weights);
                return;
            }

            int start = point * HEADINGS.Length;
            float total = 0f;
            float stoppedShare = speed == 0f ? 0.55f : 0f;
            STOPPED_WEIGHTS[point] = stoppedShare;
            for (int heading = 0; heading < HEADINGS.Length; heading++)
            {
                float forward = Mathf.Max(0f, Vector3.Dot(direction, HEADINGS[heading]));
                float weight = 2.5f * forward * forward + 0.22f;
                _headings[start + heading] = weight;
                total += weight;
            }
            for (int heading = 0; heading < HEADINGS.Length; heading++)
            {
                _headings[start + heading] *= (1f - stoppedShare) / total;
            }
            weights[point] = 1f;
            UpdateSections(weights);
        }

        public void AddEvidence(int point, float strength, float[] weights)
        {
            int start = point * HEADINGS.Length;
            for (int heading = 0; heading < HEADINGS.Length; heading++)
            {
                _headings[start + heading] += strength / HEADINGS.Length;
            }
            weights[point] += strength;
            LAST_VISIBLE[point] = float.NegativeInfinity;
            LAST_REDUCED[point] = float.NegativeInfinity;
            UpdateSections(weights);
        }

        private void UpdateSections(float[] weights)
        {
            Array.Clear(SECTION_WEIGHTS, 0, SECTION_COUNT);
            Array.Clear(CHECKED_COUNTS, 0, SECTION_COUNT);
            Array.Fill(SECTION_PEAKS, -1);
            PeakWeight = 0f;
            float remainingWeight = 0f;
            float stoppedWeight = 0f;
            for (int i = 0; i < weights.Length; i++)
            {
                int section = SECTIONS[i];
                if (Time.time - LAST_VISIBLE[i] < CHECK_MEMORY)
                {
                    CHECKED_COUNTS[section]++;
                }
                if (IsCurrentlyVisible(i))
                {
                    continue;
                }
                if (weights[i] <= 0f)
                {
                    continue;
                }
                SECTION_WEIGHTS[section] += weights[i];
                remainingWeight += weights[i];
                stoppedWeight += STOPPED_WEIGHTS[i];
                int peak = SECTION_PEAKS[section];
                if (peak < 0 || weights[i] > weights[peak])
                {
                    SECTION_PEAKS[section] = i;
                }
                PeakWeight = Mathf.Max(PeakWeight, weights[i]);
            }
            StoppedShare = remainingWeight > 0f ? stoppedWeight / remainingWeight : 0f;
        }

        public Vector3 GetHeading(int point)
        {
            Vector3 direction = Vector3.zero;
            for (int heading = 0; heading < HEADINGS.Length; heading++)
            {
                direction += HEADINGS[heading] * _headings[point * HEADINGS.Length + heading];
            }
            return direction.sqrMagnitude > 0.0000001f ? direction.normalized : ObservedDirection;
        }

        public void Tick(Vector3 eye, Vector3 forward, ChaseAIConfig config, bool canClearVisiblePoints, float[] weights)
        {
            float now = Time.time;
            float plausibleSpeed = Mathf.Clamp(ObservedSpeed ?? UNOBSERVED_TRAVEL_SPEED, 1.2f, 5.4f);
            // The graph uses one-meter cells. Carry partial travel time into the next update.
            _travelCredit += Mathf.Clamp(now - _previousTick, 0f, 0.5f) * plausibleSpeed;
            _previousTick = now;
            while (_travelCredit >= 1f)
            {
                SpreadHeadings();
                _travelCredit -= 1f;
                _travelSteps++;
            }
            if (_travelSteps == 0)
            {
                return;
            }

            float cosine = Mathf.Cos(config.HorizontalSightAngle * 0.5f * Mathf.Deg2Rad);
            float total = 0f;
            for (int point = 0; point < weights.Length; point++)
            {
                int start = point * HEADINGS.Length;
                Vector3 offset = MAP.Points[point] - eye;
                offset.y = 0f;
                float distance = offset.magnitude;
                bool isVisible = canClearVisiblePoints && distance <= config.SightRange && (distance < 0.5f || Vector3.Dot(offset / distance, forward) >= cosine) && !Physics.Raycast(eye, offset, distance, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore);
                float weight = 0f;
                for (int heading = 0; heading < HEADINGS.Length; heading++)
                {
                    weight += _headings[start + heading];
                }

                // Recent negative evidence still matters after the guard turns away.
                if (isVisible)
                {
                    LAST_VISIBLE[point] = now;
                    if (weight + STOPPED_WEIGHTS[point] >= 0.0015f && now - LAST_REDUCED[point] > 0.65f)
                    {
                        LAST_REDUCED[point] = now;
                    }
                    STOPPED_WEIGHTS[point] = 0f;
                }
                float sinceVisible = now - LAST_VISIBLE[point];
                // A player can enter a cell again as soon as it leaves the guard's view.
                float multiplier = isVisible ? 0.035f : Mathf.Lerp(0.84f, 1f, Mathf.Clamp01(sinceVisible / CHECK_MEMORY));
                for (int heading = 0; heading < HEADINGS.Length; heading++)
                {
                    _headings[start + heading] *= multiplier;
                }
                weights[point] = weight * multiplier + STOPPED_WEIGHTS[point];
                total += weights[point];
            }

            if (total <= 0.000001f)
            {
                Array.Clear(weights, 0, weights.Length);
                Array.Clear(_headings, 0, _headings.Length);
                Array.Clear(STOPPED_WEIGHTS, 0, STOPPED_WEIGHTS.Length);
                UpdateSections(weights);
                return;
            }
            for (int point = 0; point < weights.Length; point++)
            {
                weights[point] /= total;
                STOPPED_WEIGHTS[point] /= total;
            }
            for (int state = 0; state < _headings.Length; state++)
            {
                _headings[state] /= total;
            }
            UpdateSections(weights);
        }

        private void SpreadHeadings()
        {
            Array.Clear(_nextHeadings, 0, _nextHeadings.Length);
            float momentum = Mathf.Lerp(4.2f, 1.9f, Mathf.Clamp01(_travelSteps / 5f));
            for (int point = 0; point < MAP.Points.Count; point++)
            {
                bool branching = DOORWAY_OR_JUNCTION[point];
                float stay = (ObservedSpeed ?? UNOBSERVED_TRAVEL_SPEED) >= 2.5f ? 0.55f : 1.65f;
                if (branching)
                {
                    stay += 0.85f;
                }
                int start = point * HEADINGS.Length;
                for (int heading = 0; heading < HEADINGS.Length; heading++)
                {
                    float weight = _headings[start + heading];
                    if (weight < 0.0000001f)
                    {
                        continue;
                    }
                    float total = stay;
                    for (int turn = 0; turn < HEADINGS.Length; turn++)
                    {
                        if (MAP.GetNeighbor(point, turn) >= 0)
                        {
                            total += TurnWeight(heading, turn, momentum, branching);
                        }
                    }
                    _nextHeadings[start + heading] += weight * stay / total;
                    for (int turn = 0; turn < HEADINGS.Length; turn++)
                    {
                        int next = MAP.GetNeighbor(point, turn);
                        if (next >= 0)
                        {
                            _nextHeadings[next * HEADINGS.Length + turn] += weight * TurnWeight(heading, turn, momentum, branching) / total;
                        }
                    }
                }
            }
            if (_travelSteps < STOPPING_TRAVEL_STEPS)
            {
                KeepNearbyStoppedCandidates();
            }
            (_headings, _nextHeadings) = (_nextHeadings, _headings);
        }

        private void KeepNearbyStoppedCandidates()
        {
            // During the first few steps, some players stop. Keep that weight at the reached cell.
            for (int point = 0; point < MAP.Points.Count; point++)
            {
                int start = point * HEADINGS.Length;
                for (int heading = 0; heading < HEADINGS.Length; heading++)
                {
                    int state = start + heading;
                    float stopped = _nextHeadings[state] * STOP_CHANCES[point];
                    _nextHeadings[state] -= stopped;
                    STOPPED_WEIGHTS[point] += stopped;
                }
            }
        }

        private static float TurnWeight(int heading, int next, float momentum, bool branching)
        {
            if (heading == next)
            {
                return momentum;
            }
            if ((heading + 2) % HEADINGS.Length == next)
            {
                return branching ? 0.55f : 0.14f;
            }
            return branching ? 1.9f : 0.8f;
        }
    }
}
