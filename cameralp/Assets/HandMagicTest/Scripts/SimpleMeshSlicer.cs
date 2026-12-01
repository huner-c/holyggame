using System;
using System.Collections.Generic;
using UnityEngine;

namespace HandMagicTest
{
    public static class SimpleMeshSlicer
    {
        private struct VertexData
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Vector2 Uv;
        }

        private class MeshBuilder
        {
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<Vector3> Normals = new List<Vector3>();
            public readonly List<Vector2> Uvs = new List<Vector2>();
            public readonly List<List<int>> Submeshes = new List<List<int>>();

            public MeshBuilder(int submeshCount)
            {
                for (int i = 0; i < submeshCount; i++)
                {
                    Submeshes.Add(new List<int>());
                }
            }

            public int AddVertex(Vector3 pos, Vector3 normal, Vector2 uv)
            {
                Vertices.Add(pos);
                Normals.Add(normal);
                Uvs.Add(uv);
                return Vertices.Count - 1;
            }

            public void AddTriangle(int submesh, VertexData a, VertexData b, VertexData c)
            {
                List<int> tris = Submeshes[submesh];
                tris.Add(AddVertex(a.Position, a.Normal, a.Uv));
                tris.Add(AddVertex(b.Position, b.Normal, b.Uv));
                tris.Add(AddVertex(c.Position, c.Normal, c.Uv));
            }

            public Mesh Build(string name)
            {
                var nonEmptySubmeshes = new List<int[]>();
                for (int i = 0; i < Submeshes.Count; i++)
                {
                    if (Submeshes[i].Count >= 3)
                    {
                        nonEmptySubmeshes.Add(Submeshes[i].ToArray());
                    }
                }

                var mesh = new Mesh
                {
                    name = name,
                    indexFormat = Vertices.Count > 65000
                        ? UnityEngine.Rendering.IndexFormat.UInt32
                        : UnityEngine.Rendering.IndexFormat.UInt16
                };

                mesh.SetVertices(Vertices);
                mesh.SetNormals(Normals);
                mesh.SetUVs(0, Uvs);
                mesh.subMeshCount = nonEmptySubmeshes.Count;

                for (int i = 0; i < nonEmptySubmeshes.Count; i++)
                {
                    mesh.SetTriangles(nonEmptySubmeshes[i], i, false);
                }

                mesh.RecalculateBounds();
                return mesh;
            }
        }

