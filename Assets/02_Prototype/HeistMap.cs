using System;
using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.Prototype
{
    internal sealed class HeistMap
    {
        private static readonly Color FLOOR = new(0.13f, 0.18f, 0.23f);
        private static readonly Color WALL = new(0.34f, 0.43f, 0.50f);
        private static readonly Color FURNITURE = new(0.25f, 0.33f, 0.39f);
        private static readonly Color GOLD = new(1f, 0.77f, 0.32f);
        private static readonly Vector3[] ROOM_CENTERS = { new(5.5f, 0f, 3f), new(18.5f, 0f, 3f), new(5.5f, 0f, 13f), new(18.5f, 0f, 13f) };
        private static readonly Vector2[] FURNITURE_OFFSETS = { new(-3.4f, -1.8f), new(3.4f, -1.8f), new(-3.4f, 1.8f), new(3.4f, 1.8f) };
        public static readonly Vector3 ENTRY = new(1.6f, 0f, 8f);
        public static readonly Vector3 POLICE_ENTRY = new(22.4f, 0f, 8f);
        public const int WIDTH = 24;
        public const int DEPTH = 16;
        public const int OBSTACLES = 1;

        private readonly Dictionary<Color, Material> MATERIALS;
        private readonly NavMeshSurface SURFACE;
        public Transform Root { get; }
        public Loot[] Valuables { get; }
        public Vector3[] PatrolPoints { get; }
        public Vector3 GuardStart => PatrolPoints[0];
        public Vector3 CivilianStart { get; }
        public Vector3[] CivilianPoints { get; }
        public Vector3 CameraPosition { get; }
        public bool CameraFacesNorth { get; }

        public HeistMap(Transform parentTrans, int seed, Dictionary<Color, Material> materials)
        {
            MATERIALS = materials;
            Root = new GameObject("House").transform;
            Root.SetParent(parentTrans, false);
            Transform geometryTrans = new GameObject("Floor plan").transform;
            geometryTrans.SetParent(Root, false);
            Cube("Ground", new Vector3(12f, -0.2f, 8f), new Vector3(WIDTH, 0.4f, DEPTH), FLOOR, geometryTrans, true);
            for (int roomIndex = 0; roomIndex < ROOM_CENTERS.Length; roomIndex++)
            {
                Vector3 center = ROOM_CENTERS[roomIndex];
                Color carpet = roomIndex % 2 == 0 ? new Color(0.17f, 0.23f, 0.28f) : new Color(0.20f, 0.23f, 0.27f);
                Cube("Room inset", center + Vector3.up * 0.008f, new Vector3(10.1f, 0.014f, 5.35f), carpet, geometryTrans);
            }

            // Openings share the same collision and navigation geometry.
            Wall(0f, DEPTH, WIDTH, false, geometryTrans);
            Wall(0f, DEPTH, 0f, false, geometryTrans);
            Wall(0f, WIDTH, 0f, true, geometryTrans);
            Wall(0f, WIDTH, DEPTH, true, geometryTrans);
            Wall(0f, 6f, 12f, false, geometryTrans);
            Wall(10f, DEPTH, 12f, false, geometryTrans);
            for (int z = 6; z <= 10; z += 4)
            {
                Wall(0f, 3f, z, true, geometryTrans);
                Wall(6f, 16f, z, true, geometryTrans);
                Wall(19f, WIDTH, z, true, geometryTrans);
            }

            Cube("Extraction", ENTRY + Vector3.up * 0.024f, new Vector3(2.1f, 0.028f, 2.4f), new Color(0.16f, 0.52f, 0.43f), Root);
            Cube("Police entry", POLICE_ENTRY + Vector3.up * 0.024f, new Vector3(1.8f, 0.028f, 2.4f), new Color(0.22f, 0.33f, 0.53f), Root);

            System.Random random = new(seed);
            Valuables = new Loot[ROOM_CENTERS.Length];
            for (int roomIndex = 0; roomIndex < ROOM_CENTERS.Length; roomIndex++)
            {
                Vector3 center = ROOM_CENTERS[roomIndex];
                int slot = random.Next(FURNITURE_OFFSETS.Length);
                for (int furnitureIndex = 0; furnitureIndex < 2; furnitureIndex++)
                {
                    Vector2 offset = FURNITURE_OFFSETS[(slot + furnitureIndex * 2) % FURNITURE_OFFSETS.Length];
                    bool wide = random.Next(2) == 0;
                    Vector3 position = center + new Vector3(offset.x, 0.55f, offset.y);
                    Vector3 size = wide ? new Vector3(2.1f, 1.1f, 0.86f) : new Vector3(1.15f, 1.1f, 1.05f);
                    GameObject furnitureObj = Cube(wide ? "Cabinet" : "Crate", position, size, FURNITURE, geometryTrans, true);
                    BlockNavigation(furnitureObj);
                    Cube("Furniture trim", position + Vector3.up * 0.556f, new Vector3(size.x * 0.83f, 0.015f, size.z * 0.73f), WALL, furnitureObj.transform, worldScale: true);
                }

                Vector3 lootPosition = center + new Vector3(random.Next(2) == 0 ? 1.15f : -1.15f, 0.21f, random.Next(2) == 0 ? 0.65f : -0.65f);
                GameObject lootObj = Cube("Valuable", lootPosition, new Vector3(0.58f, 0.40f, 0.58f), GOLD, Root);
                lootObj.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
                Valuables[roomIndex] = new Loot(lootObj, 120 + 40 * random.Next(5));
            }

            int guardSide = random.Next(2);
            PatrolPoints = guardSide == 0
                ? new Vector3[] { new(9f, 0f, 8f), new(4.5f, 0f, 8f), ROOM_CENTERS[0], new(13f, 0f, 8f), new(17.5f, 0f, 8f), ROOM_CENTERS[3] }
                : new Vector3[] { new(15f, 0f, 8f), new(17.5f, 0f, 8f), ROOM_CENTERS[1], new(11f, 0f, 8f), new(4.5f, 0f, 8f), ROOM_CENTERS[2] };
            CivilianStart = ROOM_CENTERS[random.Next(ROOM_CENTERS.Length)];
            CivilianPoints = new[] { CivilianStart, CivilianStart + Vector3.right * 1.9f };
            CameraFacesNorth = random.Next(2) == 0;
            CameraPosition = new Vector3(random.Next(2) == 0 ? 7.7f : 16.3f, 0f, CameraFacesNorth ? 6.45f : 9.55f);

            SURFACE = geometryTrans.gameObject.AddComponent<NavMeshSurface>();
            SURFACE.collectObjects = CollectObjects.Children;
            SURFACE.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            Physics.SyncTransforms();
            SURFACE.BuildNavMesh();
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
            Vector3 size = horizontal ? new Vector3(end - start, 1.30f, 0.24f) : new Vector3(0.24f, 1.30f, end - start);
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

        public readonly struct Loot
        {
            public readonly GameObject ITEM_OBJ;
            public readonly int VALUE;

            public Loot(GameObject itemObj, int value)
            {
                ITEM_OBJ = itemObj;
                VALUE = value;
            }
        }
    }
}
