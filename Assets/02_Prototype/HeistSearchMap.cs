using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using HideSeek.AI;

namespace RunAway.Prototype
{
    internal sealed class HeistSearchMap
    {
        private static readonly Vector2Int[] NEIGHBORS = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
        private readonly List<Vector3> POINTS = new();
        private readonly int[,] LINKS;

        public IReadOnlyList<Vector3> Points => POINTS;
        public int GetNeighbor(int point, int heading) => LINKS[point, heading];

        public HeistSearchMap()
        {
            int[,] cells = new int[HeistMap.WIDTH, HeistMap.DEPTH];
            for (int x = 0; x < HeistMap.WIDTH; x++)
            {
                for (int z = 0; z < HeistMap.DEPTH; z++)
                {
                    cells[x, z] = -1;
                    if (NavMesh.SamplePosition(new Vector3(x + 0.5f, 0f, z + 0.5f), out NavMeshHit hit, 0.36f, NavMesh.AllAreas))
                    {
                        cells[x, z] = POINTS.Count;
                        POINTS.Add(hit.position);
                    }
                }
            }

            LINKS = new int[POINTS.Count, NEIGHBORS.Length];
            for (int x = 0; x < HeistMap.WIDTH; x++)
            {
                for (int z = 0; z < HeistMap.DEPTH; z++)
                {
                    int index = cells[x, z];
                    if (index < 0)
                    {
                        continue;
                    }
                    for (int i = 0; i < NEIGHBORS.Length; i++)
                    {
                        int nextX = x + NEIGHBORS[i].x;
                        int nextZ = z + NEIGHBORS[i].y;
                        int next = nextX >= 0 && nextX < HeistMap.WIDTH && nextZ >= 0 && nextZ < HeistMap.DEPTH ? cells[nextX, nextZ] : -1;
                        LINKS[index, i] = next >= 0 && !NavMesh.Raycast(POINTS[index], POINTS[next], out _, NavMesh.AllAreas) ? next : -1;
                    }
                }
            }
        }

        public int FindNearest(Vector3 position)
        {
            int nearest = -1;
            float distance = float.PositiveInfinity;
            Vector3 origin = new(position.x, 0.7f, position.z);
            for (int i = 0; i < POINTS.Count; i++)
            {
                Vector3 offset = new(POINTS[i].x - position.x, 0f, POINTS[i].z - position.z);
                float squaredDistance = offset.sqrMagnitude;
                if (squaredDistance < distance && !Physics.Raycast(origin, offset, Mathf.Sqrt(squaredDistance), HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore))
                {
                    nearest = i;
                    distance = squaredDistance;
                }
            }
            return nearest;
        }

        public void Spread(float[] weights, float[] nextWeights, Vector3 direction, float directionWeight)
        {
            System.Array.Clear(nextWeights, 0, nextWeights.Length);
            for (int i = 0; i < POINTS.Count; i++)
            {
                float weight = weights[i];
                if (weight <= 0f)
                {
                    continue;
                }
                float total = 1.15f;
                for (int j = 0; j < NEIGHBORS.Length; j++)
                {
                    if (LINKS[i, j] >= 0)
                    {
                        Vector2Int offset = NEIGHBORS[j];
                        total += 1f + directionWeight * Mathf.Max(0f, direction.x * offset.x + direction.z * offset.y);
                    }
                }
                nextWeights[i] += weight * 1.15f / total;
                for (int j = 0; j < NEIGHBORS.Length; j++)
                {
                    int next = LINKS[i, j];
                    if (next >= 0)
                    {
                        Vector2Int offset = NEIGHBORS[j];
                        float bias = 1f + directionWeight * Mathf.Max(0f, direction.x * offset.x + direction.z * offset.y);
                        nextWeights[next] += weight * bias / total;
                    }
                }
            }
        }
    }

    internal sealed class HeistSearch
    {
        private readonly HeistSearchMap MAP;
        private readonly float[] RETRY_TIMES;
        private readonly HeistMotionPrediction MOTION_PREDICTION;
        private float[] _weights;
        private float[] _nextWeights;
        private Vector3 _direction;
        private float _started;
        public IReadOnlyList<Vector3> Points => MAP.Points;
        public IReadOnlyList<float> Weights => _weights;
        public HeistMotionPrediction MotionPrediction => MOTION_PREDICTION;