        public static bool Slice(GameObject target, Vector3 worldPlanePoint, Vector3 worldPlaneNormal, Material cutCapMaterial)
        {
            if (target == null) return false;

            if (target.TryGetComponent(out SliceableObject sliceable) && !sliceable.CanSlice)
            {
                return false;
            }

            if (!target.TryGetComponent(out MeshFilter meshFilter) || meshFilter.sharedMesh == null)
            {
                return false;
            }

            if (!target.TryGetComponent(out MeshRenderer meshRenderer))
            {
                return false;
            }

            Mesh sourceMesh = meshFilter.sharedMesh;
            Vector3[] srcVerts = sourceMesh.vertices;
            Vector3[] srcNormals = sourceMesh.normals;
            Vector2[] srcUvs = sourceMesh.uv;

            bool hasNormals = srcNormals != null && srcNormals.Length == srcVerts.Length;
            bool hasUvs = srcUvs != null && srcUvs.Length == srcVerts.Length;

            // Convert world plane into local mesh space, preserving plane orientation under non-uniform scale.
            Vector3 localPoint = target.transform.InverseTransformPoint(worldPlanePoint);
            Vector3 localNormal = target.transform.localToWorldMatrix.transpose.MultiplyVector(worldPlaneNormal).normalized;
            if (localNormal.sqrMagnitude < 1e-6f) return false;

            Material[] origMaterials = meshRenderer.sharedMaterials;
            int origSubmeshCount = Mathf.Max(1, sourceMesh.subMeshCount);
            int capSubmeshIndex = origSubmeshCount;

            for (int i = 0; i < origMaterials.Length; i++)
            {
                if (origMaterials[i] == cutCapMaterial && i < origSubmeshCount)
                {
                    capSubmeshIndex = i;
                    break;
                }
            }

            int totalSubmeshSlots = Mathf.Max(origSubmeshCount, capSubmeshIndex + 1);
            var posBuilder = new MeshBuilder(totalSubmeshSlots);
            var negBuilder = new MeshBuilder(totalSubmeshSlots);

            var cutSegments = new List<(Vector3 a, Vector3 b)>();

            for (int sub = 0; sub < origSubmeshCount; sub++)
            {
                int[] tris = sourceMesh.GetTriangles(sub);
                for (int i = 0; i < tris.Length; i += 3)
                {
                    VertexData v0 = MakeVertex(tris[i], srcVerts, srcNormals, srcUvs, hasNormals, hasUvs);
                    VertexData v1 = MakeVertex(tris[i + 1], srcVerts, srcNormals, srcUvs, hasNormals, hasUvs);
                    VertexData v2 = MakeVertex(tris[i + 2], srcVerts, srcNormals, srcUvs, hasNormals, hasUvs);

                    float d0 = Vector3.Dot(localNormal, v0.Position - localPoint);
                    float d1 = Vector3.Dot(localNormal, v1.Position - localPoint);
                    float d2 = Vector3.Dot(localNormal, v2.Position - localPoint);

                    bool s0 = d0 >= 0f;
                    bool s1 = d1 >= 0f;
                    bool s2 = d2 >= 0f;

                    if (s0 && s1 && s2)
                    {
                        posBuilder.AddTriangle(sub, v0, v1, v2);
                    }
                    else if (!s0 && !s1 && !s2)
                    {
                        negBuilder.AddTriangle(sub, v0, v1, v2);
                    }
                    else
                    {
                        SplitTriangle(
                            sub,
                            v0, v1, v2,
                            d0, d1, d2,
                            s0, s1, s2,
                            posBuilder,
                            negBuilder,
                            cutSegments);
                    }
                }
            }

            if (cutSegments.Count == 0 || !HasAnyTriangles(posBuilder) || !HasAnyTriangles(negBuilder))
            {
                return false;
            }

            BuildCap(posBuilder, capSubmeshIndex, cutSegments, -localNormal);
            BuildCap(negBuilder, capSubmeshIndex, cutSegments, localNormal);

            Mesh posMesh = posBuilder.Build(target.name + "_HalfA");
            Mesh negMesh = negBuilder.Build(target.name + "_HalfB");

            if (posMesh.bounds.size.magnitude < 0.05f || negMesh.bounds.size.magnitude < 0.05f)
            {
                UnityEngine.Object.Destroy(posMesh);
                UnityEngine.Object.Destroy(negMesh);
                return false;
            }

            Material[] posMats = BuildMaterialsForBuilder(posBuilder, origMaterials, cutCapMaterial, capSubmeshIndex);
            Material[] negMats = BuildMaterialsForBuilder(negBuilder, origMaterials, cutCapMaterial, capSubmeshIndex);

            int nextDepth = sliceable != null ? sliceable.sliceDepth + 1 : 1;
            int maxDepth = sliceable != null ? sliceable.maxSliceDepth : 4;

            Vector3 normalizedWorldNormal = worldPlaneNormal.normalized;
            SpawnHalf(target, posMesh, posMats, nextDepth, maxDepth, normalizedWorldNormal);
            SpawnHalf(target, negMesh, negMats, nextDepth, maxDepth, -normalizedWorldNormal);

            UnityEngine.Object.Destroy(target);
            return true;
        }

        private static VertexData MakeVertex(int idx, Vector3[] verts, Vector3[] normals, Vector2[] uvs, bool hasNormals, bool hasUvs)
        {
            return new VertexData
            {
                Position = verts[idx],
                Normal = hasNormals ? normals[idx] : Vector3.up,
                Uv = hasUvs ? uvs[idx] : Vector2.zero
            };
        }

        private static void SplitTriangle(
            int submesh,
            VertexData v0, VertexData v1, VertexData v2,
            float d0, float d1, float d2,
            bool s0, bool s1, bool s2,
            MeshBuilder posBuilder,
            MeshBuilder negBuilder,
            List<(Vector3 a, Vector3 b)> cutSegments)
        {
            VertexData solo, a, b;
            float dSolo, dA, dB;
            bool soloIsPos;

            // Cyclic shifts preserve triangle winding.
            if (s0 != s1 && s0 != s2)
            {
                solo = v0; a = v1; b = v2;
                dSolo = d0; dA = d1; dB = d2;
                soloIsPos = s0;
            }
            else if (s1 != s0 && s1 != s2)
            {
                solo = v1; a = v2; b = v0;
                dSolo = d1; dA = d2; dB = d0;
                soloIsPos = s1;
            }
            else
            {
                solo = v2; a = v0; b = v1;
                dSolo = d2; dA = d0; dB = d1;
                soloIsPos = s2;
            }

            float tA = Mathf.Clamp01(dSolo / (dSolo - dA));
            float tB = Mathf.Clamp01(dSolo / (dSolo - dB));

            VertexData iA = LerpVertex(solo, a, tA);
            VertexData iB = LerpVertex(solo, b, tB);

            MeshBuilder soloSide = soloIsPos ? posBuilder : negBuilder;
            MeshBuilder pairSide = soloIsPos ? negBuilder : posBuilder;

            soloSide.AddTriangle(submesh, solo, iA, iB);
            pairSide.AddTriangle(submesh, iA, a, b);
            pairSide.AddTriangle(submesh, iA, b, iB);

            if ((iA.Position - iB.Position).sqrMagnitude > 1e-8f)
            {
                cutSegments.Add((iA.Position, iB.Position));
            }
        }

