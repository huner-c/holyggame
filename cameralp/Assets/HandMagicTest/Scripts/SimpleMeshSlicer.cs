using System;
using System.Collections.Generic;
using UnityEngine;

namespace HandMagicTest
{
    public class DelayedSlideImpulse : MonoBehaviour
    {
        private Rigidbody _rb;
        private float _remaining;
        private Vector3 _slideDir;
        private Vector3 _outwardNormal;
        private float _slideSpeed;
        private float _torqueStrength;

        public void Initialize(
            Rigidbody rb,
            float delaySeconds,
            Vector3 slideDir,
            Vector3 outwardNormal,
            float slideSpeed,
            float torqueStrength)
        {
            _rb = rb;
            _remaining = Mathf.Max(0f, delaySeconds);
            _slideDir = slideDir.sqrMagnitude > 1e-5f ? slideDir.normalized : Vector3.right;
            _outwardNormal = outwardNormal.sqrMagnitude > 1e-5f ? outwardNormal.normalized : Vector3.up;
            _slideSpeed = slideSpeed;
            _torqueStrength = torqueStrength;
        }

        private void Update()
        {
            _remaining -= Time.unscaledDeltaTime;
            if (_remaining > 0f) return;

            if (_rb != null)
            {
                _rb.isKinematic = false;
                transform.position += _outwardNormal * 0.025f;
                Vector3 velocity = _slideDir * _slideSpeed + _outwardNormal * 0.35f;
                _rb.AddForce(velocity, ForceMode.VelocityChange);

                Vector3 torqueAxis = Vector3.Cross(_outwardNormal, _slideDir);
                if (torqueAxis.sqrMagnitude < 1e-4f) torqueAxis = Vector3.right;
                _rb.AddTorque(torqueAxis.normalized * _torqueStrength, ForceMode.VelocityChange);
            }

            Destroy(this);
        }
    }

    public static class SimpleMeshSlicer
    {
        private static PhysicsMaterial _lowFrictionMaterial;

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

        public static bool Slice(
            GameObject target,
            Vector3 worldPlanePoint,
            Vector3 worldPlaneNormal,
            Material cutCapMaterial,
            Vector3 worldSlashDir = default)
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

            Rigidbody origRb = target.GetComponent<Rigidbody>();
            bool wasKinematic = origRb != null && origRb.isKinematic;
            bool isFloating = target.TryGetComponent<FloatingTarget>(out _);
            bool keepBottomAnchored = wasKinematic && !isFloating;

            Vector3 posWorldCenter = target.transform.TransformPoint(posMesh.bounds.center);
            Vector3 negWorldCenter = target.transform.TransformPoint(negMesh.bounds.center);
            bool posIsTop = posWorldCenter.y >= negWorldCenter.y;

            Vector3 normalizedWorldNormal = worldPlaneNormal.normalized;
            Vector3 slideDir = ComputePlaneSlideDirection(normalizedWorldNormal, worldSlashDir);

            SpawnHalf(
                target,
                posMesh,
                posMats,
                nextDepth,
                maxDepth,
                normalizedWorldNormal,
                slideDir,
                keepBottomAnchored,
                posIsTop);

            SpawnHalf(
                target,
                negMesh,
                negMats,
                nextDepth,
                maxDepth,
                -normalizedWorldNormal,
                slideDir,
                keepBottomAnchored,
                !posIsTop);

            UnityEngine.Object.Destroy(target);
            return true;
        }

        private static Vector3 ComputePlaneSlideDirection(Vector3 planeNormal, Vector3 worldSlashDir)
        {
            Vector3 slashProj = worldSlashDir.sqrMagnitude > 1e-5f
                ? Vector3.ProjectOnPlane(worldSlashDir, planeNormal)
                : Vector3.zero;
            Vector3 downProj = Vector3.ProjectOnPlane(Vector3.down, planeNormal);

            Vector3 combined = Vector3.zero;
            if (slashProj.sqrMagnitude > 1e-5f) combined += slashProj.normalized * 0.75f;
            if (downProj.sqrMagnitude > 1e-5f) combined += downProj.normalized * 0.25f;
            if (combined.sqrMagnitude < 1e-5f) combined = Vector3.ProjectOnPlane(Vector3.right, planeNormal);
            if (combined.sqrMagnitude < 1e-5f) combined = Vector3.forward;

            return combined.normalized;
        }

