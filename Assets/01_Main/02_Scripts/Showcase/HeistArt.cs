using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace RunAway.Showcase
{
    internal sealed class HeistArt
    {
        private sealed class Part
        {
            public string Name;
            public Vector3 Pivot;
            public Mesh Mesh;
            public Material[] Materials;
        }

        private sealed class Model
        {
            public Vector3 Minimum;
            public Vector3 Maximum;
            public Part[] Parts;
        }

        private readonly Dictionary<string, Model> MODELS = new();
        private readonly Dictionary<Color32, Material> MATERIALS = new();

        public Transform Place(string modelName, Transform parentTrans, Vector3 position, Quaternion rotation, Vector3 dimensions)
        {
            if (!MODELS.TryGetValue(modelName, out Model model))
            {
                model = Load(modelName);
                MODELS.Add(modelName, model);
            }
            if (model == null)
            {
                return null;
            }

            Transform rootTrans = new GameObject(modelName).transform;
            rootTrans.SetParent(parentTrans, false);
            rootTrans.SetPositionAndRotation(position, rotation);
            Vector3 nativeSize = model.Maximum - model.Minimum;
            rootTrans.localScale = new(dimensions.x / nativeSize.x, dimensions.y / nativeSize.y, dimensions.z / nativeSize.z);
            Vector3 baseCenter = (model.Minimum + model.Maximum) * 0.5f;
            baseCenter.y = model.Minimum.y;
            foreach (Part part in model.Parts)
            {
                GameObject partObj = new(part.Name, typeof(MeshFilter), typeof(MeshRenderer));
                partObj.layer = 2;
                partObj.transform.SetParent(rootTrans, false);
                partObj.transform.localPosition = part.Pivot - baseCenter;
                partObj.GetComponent<MeshFilter>().sharedMesh = part.Mesh;
                partObj.GetComponent<MeshRenderer>().sharedMaterials = part.Materials;
            }
            return rootTrans;
        }

        private Model Load(string modelName)
        {
            TextAsset modelData = Resources.Load<TextAsset>($"HeistArt/{modelName}");
            if (modelData == null)
            {
                return null;
            }

            using MemoryStream stream = new(modelData.bytes, false);
            using BinaryReader reader = new(stream);
            Material[] materials = new Material[reader.ReadInt32()];
            for (int i = 0; i < materials.Length; i++)
            {
                Color32 color = new(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), 255);
                if (!MATERIALS.TryGetValue(color, out Material material))
                {
                    Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                    material = new Material(shader) { color = color };
                    material.SetFloat("_Smoothness", 0.18f);
                    MATERIALS.Add(color, material);
                }
                materials[i] = material;
            }

            Model model = new() { Minimum = ReadVector(reader), Maximum = ReadVector(reader), Parts = new Part[reader.ReadInt32()] };
            for (int p = 0; p < model.Parts.Length; p++)
            {
                string partName = reader.ReadString();
                Vector3 pivot = ReadVector(reader);
                int sectionCount = reader.ReadInt32();
                List<Vector3> vertices = new();
                List<Vector3> normals = new();
                int[][] triangles = new int[sectionCount][];
                Material[] partMaterials = new Material[sectionCount];
                for (int s = 0; s < sectionCount; s++)
                {
                    partMaterials[s] = materials[reader.ReadInt32()];
                    int count = reader.ReadInt32();
                    int start = vertices.Count;
                    int[] indices = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        vertices.Add(ReadVector(reader));
                        indices[i] = start + i;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        normals.Add(ReadVector(reader));
                    }
                    triangles[s] = indices;
                }

                Mesh mesh = new() { name = $"{modelName} {partName}" };
                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.subMeshCount = sectionCount;
                for (int s = 0; s < sectionCount; s++)
                {
                    mesh.SetTriangles(triangles[s], s, false);
                }
                mesh.RecalculateBounds();
                model.Parts[p] = new Part { Name = partName, Pivot = pivot, Mesh = mesh, Materials = partMaterials };
            }
            return model;
        }

        private static Vector3 ReadVector(BinaryReader reader)
        {
            return new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }

        public void Dispose()
        {
            foreach (Model model in MODELS.Values)
            {
                if (model == null)
                {
                    continue;
                }
                foreach (Part part in model.Parts)
                {
                    Object.Destroy(part.Mesh);
                }
            }
            foreach (Material material in MATERIALS.Values)
            {
                Object.Destroy(material);
            }
        }
    }
}
