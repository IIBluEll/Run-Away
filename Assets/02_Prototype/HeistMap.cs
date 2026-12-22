using System;
using System.Collections.Generic;
using HideSeek.AI;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.Prototype
{
    internal enum FACILITY_ACTIVITY_KIND
    {
        WATCH_TV,
        SLEEP,
        DRINK_WATER,
        MEAL_OR_TIDY
    }

    internal enum ROOM_THEME
    {
        LIVING,
        BEDROOM,
        KITCHEN,
        STUDY,
        VAULT,
        WARDROBE,
        DINING,
        LOUNGE
    }

    internal sealed class CivilianFacilitySpot
    {
        public int FacilityId { get; }
        public int SectionId { get; }
        public string Label { get; }
        public FACILITY_ACTIVITY_KIND ActivityKind { get; }
        public Vector3 StandPosition { get; }
        public Vector3 LookDirection { get; }
        public float BasePreference { get; }

        public CivilianFacilitySpot(int facilityId, int sectionId, string label, FACILITY_ACTIVITY_KIND activityKind, Vector3 standPosition, Vector3 lookDirection, float basePreference)
        {
            FacilityId = facilityId;
            SectionId = sectionId;
            Label = label;
            ActivityKind = activityKind;
            StandPosition = standPosition;
            LookDirection = lookDirection.sqrMagnitude > 0.001f ? lookDirection.normalized : Vector3.forward;
            BasePreference = Mathf.Clamp01(basePreference);
        }
    }

    internal sealed class HeistMap
    {
        public const int WIDTH = 24;
        public const int DEPTH = 16;
        public const int OBSTACLES = 1;

        private const float WALL_THICKNESS = 0.24f;
        private const float CORRIDOR_DOOR_WIDTH = 2.30f;
        private const float SIDE_DOOR_WIDTH = 2.10f;
        private const float DOOR_CLEARANCE_RADIUS = 1.55f;

        private static readonly Color FLOOR = new(0.11f, 0.15f, 0.20f);
        private static readonly Color WALL = new(0.34f, 0.43f, 0.50f);
        private static readonly Color FURNITURE = new(0.25f, 0.33f, 0.39f);
        private static readonly Color DRAWER_WOOD = new(0.46f, 0.34f, 0.24f);
        private static readonly Color DRAWER_LEAF = new(0.62f, 0.46f, 0.31f);
        private static readonly Color CLOSET_COLOR = new(0.21f, 0.39f, 0.43f);
        private static readonly Color BED_COLOR = new(0.29f, 0.34f, 0.52f);
        private static readonly Color TV_SCREEN = new(0.26f, 0.72f, 0.88f);
        private static readonly Color WATER_TRIM = new(0.46f, 0.79f, 0.92f);
        private static readonly Color GOLD = new(1f, 0.77f, 0.32f);

        private static readonly int[][] HORIZONTAL_SPLITS =
        {
            new[] { 12, 12 },
            new[] { 8, 8, 8 },
            new[] { 7, 9, 8 },
            new[] { 9, 7, 8 },
            new[] { 6, 10, 8 },
            new[] { 8, 10, 6 },
            new[] { 6, 6, 6, 6 },
            new[] { 5, 7, 6, 6 },
            new[] { 6, 5, 7, 6 },
            new[] { 6, 6, 5, 7 }
        };

        private static readonly int[][] VERTICAL_SPLITS =
        {
            new[] { 8, 8 },
            new[] { 7, 9 },
            new[] { 9, 7 },
            new[] { 6, 10 },
            new[] { 10, 6 },
            new[] { 5, 6, 5 },
            new[] { 6, 5, 5 },
            new[] { 5, 5, 6 }
        };

        private sealed class RoomBlueprint
        {
            public readonly List<Vector3> DOOR_OPENINGS = new();
            public readonly List<Rect> OCCUPIED_RECTS = new();
            public readonly List<AIHidingSpot> ROOM_HIDING_SPOTS = new();

            public int SectionId;
            public string Name;
            public Rect Bounds;
            public ROOM_THEME Theme;
            public bool IsWingA;
            public int WingIndex;
            public bool HasCorridorDoor = true;
            public Vector3 CorridorDoorCenter;
            public int CorridorSectionId = -1;
            public bool HasNextSideDoor;
            public Vector3 NextSideDoorCenter;
            public int NextRoomSectionId = -1;

            public Vector3 Center => new(Bounds.center.x, 0f, Bounds.center.y);
        }

        private readonly Dictionary<Color, Material> MATERIALS;
        private readonly NavMeshSurface SURFACE;
        private readonly List<EvidenceObject> EVIDENCE_OBJECTS = new();
        private readonly List<CivilianFacilitySpot> FACILITIES = new();
        private readonly List<AIHidingSpot> HIDING_SPOTS = new();
        private readonly List<Vector3> SAFE_RETREAT_ANCHORS = new();

        public Transform Root { get; }
        public HeistMapTopology Topology { get; }
        public string LayoutSummary { get; private set; }
        public Vector3 EntryPosition { get; private set; }
        public Vector3 PoliceEntryPosition { get; private set; }
        public float PoliceEntryYaw { get; private set; }
        public Vector3 CorridorHubPosition { get; private set; }
        public IReadOnlyList<EvidenceObject> EvidenceObjects => EVIDENCE_OBJECTS;
        public IReadOnlyList<CivilianFacilitySpot> Facilities => FACILITIES;
        public IReadOnlyList<AIHidingSpot> HidingSpots => HIDING_SPOTS;
        public IReadOnlyList<Vector3> SafeRetreatAnchors => SAFE_RETREAT_ANCHORS;
        public Vector3[] PatrolPoints { get; private set; }
        public Vector3 GuardStart => PatrolPoints[0];
        public Vector3 CivilianStart { get; private set; }
        public int InitialCivilianFacilityIndex { get; private set; }
        public CIVILIAN_PERSONALITY SeededCivilianPersonality { get; }
        public float SeededInitialRoutineHoldSeconds { get; }
        public Vector3 CameraPosition { get; private set; }
        public float CameraYaw { get; private set; }
        public Vector3 DemoPlayerStart { get; private set; }
        public Vector3 DemoGuardStart { get; private set; }
        public float DemoGuardYaw { get; private set; }
        public Vector3[] DemoRoute { get; private set; }
        public int UnreachableRoomCount { get; private set; }

        public HeistMap(Transform parentTrans, int seed, Dictionary<Color, Material> materials)
        {
            MATERIALS = materials;
            Root = new GameObject("House").transform;
            Root.SetParent(parentTrans, false);
            Transform geometryTrans = new GameObject("Floor plan").transform;
            geometryTrans.SetParent(Root, false);

            System.Random random = new(seed);
            Cube("Ground", new Vector3(WIDTH * 0.5f, -0.2f, DEPTH * 0.5f), new Vector3(WIDTH, 0.4f, DEPTH), FLOOR, geometryTrans, true);
            Wall(0f, DEPTH, 0f, false, geometryTrans);
            Wall(0f, DEPTH, WIDTH, false, geometryTrans);
            Wall(0f, WIDTH, 0f, true, geometryTrans);
            Wall(0f, WIDTH, DEPTH, true, geometryTrans);

            bool verticalCorridor = random.Next(100) < 35;
            List<RoomBlueprint> rooms = new();
            List<HeistSectionInfo> sections = new();
            List<Vector3> corridorWaypoints = new();

            if (verticalCorridor)
            {
                BuildVerticalHouseStructure(geometryTrans, random, rooms, sections, corridorWaypoints);
            }
            else
            {
                BuildHorizontalHouseStructure(geometryTrans, random, rooms, sections, corridorWaypoints);
            }

            AssignRoomThemesAndPlaceProps(geometryTrans, random, rooms, sections);

            Cube("Extraction", EntryPosition + Vector3.up * 0.024f, new Vector3(1.9f, 0.028f, 2.1f), new Color(0.16f, 0.52f, 0.43f), Root);
            Cube("Police entry", PoliceEntryPosition + Vector3.up * 0.024f, new Vector3(1.8f, 0.028f, 2.0f), new Color(0.22f, 0.33f, 0.53f), Root);

            SURFACE = geometryTrans.gameObject.AddComponent<NavMeshSurface>();
            SURFACE.collectObjects = CollectObjects.Children;
            SURFACE.layerMask = OBSTACLES;
            SURFACE.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            Physics.SyncTransforms();
            SURFACE.BuildNavMesh();

            EntryPosition = SampleWalkable(EntryPosition);
            PoliceEntryPosition = SampleWalkable(PoliceEntryPosition);
            CorridorHubPosition = SampleWalkable(CorridorHubPosition);

            BuildConnectionsAndRoomCheckPoints(rooms, sections, verticalCorridor);
            Topology = new HeistMapTopology(WIDTH, DEPTH, sections.ToArray());
            ValidateNavMeshReachability(rooms);

            BuildDynamicGuardPatrol(random, rooms, corridorWaypoints);
            BuildDynamicDemoRoute(rooms, corridorWaypoints, verticalCorridor);

            int roll = random.Next(100);
            SeededCivilianPersonality = roll < 65 ? CIVILIAN_PERSONALITY.TIMID : roll < 85 ? CIVILIAN_PERSONALITY.REPORTER : CIVILIAN_PERSONALITY.FEARFUL;
            InitialCivilianFacilityIndex = FACILITIES.Count > 0 ? random.Next(FACILITIES.Count) : 0;
            CivilianStart = FACILITIES.Count > 0 ? SampleWalkable(FACILITIES[InitialCivilianFacilityIndex].StandPosition) : CorridorHubPosition;
            SeededInitialRoutineHoldSeconds = 20f + (float)random.NextDouble() * 22f;
            LayoutSummary = $"{(verticalCorridor ? "V-HALL" : "H-HALL")} · {rooms.Count} ROOMS";
        }

        private void BuildHorizontalHouseStructure(Transform geometryTrans, System.Random random, List<RoomBlueprint> rooms, List<HeistSectionInfo> sections, List<Vector3> corridorWaypoints)
        {
            float[] zChoices = { 5f, 6f, 7f };
            float corridorZ0 = zChoices[random.Next(zChoices.Length)];
            float corridorZ1 = corridorZ0 + 4f;
            float hallMidZ = (corridorZ0 + corridorZ1) * 0.5f;

            int[] southSplits = HORIZONTAL_SPLITS[random.Next(HORIZONTAL_SPLITS.Length)];
            int[] northSplits = HORIZONTAL_SPLITS[random.Next(HORIZONTAL_SPLITS.Length)];
            // Avoid generating 4 total rooms when both wings pick 12/12 too often; ensure varied room count 5..8.
            if (southSplits.Length == 2 && northSplits.Length == 2 && random.Next(100) < 65)
            {
                northSplits = HORIZONTAL_SPLITS[1 + random.Next(HORIZONTAL_SPLITS.Length - 1)];
            }

            List<RoomBlueprint> southRooms = CreateHorizontalWingBlueprints(southSplits, 0f, corridorZ0, isNorth: false, startIndex: 0, rooms);
            List<RoomBlueprint> northRooms = CreateHorizontalWingBlueprints(northSplits, corridorZ1, DEPTH, isNorth: true, startIndex: rooms.Count, rooms);

            int hallCount = 4;
            int hallBaseId = rooms.Count;
            float hallStep = WIDTH / (float)hallCount;
            for (int h = 0; h < hallCount; h++)
            {
                Rect hallRect = new(h * hallStep, corridorZ0, hallStep, 4f);
                Vector3 hallCenter = new(hallRect.center.x, 0f, hallMidZ);
                sections.Add(new HeistSectionInfo(hallBaseId + h, $"HALL {h + 1}", true, hallRect, hallCenter));
                corridorWaypoints.Add(hallCenter);
            }

            // Build side doors & optional backroom closure per wing before emitting walls.
            ConfigureWingDoorsHorizontal(southRooms, corridorZ0, isNorth: false, hallBaseId, hallStep, hallCount, random);
            ConfigureWingDoorsHorizontal(northRooms, corridorZ1, isNorth: true, hallBaseId, hallStep, hallCount, random);
            TryMakeOneInnerBackroom(southRooms, northRooms, random);

            EmitHorizontalWingWalls(geometryTrans, southRooms, corridorZ0, isNorth: false);
            EmitHorizontalWingWalls(geometryTrans, northRooms, corridorZ1, isNorth: true);

            bool exitOnWest = random.Next(2) == 0;
            EntryPosition = new Vector3(exitOnWest ? 1.6f : WIDTH - 1.6f, 0f, hallMidZ);
            PoliceEntryPosition = new Vector3(exitOnWest ? WIDTH - 1.6f : 1.6f, 0f, hallMidZ);
            PoliceEntryYaw = exitOnWest ? 270f : 90f;
            CorridorHubPosition = new Vector3(WIDTH * 0.5f, 0f, hallMidZ);

            PlaceHorizontalCorridorCamera(random, southRooms, northRooms, corridorZ0, corridorZ1);

            // Re-index sections so room sections occupy 0..rooms.Count-1 and corridor sections occupy rooms.Count..
            List<HeistSectionInfo> ordered = new(rooms.Count + hallCount);
            for (int i = 0; i < rooms.Count; i++)
            {
                ordered.Add(null);
            }
            for (int h = 0; h < hallCount; h++)
            {
                ordered.Add(sections[h]);
            }
            sections.Clear();
            sections.AddRange(ordered);
        }

        private List<RoomBlueprint> CreateHorizontalWingBlueprints(int[] splits, float zMin, float zMax, bool isNorth, int startIndex, List<RoomBlueprint> allRooms)
        {
            List<RoomBlueprint> wing = new(splits.Length);
            float x = 0f;
            for (int i = 0; i < splits.Length; i++)
            {
                float w = splits[i];
                RoomBlueprint bp = new()
                {
                    SectionId = startIndex + i,
                    Name = $"ROOM {(char)('A' + startIndex + i)}",
                    Bounds = new Rect(x, zMin, w, zMax - zMin),
                    IsWingA = isNorth,
                    WingIndex = i
                };
                wing.Add(bp);
                allRooms.Add(bp);
                x += w;
            }
            return wing;
        }

        private void ConfigureWingDoorsHorizontal(List<RoomBlueprint> wing, float corridorWallZ, bool isNorth, int hallBaseId, float hallStep, int hallCount, System.Random random)
        {
            for (int i = 0; i < wing.Count; i++)
            {
                RoomBlueprint r = wing[i];
                float minDoorX = r.Bounds.xMin + 1.55f;
                float maxDoorX = r.Bounds.xMax - 1.55f;
                float doorX = minDoorX < maxDoorX ? Mathf.Lerp(minDoorX, maxDoorX, (float)random.NextDouble()) : r.Bounds.center.x;
                r.CorridorDoorCenter = new Vector3(doorX, 0f, corridorWallZ);
                r.CorridorSectionId = hallBaseId + Mathf.Clamp((int)(doorX / hallStep), 0, hallCount - 1);

                if (i + 1 < wing.Count && random.Next(100) < 62)
                {
                    RoomBlueprint next = wing[i + 1];
                    float minZ = r.Bounds.yMin + 1.45f;
                    float maxZ = r.Bounds.yMax - 1.45f;
                    float doorZ = minZ < maxZ ? Mathf.Lerp(minZ, maxZ, (float)random.NextDouble()) : r.Bounds.center.y;
                    r.HasNextSideDoor = true;
                    r.NextSideDoorCenter = new Vector3(r.Bounds.xMax, 0f, doorZ);
                    r.NextRoomSectionId = next.SectionId;
                }
            }
        }

        private void EmitHorizontalWingWalls(Transform geometryTrans, List<RoomBlueprint> wing, float corridorWallZ, bool isNorth)
        {
            for (int i = 0; i < wing.Count; i++)
            {
                RoomBlueprint r = wing[i];
                if (r.HasCorridorDoor)
                {
                    float doorX = r.CorridorDoorCenter.x;
                    float leftEnd = doorX - CORRIDOR_DOOR_WIDTH * 0.5f;
                    float rightStart = doorX + CORRIDOR_DOOR_WIDTH * 0.5f;
                    if (leftEnd - r.Bounds.xMin > 0.20f)
                    {
                        Wall(r.Bounds.xMin, leftEnd, corridorWallZ, true, geometryTrans);
                    }
                    if (r.Bounds.xMax - rightStart > 0.20f)
                    {
                        Wall(rightStart, r.Bounds.xMax, corridorWallZ, true, geometryTrans);
                    }
                    r.DOOR_OPENINGS.Add(r.CorridorDoorCenter);
                }
                else
                {
                    Wall(r.Bounds.xMin, r.Bounds.xMax, corridorWallZ, true, geometryTrans);
                }

                if (i + 1 < wing.Count)
                {
                    RoomBlueprint next = wing[i + 1];
                    float splitX = r.Bounds.xMax;
                    if (r.HasNextSideDoor)
                    {
                        float doorZ = r.NextSideDoorCenter.z;
                        float botEnd = doorZ - SIDE_DOOR_WIDTH * 0.5f;
                        float topStart = doorZ + SIDE_DOOR_WIDTH * 0.5f;
                        if (botEnd - r.Bounds.yMin > 0.20f)
                        {
                            Wall(r.Bounds.yMin, botEnd, splitX, false, geometryTrans);
                        }
                        if (r.Bounds.yMax - topStart > 0.20f)
                        {
                            Wall(topStart, r.Bounds.yMax, splitX, false, geometryTrans);
                        }
                        r.DOOR_OPENINGS.Add(r.NextSideDoorCenter);
                        next.DOOR_OPENINGS.Add(r.NextSideDoorCenter);
                    }
                    else
                    {
                        Wall(r.Bounds.yMin, r.Bounds.yMax, splitX, false, geometryTrans);
                    }
                }
            }
        }

        private void PlaceHorizontalCorridorCamera(System.Random random, List<RoomBlueprint> southRooms, List<RoomBlueprint> northRooms, float corridorZ0, float corridorZ1)
        {
            bool mountOnSouthWall = random.Next(2) == 0;
            List<RoomBlueprint> wallRooms = mountOnSouthWall ? southRooms : northRooms;
            float wallZ = mountOnSouthWall ? corridorZ0 : corridorZ1;
            CameraYaw = mountOnSouthWall ? 0f : 180f;

            // Find a wall stub near the middle third of the corridor that is clear of doorways.
            List<float> candidates = new();
            for (int i = 0; i < wallRooms.Count; i++)
            {
                RoomBlueprint r = wallRooms[i];
                if (!r.HasCorridorDoor)
                {
                    candidates.Add(r.Bounds.center.x);
                }
                else
                {
                    float leftMid = (r.Bounds.xMin + (r.CorridorDoorCenter.x - CORRIDOR_DOOR_WIDTH * 0.5f)) * 0.5f;
                    float rightMid = (r.Bounds.xMax + (r.CorridorDoorCenter.x + CORRIDOR_DOOR_WIDTH * 0.5f)) * 0.5f;
                    if (r.CorridorDoorCenter.x - CORRIDOR_DOOR_WIDTH * 0.5f - r.Bounds.xMin >= 1.1f && leftMid > 4.5f && leftMid < WIDTH - 4.5f)
                    {
                        candidates.Add(leftMid);
                    }
                    if (r.Bounds.xMax - (r.CorridorDoorCenter.x + CORRIDOR_DOOR_WIDTH * 0.5f) >= 1.1f && rightMid > 4.5f && rightMid < WIDTH - 4.5f)
                    {
                        candidates.Add(rightMid);
                    }
                }
            }
            float camX = candidates.Count > 0 ? candidates[random.Next(candidates.Count)] : WIDTH * 0.5f;
            CameraPosition = new Vector3(camX, 0f, wallZ + (mountOnSouthWall ? 0.45f : -0.45f));
        }

        private void BuildVerticalHouseStructure(Transform geometryTrans, System.Random random, List<RoomBlueprint> rooms, List<HeistSectionInfo> sections, List<Vector3> corridorWaypoints)
        {
            float[] xChoices = { 9f, 10f, 11f };
            float corridorX0 = xChoices[random.Next(xChoices.Length)];
            float corridorX1 = corridorX0 + 4f;
            float hallMidX = (corridorX0 + corridorX1) * 0.5f;

            int[] westSplits = VERTICAL_SPLITS[random.Next(VERTICAL_SPLITS.Length)];
            int[] eastSplits = VERTICAL_SPLITS[random.Next(VERTICAL_SPLITS.Length)];

            List<RoomBlueprint> westRooms = CreateVerticalWingBlueprints(westSplits, 0f, corridorX0, isEast: false, startIndex: 0, rooms);
            List<RoomBlueprint> eastRooms = CreateVerticalWingBlueprints(eastSplits, corridorX1, WIDTH, isEast: true, startIndex: rooms.Count, rooms);

            int hallCount = 3;
            int hallBaseId = rooms.Count;
            float hallStep = DEPTH / (float)hallCount;
            for (int h = 0; h < hallCount; h++)
            {
                Rect hallRect = new(corridorX0, h * hallStep, 4f, hallStep);
                Vector3 hallCenter = new(hallMidX, 0f, hallRect.center.y);
                sections.Add(new HeistSectionInfo(hallBaseId + h, $"HALL {h + 1}", true, hallRect, hallCenter));
                corridorWaypoints.Add(hallCenter);
            }

            ConfigureWingDoorsVertical(westRooms, corridorX0, hallBaseId, hallStep, hallCount, random);
            ConfigureWingDoorsVertical(eastRooms, corridorX1, hallBaseId, hallStep, hallCount, random);
            TryMakeOneInnerBackroom(westRooms, eastRooms, random);

            EmitVerticalWingWalls(geometryTrans, westRooms, corridorX0);
            EmitVerticalWingWalls(geometryTrans, eastRooms, corridorX1);

            bool exitOnSouth = random.Next(2) == 0;
            EntryPosition = new Vector3(hallMidX, 0f, exitOnSouth ? 1.5f : DEPTH - 1.5f);
            PoliceEntryPosition = new Vector3(hallMidX, 0f, exitOnSouth ? DEPTH - 1.5f : 1.5f);
            PoliceEntryYaw = exitOnSouth ? 180f : 0f;
            CorridorHubPosition = new Vector3(hallMidX, 0f, DEPTH * 0.5f);

            PlaceVerticalCorridorCamera(random, westRooms, eastRooms, corridorX0, corridorX1);

            List<HeistSectionInfo> ordered = new(rooms.Count + hallCount);
            for (int i = 0; i < rooms.Count; i++)
            {
                ordered.Add(null);
            }
            for (int h = 0; h < hallCount; h++)
            {
                ordered.Add(sections[h]);
            }
            sections.Clear();
            sections.AddRange(ordered);
        }

        private List<RoomBlueprint> CreateVerticalWingBlueprints(int[] splits, float xMin, float xMax, bool isEast, int startIndex, List<RoomBlueprint> allRooms)
        {
            List<RoomBlueprint> wing = new(splits.Length);
            float z = 0f;
            for (int i = 0; i < splits.Length; i++)
            {
                float d = splits[i];
                RoomBlueprint bp = new()
                {
                    SectionId = startIndex + i,
                    Name = $"ROOM {(char)('A' + startIndex + i)}",
                    Bounds = new Rect(xMin, z, xMax - xMin, d),
                    IsWingA = isEast,
                    WingIndex = i
                };
                wing.Add(bp);
                allRooms.Add(bp);
                z += d;
            }
            return wing;
        }

        private void ConfigureWingDoorsVertical(List<RoomBlueprint> wing, float corridorWallX, int hallBaseId, float hallStep, int hallCount, System.Random random)
        {
            for (int i = 0; i < wing.Count; i++)
            {
                RoomBlueprint r = wing[i];
                float minDoorZ = r.Bounds.yMin + 1.55f;
                float maxDoorZ = r.Bounds.yMax - 1.55f;
                float doorZ = minDoorZ < maxDoorZ ? Mathf.Lerp(minDoorZ, maxDoorZ, (float)random.NextDouble()) : r.Bounds.center.y;
                r.CorridorDoorCenter = new Vector3(corridorWallX, 0f, doorZ);
                r.CorridorSectionId = hallBaseId + Mathf.Clamp((int)(doorZ / hallStep), 0, hallCount - 1);

                if (i + 1 < wing.Count && random.Next(100) < 62)
                {
                    RoomBlueprint next = wing[i + 1];
                    float minX = r.Bounds.xMin + 1.55f;
                    float maxX = r.Bounds.xMax - 1.55f;
                    float doorX = minX < maxX ? Mathf.Lerp(minX, maxX, (float)random.NextDouble()) : r.Bounds.center.x;
                    r.HasNextSideDoor = true;
                    r.NextSideDoorCenter = new Vector3(doorX, 0f, r.Bounds.yMax);
                    r.NextRoomSectionId = next.SectionId;
                }
            }
        }

        private void EmitVerticalWingWalls(Transform geometryTrans, List<RoomBlueprint> wing, float corridorWallX)
        {
            for (int i = 0; i < wing.Count; i++)
            {
                RoomBlueprint r = wing[i];
                if (r.HasCorridorDoor)
                {
                    float doorZ = r.CorridorDoorCenter.z;
                    float botEnd = doorZ - CORRIDOR_DOOR_WIDTH * 0.5f;
                    float topStart = doorZ + CORRIDOR_DOOR_WIDTH * 0.5f;
                    if (botEnd - r.Bounds.yMin > 0.20f)
                    {
                        Wall(r.Bounds.yMin, botEnd, corridorWallX, false, geometryTrans);
                    }
                    if (r.Bounds.yMax - topStart > 0.20f)
                    {
                        Wall(topStart, r.Bounds.yMax, corridorWallX, false, geometryTrans);
                    }
                    r.DOOR_OPENINGS.Add(r.CorridorDoorCenter);
                }
                else
                {
                    Wall(r.Bounds.yMin, r.Bounds.yMax, corridorWallX, false, geometryTrans);
                }

                if (i + 1 < wing.Count)
                {
                    RoomBlueprint next = wing[i + 1];
                    float splitZ = r.Bounds.yMax;
                    if (r.HasNextSideDoor)
                    {
                        float doorX = r.NextSideDoorCenter.x;
                        float leftEnd = doorX - SIDE_DOOR_WIDTH * 0.5f;
                        float rightStart = doorX + SIDE_DOOR_WIDTH * 0.5f;
                        if (leftEnd - r.Bounds.xMin > 0.20f)
                        {
                            Wall(r.Bounds.xMin, leftEnd, splitZ, true, geometryTrans);
                        }
                        if (r.Bounds.xMax - rightStart > 0.20f)
                        {
                            Wall(rightStart, r.Bounds.xMax, splitZ, true, geometryTrans);
                        }
                        r.DOOR_OPENINGS.Add(r.NextSideDoorCenter);
                        next.DOOR_OPENINGS.Add(r.NextSideDoorCenter);
                    }
                    else
                    {
                        Wall(r.Bounds.xMin, r.Bounds.xMax, splitZ, true, geometryTrans);
                    }
                }
            }
        }

        private void PlaceVerticalCorridorCamera(System.Random random, List<RoomBlueprint> westRooms, List<RoomBlueprint> eastRooms, float corridorX0, float corridorX1)
        {
            bool mountOnWestWall = random.Next(2) == 0;
            List<RoomBlueprint> wallRooms = mountOnWestWall ? westRooms : eastRooms;
            float wallX = mountOnWestWall ? corridorX0 : corridorX1;
            CameraYaw = mountOnWestWall ? 90f : 270f;

            List<float> candidates = new();
            for (int i = 0; i < wallRooms.Count; i++)
            {
                RoomBlueprint r = wallRooms[i];
                if (!r.HasCorridorDoor)
                {
                    candidates.Add(r.Bounds.center.y);
                }
                else
                {
                    float botMid = (r.Bounds.yMin + (r.CorridorDoorCenter.z - CORRIDOR_DOOR_WIDTH * 0.5f)) * 0.5f;
                    float topMid = (r.Bounds.yMax + (r.CorridorDoorCenter.z + CORRIDOR_DOOR_WIDTH * 0.5f)) * 0.5f;
                    if (r.CorridorDoorCenter.z - CORRIDOR_DOOR_WIDTH * 0.5f - r.Bounds.yMin >= 1.1f && botMid > 3.5f && botMid < DEPTH - 3.5f)
                    {
                        candidates.Add(botMid);
                    }
                    if (r.Bounds.yMax - (r.CorridorDoorCenter.z + CORRIDOR_DOOR_WIDTH * 0.5f) >= 1.1f && topMid > 3.5f && topMid < DEPTH - 3.5f)
                    {
                        candidates.Add(topMid);
                    }
                }
            }
            float camZ = candidates.Count > 0 ? candidates[random.Next(candidates.Count)] : DEPTH * 0.5f;
            CameraPosition = new Vector3(wallX + (mountOnWestWall ? 0.45f : -0.45f), 0f, camZ);
        }

        private static void TryMakeOneInnerBackroom(List<RoomBlueprint> wingA, List<RoomBlueprint> wingB, System.Random random)
        {
            if (random.Next(100) >= 32)
            {
                return;
            }
            List<RoomBlueprint> candidates = new();
            CollectBackroomCandidates(wingA, candidates);
            CollectBackroomCandidates(wingB, candidates);
            if (candidates.Count > 0)
            {
                candidates[random.Next(candidates.Count)].HasCorridorDoor = false;
            }
        }

        private static void CollectBackroomCandidates(List<RoomBlueprint> wing, List<RoomBlueprint> candidates)
        {
            for (int i = 0; i < wing.Count; i++)
            {
                bool linkedPrev = i > 0 && wing[i - 1].HasNextSideDoor;
                bool linkedNext = wing[i].HasNextSideDoor;
                if (linkedPrev || linkedNext)
                {
                    candidates.Add(wing[i]);
                }
            }
        }

        private void AssignRoomThemesAndPlaceProps(Transform geometryTrans, System.Random random, List<RoomBlueprint> rooms, List<HeistSectionInfo> sections)
        {
            List<ROOM_THEME> themePool = new() { ROOM_THEME.LIVING, ROOM_THEME.BEDROOM, ROOM_THEME.KITCHEN, ROOM_THEME.STUDY };
            List<ROOM_THEME> extraThemes = new() { ROOM_THEME.VAULT, ROOM_THEME.WARDROBE, ROOM_THEME.DINING, ROOM_THEME.LOUNGE };
            Shuffle(extraThemes, random);
            for (int i = 0; themePool.Count < rooms.Count && i < extraThemes.Count; i++)
            {
                themePool.Add(extraThemes[i]);
            }
            Shuffle(themePool, random);

            Color[] carpetPalette = { new(0.15f, 0.21f, 0.28f), new(0.18f, 0.23f, 0.27f), new(0.17f, 0.20f, 0.29f), new(0.20f, 0.23f, 0.26f) };
            for (int i = 0; i < rooms.Count; i++)
            {
                RoomBlueprint room = rooms[i];
                room.Theme = themePool[i % themePool.Count];
                string tag = GetThemeTag(room.Theme);
                sections[room.SectionId] = new HeistSectionInfo(room.SectionId, room.Name, false, room.Bounds, room.Center, tag);

                Cube($"{room.Name} floor", room.Center + Vector3.up * 0.008f, new Vector3(room.Bounds.width - 0.34f, 0.015f, room.Bounds.height - 0.34f), carpetPalette[i % carpetPalette.Length], geometryTrans);
                PopulateRoomByTheme(geometryTrans, random, room);
            }

            // Guarantee at least 2 hiding closets and 4 valuables even on smaller 4-room layouts.
            List<RoomBlueprint> shuffledRooms = new(rooms);
            Shuffle(shuffledRooms, random);
            for (int i = 0; i < shuffledRooms.Count && HIDING_SPOTS.Count < 2; i++)
            {
                if (shuffledRooms[i].ROOM_HIDING_SPOTS.Count == 0)
                {
                    TryPlaceCloset(geometryTrans, shuffledRooms[i], $"{shuffledRooms[i].Name} Closet", random);
                }
            }
            int lootCount = CountValuables();
            for (int i = 0; i < shuffledRooms.Count && lootCount < 4; i++)
            {
                if (TryPlaceDisplayValuable(geometryTrans, shuffledRooms[i], $"{shuffledRooms[i].Name} Relic", 150 + 40 * random.Next(4), random))
                {
                    lootCount++;
                }
            }
            for (int i = 0; i < rooms.Count; i++)
            {
                AddRoomSafeAnchors(rooms[i]);
            }
        }

        private void PopulateRoomByTheme(Transform geometryTrans, System.Random random, RoomBlueprint room)
        {
            switch (room.Theme)
            {
                case ROOM_THEME.LIVING:
                {
                    if (TryFindWallSlot(room, 1.95f, 0.58f, 1.65f, random, out Vector3 tvPos, out Vector3 tvSize, out Vector3 tvNormal, out Vector3 tvStand))
                    {
                        BlockNavigation(Cube($"{room.Name} TV Stand", new Vector3(tvPos.x, 0.45f, tvPos.z), new Vector3(tvSize.x, 0.90f, tvSize.z), FURNITURE, geometryTrans, true));
                        Vector3 screenSize = Mathf.Abs(tvNormal.x) > 0.5f ? new Vector3(0.08f, 0.34f, 1.45f) : new Vector3(1.45f, 0.34f, 0.08f);
                        Cube($"{room.Name} TV Screen", new Vector3(tvPos.x, 1.00f, tvPos.z), screenSize, TV_SCREEN, Root);
                        FACILITIES.Add(new CivilianFacilitySpot(FACILITIES.Count, room.SectionId, $"{room.Name} TV", FACILITY_ACTIVITY_KIND.WATCH_TV, tvStand, -tvNormal, 0.92f));
                    }
                    TryPlaceDisplayValuable(geometryTrans, room, $"{room.Name} Trophy", 160 + 40 * random.Next(3), random);
                    break;
                }
                case ROOM_THEME.BEDROOM:
                {
                    if (TryFindWallSlot(room, 1.95f, 1.75f, 1.55f, random, out Vector3 bedPos, out Vector3 bedSize, out Vector3 bedNormal, out Vector3 bedStand))
                    {
                        BlockNavigation(Cube($"{room.Name} Bed", new Vector3(bedPos.x, 0.34f, bedPos.z), new Vector3(bedSize.x, 0.68f, bedSize.z), BED_COLOR, geometryTrans, true));
                        Vector3 pillowOffset = -bedNormal * (Mathf.Abs(bedNormal.x) > 0.5f ? bedSize.x * 0.32f : bedSize.z * 0.32f);
                        Vector3 pillowSize = Mathf.Abs(bedNormal.x) > 0.5f ? new Vector3(0.42f, 0.08f, 1.35f) : new Vector3(1.35f, 0.08f, 0.42f);
                        Cube($"{room.Name} Pillow", new Vector3(bedPos.x, 0.71f, bedPos.z) + pillowOffset, pillowSize, new Color(0.82f, 0.86f, 0.92f), Root);
                        FACILITIES.Add(new CivilianFacilitySpot(FACILITIES.Count, room.SectionId, $"{room.Name} Bed", FACILITY_ACTIVITY_KIND.SLEEP, bedStand, -bedNormal, 0.86f));
                    }
                    TryPlaceDrawer(geometryTrans, room, $"{room.Name} Dresser", hasLoot: true, 180 + 40 * random.Next(3), random);
                    break;
                }
                case ROOM_THEME.KITCHEN:
                {
                    if (TryFindWallSlot(room, 2.15f, 0.75f, 1.25f, random, out Vector3 sinkPos, out Vector3 sinkSize, out Vector3 sinkNormal, out Vector3 sinkStand))
                    {
                        BlockNavigation(Cube($"{room.Name} Sink", new Vector3(sinkPos.x, 0.50f, sinkPos.z), new Vector3(sinkSize.x, 1.0f, sinkSize.z), FURNITURE, geometryTrans, true));
                        Vector3 basinSize = Mathf.Abs(sinkNormal.x) > 0.5f ? new Vector3(0.44f, 0.04f, 0.88f) : new Vector3(0.88f, 0.04f, 0.44f);
                        Cube($"{room.Name} Basin", new Vector3(sinkPos.x, 1.02f, sinkPos.z), basinSize, WATER_TRIM, Root);
                        FACILITIES.Add(new CivilianFacilitySpot(FACILITIES.Count, room.SectionId, $"{room.Name} Sink", FACILITY_ACTIVITY_KIND.DRINK_WATER, sinkStand, -sinkNormal, 0.74f));
                    }
                    TryPlaceDrawer(geometryTrans, room, $"{room.Name} Drawer", random.Next(100) < 75, 130 + 40 * random.Next(3), random);
                    break;
                }
                case ROOM_THEME.STUDY:
                {
                    if (TryFindWallSlot(room, 2.15f, 0.70f, 1.25f, random, out Vector3 shelfPos, out Vector3 shelfSize, out Vector3 shelfNormal, out Vector3 shelfStand))
                    {
                        BlockNavigation(Cube($"{room.Name} Shelf", new Vector3(shelfPos.x, 0.72f, shelfPos.z), new Vector3(shelfSize.x, 1.44f, shelfSize.z), FURNITURE, geometryTrans, true));
                        FACILITIES.Add(new CivilianFacilitySpot(FACILITIES.Count, room.SectionId, $"{room.Name} Study", FACILITY_ACTIVITY_KIND.MEAL_OR_TIDY, shelfStand, -shelfNormal, 0.66f));
                    }
                    TryPlaceDrawer(geometryTrans, room, $"{room.Name} Desk", hasLoot: true, 210 + 40 * random.Next(3), random);
                    break;
                }
                case ROOM_THEME.VAULT:
                {
                    TryPlaceDisplayValuable(geometryTrans, room, $"{room.Name} Gem", 250 + 40 * random.Next(3), random);
                    TryPlaceDrawer(geometryTrans, room, $"{room.Name} Safe Drawer", hasLoot: true, 200 + 40 * random.Next(3), random);
                    break;
                }
                case ROOM_THEME.WARDROBE:
                {
                    TryPlaceCloset(geometryTrans, room, $"{room.Name} Wardrobe", random);
                    TryPlaceDrawer(geometryTrans, room, $"{room.Name} Chest", random.Next(100) < 65, 140 + 40 * random.Next(3), random);
                    break;
                }
                case ROOM_THEME.DINING:
                {
                    if (TryFindWallSlot(room, 1.70f, 0.90f, 1.35f, random, out Vector3 tablePos, out Vector3 tableSize, out Vector3 tableNormal, out Vector3 tableStand))
                    {
                        BlockNavigation(Cube($"{room.Name} Table", new Vector3(tablePos.x, 0.48f, tablePos.z), new Vector3(tableSize.x, 0.96f, tableSize.z), FURNITURE, geometryTrans, true));
                        FACILITIES.Add(new CivilianFacilitySpot(FACILITIES.Count, room.SectionId, $"{room.Name} Table", FACILITY_ACTIVITY_KIND.MEAL_OR_TIDY, tableStand, -tableNormal, 0.58f));
                    }
                    TryPlaceCloset(geometryTrans, room, $"{room.Name} Pantry", random);
                    break;
                }
                case ROOM_THEME.LOUNGE:
                {
                    TryPlaceDrawer(geometryTrans, room, $"{room.Name} Cabinet", random.Next(100) < 70, 140 + 40 * random.Next(3), random);
                    if (TryFindWallSlot(room, 1.25f, 0.85f, 1.0f, random, out Vector3 partPos, out Vector3 partSize, out _, out _))
                    {
                        BlockNavigation(Cube($"{room.Name} Partition", new Vector3(partPos.x, 0.52f, partPos.z), new Vector3(partSize.x, 1.04f, partSize.z), FURNITURE, geometryTrans, true));
                    }
                    break;
                }
            }
        }

        private bool TryPlaceDrawer(Transform geometryTrans, RoomBlueprint room, string label, bool hasLoot, int lootValue, System.Random random)
        {
            if (!TryFindWallSlot(room, 1.32f, 0.84f, 1.28f, random, out Vector3 bodyPos, out Vector3 bodySize, out Vector3 frontNormal, out Vector3 standPos))
            {
                return false;
            }
            Vector3 centeredBody = new(bodyPos.x, 0.50f, bodyPos.z);
            BlockNavigation(Cube(label, centeredBody, new Vector3(bodySize.x, 1.0f, bodySize.z), DRAWER_WOOD, geometryTrans, true));

            Vector3 leafSize = new(Mathf.Abs(frontNormal.x) > 0.5f ? bodySize.x * 0.55f : bodySize.x * 0.78f, 0.24f, Mathf.Abs(frontNormal.z) > 0.5f ? bodySize.z * 0.55f : bodySize.z * 0.78f);
            GameObject leafParentObj = new($"{label} Leaf Pivot");
            leafParentObj.transform.SetParent(Root, false);
            leafParentObj.transform.position = new Vector3(bodyPos.x, 0.76f, bodyPos.z);
            GameObject leafCubeObj = Cube($"{label} Tray", leafParentObj.transform.position, leafSize, DRAWER_LEAF, leafParentObj.transform, solid: false, worldScale: true);
            leafCubeObj.transform.localPosition = Vector3.zero;

            GameObject lootObj = null;
            if (hasLoot)
            {
                lootObj = Cube($"{label} Valuable", leafParentObj.transform.position + Vector3.up * 0.19f, new Vector3(0.36f, 0.24f, 0.36f), GOLD, leafParentObj.transform, solid: false, worldScale: true);
                lootObj.transform.localPosition = Vector3.up * 0.18f;
                lootObj.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
            }

            float frontHalfExtent = Mathf.Abs(frontNormal.x) > 0.5f ? bodySize.x * 0.5f : bodySize.z * 0.5f;
            Vector3 observePos = new Vector3(bodyPos.x, 0.82f, bodyPos.z) + frontNormal * (frontHalfExtent + 0.18f);
            Vector3 closedPos = new Vector3(bodyPos.x, 0.76f, bodyPos.z) + frontNormal * 0.06f;
            Vector3 openPos = new Vector3(bodyPos.x, 0.76f, bodyPos.z) + frontNormal * 0.48f;
            EVIDENCE_OBJECTS.Add(new EvidenceObject(EVIDENCE_OBJECTS.Count + 1, room.SectionId, label, EVIDENCE_OBJECT_KIND.DRAWER, observePos, standPos, baselineOpen: false, hasValuable: hasLoot, lootValue: lootValue, lootVisualObj: lootObj, drawerLeafTrans: leafParentObj.transform, closedLocalPos: closedPos, openLocalPos: openPos));
            return true;
        }

        private bool TryPlaceDisplayValuable(Transform geometryTrans, RoomBlueprint room, string label, int lootValue, System.Random random)
        {
            if (!TryFindWallSlot(room, 0.82f, 0.82f, 1.25f, random, out Vector3 pos, out Vector3 size, out _, out Vector3 standPos))
            {
                return false;
            }
            BlockNavigation(Cube($"{label} Pedestal", new Vector3(pos.x, 0.44f, pos.z), new Vector3(size.x, 0.88f, size.z), FURNITURE, geometryTrans, true));
            Vector3 gemPos = new(pos.x, 1.06f, pos.z);
            GameObject lootObj = Cube(label, gemPos, new Vector3(0.46f, 0.34f, 0.46f), GOLD, Root);
            lootObj.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
            EVIDENCE_OBJECTS.Add(new EvidenceObject(EVIDENCE_OBJECTS.Count + 1, room.SectionId, label, EVIDENCE_OBJECT_KIND.VALUABLE_DISPLAY, gemPos, standPos, baselineOpen: false, hasValuable: true, lootValue: lootValue, lootVisualObj: lootObj));
            return true;
        }

        private bool TryPlaceCloset(Transform geometryTrans, RoomBlueprint room, string label, System.Random random)
        {
            if (!TryFindWallSlot(room, 1.30f, 0.92f, 1.28f, random, out Vector3 closetPos, out Vector3 closetSize, out Vector3 frontNormal, out Vector3 standPos))
            {
                return false;
            }
            Vector3 fullPos = new(closetPos.x, 0.80f, closetPos.z);
            Vector3 fullSize = new(closetSize.x, 1.60f, closetSize.z);
            BlockNavigation(Cube(label, fullPos, fullSize, CLOSET_COLOR, geometryTrans, true));
            float halfDepth = Mathf.Abs(frontNormal.x) > 0.5f ? fullSize.x * 0.51f : fullSize.z * 0.51f;
            Vector3 doorTrimSize = new(Mathf.Abs(frontNormal.x) > 0.5f ? 0.05f : fullSize.x * 0.82f, fullSize.y * 0.82f, Mathf.Abs(frontNormal.z) > 0.5f ? 0.05f : fullSize.z * 0.82f);
            Cube($"{label} Door", fullPos + frontNormal * halfDepth, doorTrimSize, new Color(0.38f, 0.68f, 0.69f), Root);

            GameObject spotHolderObj = new($"{label} HidingSpot");
            spotHolderObj.transform.SetParent(Root, false);
            spotHolderObj.transform.position = standPos;
            AIHidingSpot hidingSpot = spotHolderObj.AddComponent<AIHidingSpot>();
            HIDING_SPOTS.Add(hidingSpot);
            room.ROOM_HIDING_SPOTS.Add(hidingSpot);
            return true;
        }

        private bool TryFindWallSlot(RoomBlueprint room, float widthAlongWall, float depthFromWall, float standOffset, System.Random random, out Vector3 bodyCenter, out Vector3 bodySize, out Vector3 frontNormal, out Vector3 standPos)
        {
            bodyCenter = Vector3.zero;
            bodySize = Vector3.one;
            frontNormal = Vector3.forward;
            standPos = Vector3.zero;

            int[] wallOrder = { 0, 1, 2, 3 };
            Shuffle(wallOrder, random);
            float[] tSamples = { 0.25f, 0.50f, 0.75f, 0.36f, 0.64f };
            Shuffle(tSamples, random);

            float wallMargin = WALL_THICKNESS * 0.5f + 0.08f;
            float innerMinX = room.Bounds.xMin + wallMargin;
            float innerMaxX = room.Bounds.xMax - wallMargin;
            float innerMinZ = room.Bounds.yMin + wallMargin;
            float innerMaxZ = room.Bounds.yMax - wallMargin;

            for (int w = 0; w < wallOrder.Length; w++)
            {
                int side = wallOrder[w];
                bool horizontalWall = side == 0 || side == 1;
                Vector3 normal = side == 0 ? Vector3.back : side == 1 ? Vector3.forward : side == 2 ? Vector3.right : Vector3.left;
                float sizeX = horizontalWall ? widthAlongWall : depthFromWall;
                float sizeZ = horizontalWall ? depthFromWall : widthAlongWall;
                float spanMin = horizontalWall ? innerMinX + sizeX * 0.5f + 0.25f : innerMinZ + sizeZ * 0.5f + 0.25f;
                float spanMax = horizontalWall ? innerMaxX - sizeX * 0.5f - 0.25f : innerMaxZ - sizeZ * 0.5f - 0.25f;
                if (spanMax < spanMin)
                {
                    continue;
                }

                for (int s = 0; s < tSamples.Length; s++)
                {
                    float along = Mathf.Lerp(spanMin, spanMax, tSamples[s]);
                    float px = side == 2 ? innerMinX + sizeX * 0.5f : side == 3 ? innerMaxX - sizeX * 0.5f : along;
                    float pz = side == 0 ? innerMaxZ - sizeZ * 0.5f : side == 1 ? innerMinZ + sizeZ * 0.5f : along;

                    float frontHalf = horizontalWall ? sizeZ * 0.5f : sizeX * 0.5f;
                    Vector3 candidateBody = new(px, 0f, pz);
                    Vector3 candidateStand = candidateBody + normal * (frontHalf + Mathf.Max(0.75f, standOffset - frontHalf));

                    if (candidateStand.x < innerMinX + 0.45f || candidateStand.x > innerMaxX - 0.45f || candidateStand.z < innerMinZ + 0.45f || candidateStand.z > innerMaxZ - 0.45f)
                    {
                        continue;
                    }

                    Rect bodyRect = new(px - sizeX * 0.5f - 0.34f, pz - sizeZ * 0.5f - 0.34f, sizeX + 0.68f, sizeZ + 0.68f);
                    Rect standRect = new(candidateStand.x - 0.42f, candidateStand.z - 0.42f, 0.84f, 0.84f);
                    if (!IsClearOfDoorways(room, bodyRect, candidateStand) || OverlapsOccupied(room, bodyRect) || OverlapsOccupied(room, standRect))
                    {
                        continue;
                    }

                    room.OCCUPIED_RECTS.Add(bodyRect);
                    room.OCCUPIED_RECTS.Add(standRect);
                    bodyCenter = candidateBody;
                    bodySize = new Vector3(sizeX, 1f, sizeZ);
                    frontNormal = normal;
                    standPos = candidateStand;
                    return true;
                }
            }
            return false;
        }

        private static bool IsClearOfDoorways(RoomBlueprint room, Rect propRect, Vector3 standPos)
        {
            float clearSq = DOOR_CLEARANCE_RADIUS * DOOR_CLEARANCE_RADIUS;
            for (int i = 0; i < room.DOOR_OPENINGS.Count; i++)
            {
                Vector3 door = room.DOOR_OPENINGS[i];
                float closestX = Mathf.Clamp(door.x, propRect.xMin, propRect.xMax);
                float closestZ = Mathf.Clamp(door.z, propRect.yMin, propRect.yMax);
                float dx = door.x - closestX;
                float dz = door.z - closestZ;
                if (dx * dx + dz * dz < clearSq)
                {
                    return false;
                }
                float sdx = door.x - standPos.x;
                float sdz = door.z - standPos.z;
                if (sdx * sdx + sdz * sdz < 1.25f * 1.25f)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool OverlapsOccupied(RoomBlueprint room, Rect rect)
        {
            for (int i = 0; i < room.OCCUPIED_RECTS.Count; i++)
            {
                if (room.OCCUPIED_RECTS[i].Overlaps(rect))
                {
                    return true;
                }
            }
            return false;
        }

        private void AddRoomSafeAnchors(RoomBlueprint room)
        {
            Vector3[] corners =
            {
                new(room.Bounds.xMin + 1.15f, 0f, room.Bounds.yMin + 1.15f),
                new(room.Bounds.xMax - 1.15f, 0f, room.Bounds.yMax - 1.15f),
                new(room.Bounds.xMin + 1.15f, 0f, room.Bounds.yMax - 1.15f),
                new(room.Bounds.xMax - 1.15f, 0f, room.Bounds.yMin + 1.15f)
            };
            int added = 0;
            for (int i = 0; i < corners.Length && added < 2; i++)
            {
                bool farFromDoors = true;
                for (int d = 0; d < room.DOOR_OPENINGS.Count; d++)
                {
                    if ((corners[i] - room.DOOR_OPENINGS[d]).sqrMagnitude < 2.5f * 2.5f)
                    {
                        farFromDoors = false;
                        break;
                    }
                }
                if (farFromDoors)
                {
                    SAFE_RETREAT_ANCHORS.Add(corners[i]);
                    added++;
                }
            }
            if (added == 0)
            {
                SAFE_RETREAT_ANCHORS.Add(room.Center);
            }
        }

        private void BuildConnectionsAndRoomCheckPoints(List<RoomBlueprint> rooms, List<HeistSectionInfo> sections, bool verticalCorridor)
        {
            // Link consecutive corridor segments.
            int hallBaseId = rooms.Count;
            for (int h = hallBaseId; h + 1 < sections.Count; h++)
            {
                sections[h].AddConnection(h + 1);
                sections[h + 1].AddConnection(h);
            }

            int cpId = 1;
            for (int i = 0; i < rooms.Count; i++)
            {
                RoomBlueprint r = rooms[i];
                HeistSectionInfo sec = sections[r.SectionId];

                if (r.HasCorridorDoor && r.CorridorSectionId >= 0)
                {
                    Vector3 intoRoom = verticalCorridor ? (r.IsWingA ? Vector3.right : Vector3.left) : (r.IsWingA ? Vector3.forward : Vector3.back);
                    Vector3 roomSide = SampleWalkable(r.CorridorDoorCenter + intoRoom * 0.85f);
                    Vector3 hallSide = SampleWalkable(r.CorridorDoorCenter - intoRoom * 0.85f);
                    sec.AddConnection(r.CorridorSectionId);
                    sections[r.CorridorSectionId].AddConnection(r.SectionId);
                    sec.AddDoorwayAnchor(roomSide);
                    sections[r.CorridorSectionId].AddDoorwayAnchor(hallSide);
                }

                if (r.HasNextSideDoor && r.NextRoomSectionId >= 0)
                {
                    Vector3 stepAxis = verticalCorridor ? Vector3.forward : Vector3.right;
                    Vector3 sideA = SampleWalkable(r.NextSideDoorCenter - stepAxis * 0.85f);
                    Vector3 sideB = SampleWalkable(r.NextSideDoorCenter + stepAxis * 0.85f);
                    sec.AddConnection(r.NextRoomSectionId);
                    sections[r.NextRoomSectionId].AddConnection(r.SectionId);
                    sec.AddDoorwayAnchor(sideA);
                    sections[r.NextRoomSectionId].AddDoorwayAnchor(sideB);
                }

                // Mandatory checkpoints for Police room clearing:
                // 1) Entrance threshold, 2) All 4 interior corners (including walls flanking the doorway),
                // 3) Doorway-flank & furniture blind spots, 4) Interactive hiding closets.
                Vector3 entranceAnchor = sec.DoorwayAnchors.Count > 0 ? sec.DoorwayAnchors[0] : SampleWalkable(r.Center);
                sec.AddMandatoryCheckPoint(new HeistRoomCheckPoint(cpId++, ROOM_CHECKPOINT_KIND.ENTRANCE, entranceAnchor));

                Vector3[] cornerCandidates =
                {
                    new(r.Bounds.xMin + 0.95f, 0f, r.Bounds.yMin + 0.95f),
                    new(r.Bounds.xMax - 0.95f, 0f, r.Bounds.yMax - 0.95f),
                    new(r.Bounds.xMin + 0.95f, 0f, r.Bounds.yMax - 0.95f),
                    new(r.Bounds.xMax - 0.95f, 0f, r.Bounds.yMin + 0.95f)
                };
                for (int c = 0; c < cornerCandidates.Length; c++)
                {
                    TryAddDistinctCheckPoint(sec, r.Bounds, ref cpId, ROOM_CHECKPOINT_KIND.CORNER, cornerCandidates[c], minSpacing: 1.55f);
                }

                if (r.HasCorridorDoor)
                {
                    Vector3 intoRoom = verticalCorridor ? (r.IsWingA ? Vector3.right : Vector3.left) : (r.IsWingA ? Vector3.forward : Vector3.back);
                    Vector3 alongWall = verticalCorridor ? Vector3.forward : Vector3.right;
                    Vector3 flankBase = r.CorridorDoorCenter + intoRoom * 0.85f;
                    TryAddDistinctCheckPoint(sec, r.Bounds, ref cpId, ROOM_CHECKPOINT_KIND.BLIND_SPOT, flankBase - alongWall * 1.85f, minSpacing: 1.55f);
                    TryAddDistinctCheckPoint(sec, r.Bounds, ref cpId, ROOM_CHECKPOINT_KIND.BLIND_SPOT, flankBase + alongWall * 1.85f, minSpacing: 1.55f);
                }

                int addedPropBlindSpots = 0;
                for (int p = 0; p < r.OCCUPIED_RECTS.Count && addedPropBlindSpots < 2; p += 2)
                {
                    Rect propRect = r.OCCUPIED_RECTS[p];
                    Vector3[] sideSamples =
                    {
                        new(propRect.xMin - 0.35f, 0f, propRect.center.y),
                        new(propRect.xMax + 0.35f, 0f, propRect.center.y),
                        new(propRect.center.x, 0f, propRect.yMin - 0.35f),
                        new(propRect.center.x, 0f, propRect.yMax + 0.35f)
                    };
                    for (int s = 0; s < sideSamples.Length && addedPropBlindSpots < 2; s++)
                    {
                        if (TryAddDistinctCheckPoint(sec, r.Bounds, ref cpId, ROOM_CHECKPOINT_KIND.BLIND_SPOT, sideSamples[s], minSpacing: 1.75f))
                        {
                            addedPropBlindSpots++;
                        }
                    }
                }

                for (int h = 0; h < r.ROOM_HIDING_SPOTS.Count; h++)
                {
                    AIHidingSpot spot = r.ROOM_HIDING_SPOTS[h];
                    sec.AddMandatoryCheckPoint(new HeistRoomCheckPoint(cpId++, ROOM_CHECKPOINT_KIND.HIDING_SPOT, SampleWalkable(spot.InspectionPosition), spot));
                }
            }
        }

        private static bool TryAddDistinctCheckPoint(HeistSectionInfo sec, Rect roomBounds, ref int cpId, ROOM_CHECKPOINT_KIND kind, Vector3 rawPosition, float minSpacing)
        {
            Vector3 sampled = SampleWalkable(rawPosition);
            if (!roomBounds.Contains(new Vector2(sampled.x, sampled.z)))
            {
                return false;
            }
            float minSpacingSq = minSpacing * minSpacing;
            IReadOnlyList<HeistRoomCheckPoint> existing = sec.MandatoryCheckPoints;
            for (int i = 0; i < existing.Count; i++)
            {
                Vector3 delta = existing[i].Position - sampled;
                delta.y = 0f;
                if (delta.sqrMagnitude < minSpacingSq)
                {
                    return false;
                }
            }
            sec.AddMandatoryCheckPoint(new HeistRoomCheckPoint(cpId++, kind, sampled));
            return true;
        }

        private void ValidateNavMeshReachability(List<RoomBlueprint> rooms)
        {
            NavMeshPath path = new();
            for (int i = FACILITIES.Count - 1; i >= 0; i--)
            {
                Vector3 sampled = SampleWalkable(FACILITIES[i].StandPosition);
                if (!HasCompletePath(EntryPosition, sampled, path) || !HasCompletePath(PoliceEntryPosition, sampled, path))
                {
                    FACILITIES.RemoveAt(i);
                }
            }
            if (FACILITIES.Count == 0 && rooms.Count > 0)
            {
                FACILITIES.Add(new CivilianFacilitySpot(0, rooms[0].SectionId, $"{rooms[0].Name} Area", FACILITY_ACTIVITY_KIND.MEAL_OR_TIDY, SampleWalkable(rooms[0].Center), Vector3.forward, 0.7f));
            }

            for (int i = SAFE_RETREAT_ANCHORS.Count - 1; i >= 0; i--)
            {
                Vector3 sampled = SampleWalkable(SAFE_RETREAT_ANCHORS[i]);
                if (!HasCompletePath(EntryPosition, sampled, path))
                {
                    SAFE_RETREAT_ANCHORS.RemoveAt(i);
                }
                else
                {
                    SAFE_RETREAT_ANCHORS[i] = sampled;
                }
            }

            UnreachableRoomCount = 0;
            for (int i = 0; i < rooms.Count; i++)
            {
                HeistSectionInfo sec = Topology.GetSection(rooms[i].SectionId);
                Vector3 checkTarget = sec.DoorwayAnchors.Count > 0 ? sec.DoorwayAnchors[0] : SampleWalkable(rooms[i].Center);
                if (!HasCompletePath(PoliceEntryPosition, checkTarget, path))
                {
                    UnreachableRoomCount++;
                }
            }
        }

        private void BuildDynamicGuardPatrol(System.Random random, List<RoomBlueprint> rooms, List<Vector3> corridorWaypoints)
        {
            List<Vector3> route = new(8);
            bool reverse = random.Next(2) == 0;
            if (reverse)
            {
                corridorWaypoints.Reverse();
            }

            List<RoomBlueprint> roomChoices = new(rooms);
            Shuffle(roomChoices, random);
            int roomCursor = 0;
            for (int i = 0; i < corridorWaypoints.Count; i++)
            {
                route.Add(SampleWalkable(corridorWaypoints[i]));
                if ((i == 1 || i == corridorWaypoints.Count - 1) && roomCursor < roomChoices.Count)
                {
                    HeistSectionInfo sec = Topology.GetSection(roomChoices[roomCursor++].SectionId);
                    Vector3 roomVisit = sec.DoorwayAnchors.Count > 0 ? sec.DoorwayAnchors[0] : SampleWalkable(sec.Center);
                    route.Add(SampleWalkable(roomVisit));
                }
            }
            if (route.Count > 1)
            {
                // Rotate patrol order so the guard spawns farthest from player entry on frame 0.
                int bestStart = 0;
                float bestDistSq = -1f;
                for (int i = 0; i < route.Count; i++)
                {
                    float dSq = (route[i] - EntryPosition).sqrMagnitude;
                    if (dSq > bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestStart = i;
                    }
                }
                Vector3[] rotated = new Vector3[route.Count];
                for (int i = 0; i < route.Count; i++)
                {
                    rotated[i] = route[(bestStart + i) % route.Count];
                }
                PatrolPoints = rotated;
            }
            else
            {
                PatrolPoints = route.Count > 0 ? route.ToArray() : new[] { CorridorHubPosition };
            }
        }

        private void BuildDynamicDemoRoute(List<RoomBlueprint> rooms, List<Vector3> corridorWaypoints, bool verticalCorridor)
        {
            Vector3 hallDir = verticalCorridor ? Vector3.forward : Vector3.right;
            DemoGuardStart = SampleWalkable(CorridorHubPosition - hallDir * 4.5f);
            DemoPlayerStart = SampleWalkable(CorridorHubPosition - hallDir * 0.5f);
            DemoGuardYaw = verticalCorridor ? 0f : 90f;

            // Pick a room ahead of the player along hallDir that connects via a side door to a neighbor.
            RoomBlueprint targetRoom = null;
            RoomBlueprint neighborRoom = null;
            for (int pass = 0; pass < 2 && targetRoom == null; pass++)
            {
                bool requireAhead = pass == 0;
                for (int i = 0; i < rooms.Count; i++)
                {
                    bool ahead = Vector3.Dot(rooms[i].Center - DemoPlayerStart, hallDir) >= -0.5f;
                    if ((!requireAhead || ahead) && rooms[i].HasCorridorDoor && rooms[i].HasNextSideDoor && rooms[i].NextRoomSectionId >= 0)
                    {
                        targetRoom = rooms[i];
                        neighborRoom = rooms[rooms[i].NextRoomSectionId];
                        break;
                    }
                }
            }
            if (targetRoom == null)
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    if (rooms[i].HasCorridorDoor)
                    {
                        targetRoom = rooms[i];
                        break;
                    }
                }
            }

            List<Vector3> demoPoints = new();
            if (targetRoom != null)
            {
                Vector3 hallBeforeDoor = verticalCorridor ? new Vector3(CorridorHubPosition.x, 0f, targetRoom.CorridorDoorCenter.z) : new Vector3(targetRoom.CorridorDoorCenter.x, 0f, CorridorHubPosition.z);
                demoPoints.Add(SampleWalkable(hallBeforeDoor));
                demoPoints.Add(SampleWalkable(targetRoom.Center));
                if (neighborRoom != null)
                {
                    demoPoints.Add(SampleWalkable(targetRoom.NextSideDoorCenter));
                    demoPoints.Add(SampleWalkable(neighborRoom.Center));
                }
            }
            else if (corridorWaypoints.Count > 0)
            {
                demoPoints.Add(SampleWalkable(corridorWaypoints[corridorWaypoints.Count - 1]));
            }
            DemoRoute = demoPoints.ToArray();
        }

        private int CountValuables()
        {
            int count = 0;
            for (int i = 0; i < EVIDENCE_OBJECTS.Count; i++)
            {
                if (EVIDENCE_OBJECTS[i].BaselineHasValuable)
                {
                    count++;
                }
            }
            return count;
        }

        private static string GetThemeTag(ROOM_THEME theme)
        {
            switch (theme)
            {
                case ROOM_THEME.LIVING: return "TV";
                case ROOM_THEME.BEDROOM: return "BED";
                case ROOM_THEME.KITCHEN: return "KITCHEN";
                case ROOM_THEME.STUDY: return "STUDY";
                case ROOM_THEME.VAULT: return "VAULT";
                case ROOM_THEME.WARDROBE: return "CLOSET";
                case ROOM_THEME.DINING: return "DINING";
                default: return "LOUNGE";
            }
        }

        private static bool HasCompletePath(Vector3 from, Vector3 to, NavMeshPath path)
        {
            path.ClearCorners();
            return NavMesh.CalculatePath(from, to, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
        }

        private static Vector3 SampleWalkable(Vector3 position)
        {
            return NavMesh.SamplePosition(position, out NavMeshHit hit, 1.35f, NavMesh.AllAreas) ? hit.position : position;
        }

        private static void Shuffle<T>(IList<T> list, System.Random random)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        public void Dispose()
        {
            Root.gameObject.SetActive(false);
            SURFACE.RemoveData();
            UnityEngine.Object.Destroy(SURFACE.navMeshData);
            UnityEngine.Object.Destroy(Root.gameObject);
        }

        private void Wall(float start, float end, float fixedAxis, bool horizontal, Transform parentTrans)
        {
            float middle = (start + end) * 0.5f;
            Vector3 position = horizontal ? new Vector3(middle, 0.65f, fixedAxis) : new Vector3(fixedAxis, 0.65f, middle);
            Vector3 size = horizontal ? new Vector3(end - start, 1.30f, WALL_THICKNESS) : new Vector3(WALL_THICKNESS, 1.30f, end - start);
            BlockNavigation(Cube("Wall", position, size, WALL, parentTrans, true));
        }

        private static void BlockNavigation(GameObject obstacleObj)
        {
            NavMeshModifier modifier = obstacleObj.AddComponent<NavMeshModifier>();
            modifier.overrideArea = true;
            modifier.area = 1;
            modifier.applyToChildren = false;
        }

        public GameObject Cube(string label, Vector3 position, Vector3 size, Color color, Transform parentTrans, bool solid = false, bool worldScale = false)
        {
            GameObject cubeObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cubeObj.name = label;
            cubeObj.transform.position = position;
            cubeObj.transform.localScale = size;
            cubeObj.transform.SetParent(parentTrans, worldScale);
            if (!solid)
            {
                cubeObj.GetComponent<Collider>().enabled = false;
                cubeObj.layer = 2;
            }
            if (!MATERIALS.TryGetValue(color, out Material material))
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color")) { color = color };
                MATERIALS.Add(color, material);
            }
            cubeObj.GetComponent<Renderer>().sharedMaterial = material;
            return cubeObj;
        }
    }
}