        private static PhysicsMaterial GetLowFrictionMaterial()
        {
            if (_lowFrictionMaterial == null)
            {
                _lowFrictionMaterial = new PhysicsMaterial("SliceLowFriction")
                {
                    dynamicFriction = 0.08f,
                    staticFriction = 0.08f,
                    bounciness = 0.05f,
                    frictionCombine = PhysicsMaterialCombine.Minimum
                };
            }
            return _lowFrictionMaterial;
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

            Vector3 n = capNormal.sqrMagnitude > 1e-6f ? capNormal.normalized : Vector3.up;
            Vector3 refAxis = Mathf.Abs(Vector3.Dot(n, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 tangent = Vector3.Cross(refAxis, n).normalized;
            Vector3 bitangent = Vector3.Cross(n, tangent).normalized;

            float minU = 0f, maxU = 0f, minV = 0f, maxV = 0f;
            for (int i = 0; i < segments.Count; i++)
            {
                Vector3 da = segments[i].a - center;
                float ua = Vector3.Dot(da, tangent);
                float va = Vector3.Dot(da, bitangent);
                if (ua < minU) minU = ua;
                if (ua > maxU) maxU = ua;
                if (va < minV) minV = va;
                if (va > maxV) maxV = va;

                Vector3 db = segments[i].b - center;
                float ub = Vector3.Dot(db, tangent);
                float vb = Vector3.Dot(db, bitangent);
                if (ub < minU) minU = ub;
                if (ub > maxU) maxU = ub;
                if (vb < minV) minV = vb;
                if (vb > maxV) maxV = vb;
            }

            float uvScale = Mathf.Max(maxU - minU, maxV - minV, 1e-4f);
            Vector2 centerUv = ProjectPlanarUv(center, center, tangent, bitangent, minU, minV, uvScale);
            var cVert = new VertexData { Position = center, Normal = n, Uv = centerUv };

            for (int i = 0; i < segments.Count; i++)
            {
                Vector3 p1 = segments[i].a;
                Vector3 p2 = segments[i].b;

                Vector3 cross = Vector3.Cross(p1 - center, p2 - center);
                if (cross.sqrMagnitude < 1e-10f) continue;

                if (Vector3.Dot(cross, n) < 0f)
                {
                    (p1, p2) = (p2, p1);
                }

                var v1 = new VertexData { Position = p1, Normal = n, Uv = ProjectPlanarUv(p1, center, tangent, bitangent, minU, minV, uvScale) };
                var v2 = new VertexData { Position = p2, Normal = n, Uv = ProjectPlanarUv(p2, center, tangent, bitangent, minU, minV, uvScale) };
                builder.AddTriangle(capSubmesh, cVert, v1, v2);
            }
        }

        private static Vector2 ProjectPlanarUv(
            Vector3 point,
            Vector3 center,
            Vector3 tangent,
            Vector3 bitangent,
            float minU,
            float minV,
            float uvScale)
        {
            Vector3 delta = point - center;
            float u = (Vector3.Dot(delta, tangent) - minU) / uvScale;
            float v = (Vector3.Dot(delta, bitangent) - minV) / uvScale;
            return new Vector2(u, v);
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
            Vector3 outwardNormal,
            Vector3 slideDir,
            bool keepBottomAnchored,
            bool isTop)
        {
            var half = new GameObject(mesh.name);
            half.layer = original.layer;
            half.transform.SetPositionAndRotation(original.transform.position, original.transform.rotation);
            half.transform.localScale = original.transform.localScale;

            var mf = half.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = half.AddComponent<MeshRenderer>();
            mr.sharedMaterials = materials;

            PhysicsMaterial lowFriction = GetLowFrictionMaterial();
            try
            {
                var mc = half.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = true;
                mc.sharedMaterial = lowFriction;
            }
            catch
            {
                var bc = half.AddComponent<BoxCollider>();
                bc.center = mesh.bounds.center;
                bc.size = Vector3.Max(mesh.bounds.size, Vector3.one * 0.05f);
                bc.sharedMaterial = lowFriction;
            }

            var rb = half.AddComponent<Rigidbody>();
            rb.mass = Mathf.Clamp(mesh.bounds.size.x * mesh.bounds.size.y * mesh.bounds.size.z * 2f, 0.5f, 30f);

            if (keepBottomAnchored)
            {
                // Keep grounded bottom half stationary; delay top half release so it glides smoothly along the cut plane.
                rb.isKinematic = true;
                if (isTop)
                {
                    var delayed = half.AddComponent<DelayedSlideImpulse>();
                    delayed.Initialize(rb, 0.15f, slideDir, outwardNormal, 2.3f, 0.35f);
                }
            }
            else
            {
                half.transform.position += outwardNormal * 0.03f;
                rb.isKinematic = false;
                rb.AddForce(slideDir * 2.2f + outwardNormal * 1.4f + Vector3.up * 0.8f, ForceMode.VelocityChange);
                rb.AddTorque(UnityEngine.Random.onUnitSphere * 0.45f, ForceMode.VelocityChange);
            }

            var sliceable = half.AddComponent<SliceableObject>();
            sliceable.sliceDepth = sliceDepth;
            sliceable.maxSliceDepth = maxSliceDepth;
            sliceable.SetOwnedProceduralMesh(mesh);
            sliceable.RefreshCachedComponents();
        }
    }
}
