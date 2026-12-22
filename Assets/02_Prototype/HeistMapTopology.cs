using System;
using System.Collections.Generic;
using HideSeek.AI;
using UnityEngine;

namespace RunAway.Prototype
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

        public static HeistMapTopology CreateEightRoomPreview()
        {
            HeistSectionInfo[] sections = new HeistSectionInfo[12];
            for (int row = 0; row < 3; row++)
            {
                float zMin = row == 0 ? 0f : row == 1 ? 6f : 10f;
                float zMax = row == 0 ? 6f : row == 1 ? 10f : 16f;
                float zCenter = row == 0 ? 3f : row == 1 ? 8f : 13f;
                bool corridor = row == 1;
                for (int col = 0; col < 4; col++)
                {
                    int index = row * 4 + col;
                    float xMin = col * 6f;
                    string name = corridor ? $"HALL {col + 1}" : $"ROOM {(char)(row == 2 ? 'A' + col : 'E' + col)}";
                    sections[index] = new HeistSectionInfo(index, name, corridor, new Rect(xMin, zMin, 6f, zMax - zMin), new Vector3(xMin + 3f, 0f, zCenter));
                }
            }
            for (int col = 0; col < 4; col++)
            {
                int south = col;
                int hall = 4 + col;
                int north = 8 + col;
                Link(sections, south, hall);
                Link(sections, north, hall);
                if (col + 1 < 4)
                {
                    Link(sections, south, south + 1);
                    Link(sections, hall, hall + 1);
                    Link(sections, north, north + 1);
                }
            }
            return new HeistMapTopology(HeistMap.WIDTH, HeistMap.DEPTH, sections);
        }

        private static void Link(HeistSectionInfo[] sections, int a, int b)
        {
            sections[a].AddConnection(b);
            sections[b].AddConnection(a);
        }
    }
}
