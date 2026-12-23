using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.AI
{
    internal sealed class HeistSearchMap
    {
        private static readonly Vector2Int[] NEIGHBORS = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
        private readonly List<Vector3> POINTS = new();
        private readonly int[] POINT_SECTIONS;
        private readonly int[,] LINKS;

        public HeistMapTopology Topology { get; }
        public LayerMask ObstacleMask { get; }
        public IReadOnlyList<Vector3> Points => POINTS;
        public int GetNeighbor(int point, int heading) => LINKS[point, heading];
        public int GetPointSection(int point) => POINT_SECTIONS[point];

        public HeistSearchMap(HeistMapTopology topology, LayerMask obstacleMask)
        {
            Topology = topology;
            ObstacleMask = obstacleMask;
            int width = Topology.Width;
            int depth = Topology.Depth;
            int[,] cells = new int[width, depth];
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < depth; z++)
                {
                    cells[x, z] = -1;
                    if (NavMesh.SamplePosition(new Vector3(x + 0.5f, 0f, z + 0.5f), out NavMeshHit hit, 0.36f, NavMesh.AllAreas))
                    {
                        cells[x, z] = POINTS.Count;
                        POINTS.Add(hit.position);
                    }
                }
            }

            POINT_SECTIONS = new int[POINTS.Count];
            for (int i = 0; i < POINTS.Count; i++)
            {
                POINT_SECTIONS[i] = Topology.SectionAt(POINTS[i]);
            }

            LINKS = new int[POINTS.Count, NEIGHBORS.Length];
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < depth; z++)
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
                        int next = nextX >= 0 && nextX < width && nextZ >= 0 && nextZ < depth ? cells[nextX, nextZ] : -1;
                        bool connected = false;
                        if (next >= 0 && !NavMesh.Raycast(POINTS[index], POINTS[next], out _, NavMesh.AllAreas))
                        {
                            Vector3 rayStart = POINTS[index] + Vector3.up * 0.6f;
                            Vector3 rayEnd = POINTS[next] + Vector3.up * 0.6f;
                            Vector3 delta = rayEnd - rayStart;
                            float dist = delta.magnitude;
                            connected = dist <= 0.001f || !Physics.Raycast(rayStart, delta / dist, dist, ObstacleMask, QueryTriggerInteraction.Ignore);
                        }
                        LINKS[index, i] = connected ? next : -1;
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
                if (squaredDistance < distance && (squaredDistance <= 0.01f || !Physics.Raycast(origin, offset, Mathf.Sqrt(squaredDistance), ObstacleMask, QueryTriggerInteraction.Ignore)))
                {
                    nearest = i;
                    distance = squaredDistance;
                }
            }
            if (nearest >= 0)
            {
                return nearest;
            }
            // Fallback without line-of-sight wall check when the query position sits tightly next to furniture.
            for (int i = 0; i < POINTS.Count; i++)
            {
                Vector3 offset = new(POINTS[i].x - position.x, 0f, POINTS[i].z - position.z);
                float squaredDistance = offset.sqrMagnitude;
                if (squaredDistance < distance)
                {
                    nearest = i;
                    distance = squaredDistance;
                }
            }
            return nearest;
        }
    }

    internal sealed class HeistSearch
    {
        private readonly float[] WEIGHTS;

        public HeistSearchMap Map { get; }
        public IReadOnlyList<Vector3> Points => Map.Points;
        public IReadOnlyList<float> Weights => WEIGHTS;
        public HeistMotionPrediction MotionPrediction { get; }

        public HeistSearch(HeistSearchMap map)
        {
            Map = map;
            WEIGHTS = new float[map.Points.Count];
            MotionPrediction = new HeistMotionPrediction(map);
        }

        public void Begin(Vector3 position, Vector3 direction, float? observedSpeed)
        {
            System.Array.Clear(WEIGHTS, 0, WEIGHTS.Length);
            MotionPrediction.Begin(Map.FindNearest(position), direction, observedSpeed, WEIGHTS);
        }

        public void AddEvidence(Vector3 position, float strength)
        {
            int nearest = Map.FindNearest(position);
            if (nearest >= 0)
            {
                MotionPrediction.AddEvidence(nearest, strength, WEIGHTS);
            }
        }

        public void UpdateWeights(Vector3 eye, Vector3 forward, ChaseAIConfig config, bool canClearVisiblePoints)
        {
            MotionPrediction.Tick(eye, forward, config, canClearVisiblePoints, WEIGHTS);
        }
    }
}