        public HeistSearch(HeistSearchMap map, bool useObservedMotion)
        {
            MAP = map;
            _weights = new float[map.Points.Count];
            _nextWeights = new float[map.Points.Count];
            RETRY_TIMES = new float[map.Points.Count];
            MOTION_PREDICTION = useObservedMotion ? new HeistMotionPrediction(map) : null;
        }

        public void Begin(Vector3 position, Vector3 direction, float? observedSpeed)
        {
            System.Array.Clear(_weights, 0, _weights.Length);
            System.Array.Clear(RETRY_TIMES, 0, RETRY_TIMES.Length);
            _direction = direction;
            _started = Time.time;
            if (MOTION_PREDICTION == null)
            {
                AddEvidence(position, 1f);
            }
            else
            {
                MOTION_PREDICTION.Begin(MAP.FindNearest(position), direction, observedSpeed, _weights);
            }
        }

        public void AddEvidence(Vector3 position, float strength)
        {
            int nearest = MAP.FindNearest(position);
            if (nearest >= 0)
            {
                if (MOTION_PREDICTION == null)
                {
                    _weights[nearest] += strength;
                }
                else
                {
                    MOTION_PREDICTION.AddEvidence(nearest, strength, _weights);
                }
                RETRY_TIMES[nearest] = 0f;
            }
        }

        public void UpdateWeights(Vector3 eye, Vector3 forward, ChaseAIConfig config, bool canClearVisiblePoints)
        {
            if (MOTION_PREDICTION != null)
            {
                MOTION_PREDICTION.Tick(eye, forward, config, canClearVisiblePoints, _weights);
                return;
            }
            float directionWeight = 3f * Mathf.Clamp01(1f - (Time.time - _started) / 3f);
            MAP.Spread(_weights, _nextWeights, _direction, directionWeight);
            (_weights, _nextWeights) = (_nextWeights, _weights);
            float cos = Mathf.Cos(config.HorizontalSightAngle * 0.5f * Mathf.Deg2Rad);
            float total = 0f;
            for (int i = 0; i < _weights.Length; i++)
            {
                if (_weights[i] < 0.0001f)
                {
                    _weights[i] = 0f;
                    continue;
                }
                Vector3 offset = new(MAP.Points[i].x - eye.x, 0f, MAP.Points[i].z - eye.z);
                float distance = offset.magnitude;
                if (canClearVisiblePoints && distance <= config.SightRange && (distance < 0.5f || Vector3.Dot(offset / distance, forward) >= cos) && !Physics.Raycast(eye, offset, distance, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore))
                {
                    _weights[i] *= 0.12f;
                }
                total += _weights[i];
            }

            if (total <= 0.0001f)
            {
                System.Array.Clear(_weights, 0, _weights.Length);
                return;
            }
            for (int i = 0; i < _weights.Length; i++)
            {
                _weights[i] /= total;
            }
        }

        public bool TryMove(ChaseAIMovement movement)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                int best = -1;
                float bestScore = 0.002f;
                for (int i = 0; i < _weights.Length; i++)
                {
                    if (MOTION_PREDICTION != null && MOTION_PREDICTION.IsCurrentlyVisible(i))
                    {
                        continue;
                    }
                    float distance = (MAP.Points[i] - movement.Position).magnitude;
                    float score = _weights[i] / (1f + distance * 0.25f);
                    if (distance > 0.65f && Time.time >= RETRY_TIMES[i] && score > bestScore)
                    {
                        best = i;
                        bestScore = score;
                    }
                }

                if (best < 0)
                {
                    return false;
                }
                if (movement.TrySetDestination(MAP.Points[best]) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED)
                {
                    RETRY_TIMES[best] = Time.time + 1f;
                    return true;
                }
                RETRY_TIMES[best] = Time.time + 2f;
            }
            return false;
        }
    }
}
