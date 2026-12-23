using System;
using System.Collections.Generic;
using UnityEngine;

namespace RunAway.AI
{
    internal enum ROOM_CHECKPOINT_KIND
    {
        ENTRANCE,
        CORNER,
        BLIND_SPOT,
        HIDING_SPOT
    }

    internal readonly struct HeistRoomCheckPoint
    {
        public int Id { get; }
        public ROOM_CHECKPOINT_KIND Kind { get; }
        public Vector3 Position { get; }
        public AIHidingSpot HidingSpot { get; }
        public bool RequiresInteraction => HidingSpot != null;

        public HeistRoomCheckPoint(int id, ROOM_CHECKPOINT_KIND kind, Vector3 position, AIHidingSpot hidingSpot = null)
        {
            Id = id;
            Kind = kind;
            Position = position;
            HidingSpot = hidingSpot;
        }
    }

    internal sealed class HeistSectionInfo
    {
        private readonly List<int> CONNECTED_SECTIONS = new();
        private readonly List<Vector3> DOORWAY_ANCHORS = new();
        private readonly List<HeistRoomCheckPoint> MANDATORY_CHECK_POINTS = new();

        public int Id { get; }
        public string Name { get; }
        public string ThemeTag { get; }
        public bool IsCorridor { get; }
        public Rect Bounds { get; }
        public Vector3 Center { get; }
        public string DisplayLabel => string.IsNullOrEmpty(ThemeTag) ? Name : $"{Name} · {ThemeTag}";
        public IReadOnlyList<int> ConnectedSections => CONNECTED_SECTIONS;
        public IReadOnlyList<Vector3> DoorwayAnchors => DOORWAY_ANCHORS;
        public IReadOnlyList<HeistRoomCheckPoint> MandatoryCheckPoints => MANDATORY_CHECK_POINTS;

        public HeistSectionInfo(int id, string name, bool isCorridor, Rect bounds, Vector3 center, string themeTag = "")
        {
            Id = id;
            Name = name;
            IsCorridor = isCorridor;
            Bounds = bounds;
            Center = center;
            ThemeTag = themeTag ?? string.Empty;
        }

        public void AddConnection(int neighborSectionId)
        {
            if (neighborSectionId >= 0 && neighborSectionId != Id && !CONNECTED_SECTIONS.Contains(neighborSectionId))
            {
                CONNECTED_SECTIONS.Add(neighborSectionId);
            }
        }

        public void AddDoorwayAnchor(Vector3 position)
        {
            DOORWAY_ANCHORS.Add(position);
        }

        public void AddMandatoryCheckPoint(HeistRoomCheckPoint checkPoint)
        {
            MANDATORY_CHECK_POINTS.Add(checkPoint);
        }
    }

    internal sealed class HeistMapTopology
    {
        private readonly HeistSectionInfo[] SECTIONS;

        public int Width { get; }
        public int Depth { get; }
        public int SectionCount => SECTIONS.Length;
        public IReadOnlyList<HeistSectionInfo> Sections => SECTIONS;

        public HeistMapTopology(int width, int depth, HeistSectionInfo[] sections)
        {
            Width = width;
            Depth = depth;
            SECTIONS = sections ?? Array.Empty<HeistSectionInfo>();
        }

        public HeistSectionInfo GetSection(int sectionId)
        {
            return sectionId >= 0 && sectionId < SECTIONS.Length ? SECTIONS[sectionId] : null;
        }

        public bool IsCorridor(int sectionId)
        {
            return sectionId >= 0 && sectionId < SECTIONS.Length && SECTIONS[sectionId].IsCorridor;
        }

        public string GetSectionName(int sectionId)
        {
            return sectionId >= 0 && sectionId < SECTIONS.Length ? SECTIONS[sectionId].Name : "UNKNOWN";
        }

        public Vector3 GetSectionCenter(int sectionId)
        {
            return sectionId >= 0 && sectionId < SECTIONS.Length ? SECTIONS[sectionId].Center : Vector3.zero;
        }

        public bool AreAdjacent(int sectionA, int sectionB)
        {
            if (sectionA < 0 || sectionA >= SECTIONS.Length || sectionB < 0 || sectionB >= SECTIONS.Length)
            {
                return false;
            }
            if (sectionA == sectionB)
            {
                return true;
            }
            IReadOnlyList<int> neighbors = SECTIONS[sectionA].ConnectedSections;
            for (int i = 0; i < neighbors.Count; i++)
            {
                if (neighbors[i] == sectionB)
                {
                    return true;
                }
            }
            return false;
        }

        public bool AreRoomNeighborsViaCorridor(int roomA, int roomB)
        {
            if (AreAdjacent(roomA, roomB))
            {
                return true;
            }
            if (roomA < 0 || roomA >= SECTIONS.Length || roomB < 0 || roomB >= SECTIONS.Length)
            {
                return false;
            }
            IReadOnlyList<int> neighborsA = SECTIONS[roomA].ConnectedSections;
            for (int i = 0; i < neighborsA.Count; i++)
            {
                int mid = neighborsA[i];
                if (IsCorridor(mid) && AreAdjacent(mid, roomB))
                {
                    return true;
                }
            }
            return false;
        }

        public int SectionAt(Vector3 point)
        {
            Vector2 xz = new(point.x, point.z);
            for (int i = 0; i < SECTIONS.Length; i++)
            {
                Rect bounds = SECTIONS[i].Bounds;
                if (xz.x >= bounds.xMin && xz.x < bounds.xMax && xz.y >= bounds.yMin && xz.y < bounds.yMax)
                {
                    return i;
                }
            }

            int closest = 0;
            float bestSquared = float.PositiveInfinity;
            for (int i = 0; i < SECTIONS.Length; i++)
            {
                Rect bounds = SECTIONS[i].Bounds;
                float dx = xz.x - Mathf.Clamp(xz.x, bounds.xMin, bounds.xMax);
                float dz = xz.y - Mathf.Clamp(xz.y, bounds.yMin, bounds.yMax);
                float distSquared = dx * dx + dz * dz;
                if (distSquared < bestSquared)
                {
                    bestSquared = distSquared;
                    closest = i;
                }
            }
            return closest;
        }
    }
}