        private static VertexData LerpVertex(VertexData from, VertexData to, float t)
        {
            return new VertexData
            {
                Position = Vector3.Lerp(from.Position, to.Position, t),
                Normal = Vector3.Slerp(from.Normal, to.Normal, t).normalized,
                Uv = Vector2.Lerp(from.Uv, to.Uv, t)
            };
        }

        private static bool HasAnyTriangles(MeshBuilder builder)
        {
            for (int i = 0; i < builder.Submeshes.Count; i++)
            {
                if (builder.Submeshes[i].Count >= 3) return true;
            }
            return false;
        }

        private static void BuildCap(MeshBuilder builder, int capSubmesh, List<(Vector3 a, Vector3 b)> segments, Vector3 capNormal)
        {
            if (segments.Count == 0) return;

            Vector3 center = Vector3.zero;
            for (int i = 0; i < segments.Count; i++)
            {
                center += segments[i].a + segments[i].b;
            }
            center /= (segments.Count * 2f);

            var cVert = new VertexData { Position = center, Normal = capNormal, Uv = new Vector2(0.5f, 0.5f) };

            for (int i = 0; i < segments.Count; i++)
            {
                Vector3 p1 = segments[i].a;
                Vector3 p2 = segments[i].b;

                Vector3 cross = Vector3.Cross(p1 - center, p2 - center);
                if (cross.sqrMagnitude < 1e-10f) continue;

                if (Vector3.Dot(cross, capNormal) < 0f)
                {
                    (p1, p2) = (p2, p1);
                }

                var v1 = new VertexData { Position = p1, Normal = capNormal, Uv = new Vector2(0f, 0f) };
                var v2 = new VertexData { Position = p2, Normal = capNormal, Uv = new Vector2(1f, 0f) };
                builder.AddTriangle(capSubmesh, cVert, v1, v2);
            }
        }

        private static Material[] BuildMaterialsForBuilder(MeshBuilder builder, Material[] origMaterials, Material capMaterial, int capSubmeshIndex)
        {
            var mats = new List<Material>();
            for (int i = 0; i < builder.Submeshes.Count; i++)
            {
                if (builder.Submeshes[i].Count < 3) continue;
                if (i == capSubmeshIndex)
                {
                    mats.Add(capMaterial);
                }
                else if (i < origMaterials.Length && origMaterials[i] != null)
                {
                    mats.Add(origMaterials[i]);
                }
                else
                {
                    mats.Add(capMaterial);
                }
            }
            return mats.ToArray();
        }

        private static void SpawnHalf(
            GameObject original,
            Mesh mesh,
            Material[] materials,
            int sliceDepth,
            int maxSliceDepth,
            Vector3 pushDirection)
        {
            var half = new GameObject(mesh.name);
            half.layer = original.layer;
            half.transform.SetPositionAndRotation(original.transform.position, original.transform.rotation);
            half.transform.localScale = original.transform.localScale;
            half.transform.position += pushDirection * 0.04f;

            var mf = half.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = half.AddComponent<MeshRenderer>();
            mr.sharedMaterials = materials;

            try
            {
                var mc = half.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = true;
            }
            catch
            {
                var bc = half.AddComponent<BoxCollider>();
                bc.center = mesh.bounds.center;
                bc.size = Vector3.Max(mesh.bounds.size, Vector3.one * 0.05f);
            }

            var rb = half.AddComponent<Rigidbody>();
            rb.mass = Mathf.Clamp(mesh.bounds.size.x * mesh.bounds.size.y * mesh.bounds.size.z * 2f, 0.5f, 30f);
            rb.isKinematic = false;
            rb.AddForce(pushDirection * 2.4f + Vector3.up * 1.4f, ForceMode.Impulse);
            rb.AddTorque(UnityEngine.Random.onUnitSphere * 1.6f, ForceMode.Impulse);

            var sliceable = half.AddComponent<SliceableObject>();
            sliceable.sliceDepth = sliceDepth;
            sliceable.maxSliceDepth = maxSliceDepth;
        }
    }
}
