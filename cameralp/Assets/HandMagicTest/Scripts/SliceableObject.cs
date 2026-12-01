using System.Collections.Generic;
using UnityEngine;

namespace HandMagicTest
{
    public class SliceableObject : MonoBehaviour
    {
        private static readonly HashSet<SliceableObject> s_ActiveInstances = new HashSet<SliceableObject>();
        public static IReadOnlyCollection<SliceableObject> ActiveInstances => s_ActiveInstances;

        public int sliceDepth = 0;
        public int maxSliceDepth = 4;

        private Mesh _ownedProceduralMesh;

        public Rigidbody CachedRigidbody { get; private set; }
        public Renderer CachedRenderer { get; private set; }

        public bool CanSlice => sliceDepth < maxSliceDepth;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry()
        {
            s_ActiveInstances.Clear();
        }

        private void Awake()
        {
            RefreshCachedComponents();
        }

        private void OnEnable()
        {
            RefreshCachedComponents();
            s_ActiveInstances.Add(this);
        }

        private void OnDisable()
        {
            s_ActiveInstances.Remove(this);
        }

        private void OnDestroy()
        {
            s_ActiveInstances.Remove(this);
            if (_ownedProceduralMesh != null)
            {
                Destroy(_ownedProceduralMesh);
                _ownedProceduralMesh = null;
            }
        }

        public void RefreshCachedComponents()
        {
            CachedRenderer = GetComponent<Renderer>();
            CachedRigidbody = GetComponent<Rigidbody>();
        }

        public void SetOwnedProceduralMesh(Mesh mesh)
        {
            _ownedProceduralMesh = mesh;
        }

        public bool IntersectsPlane(Plane worldPlane)
        {
            Bounds bounds;
            Renderer rend = CachedRenderer != null ? CachedRenderer : GetComponent<Renderer>();
            if (rend != null)
            {
                bounds = rend.bounds;
            }
            else if (TryGetComponent(out Collider col))
            {
                bounds = col.bounds;
            }
            else
            {
                return false;
            }

            Vector3 c = bounds.center;
            Vector3 e = bounds.extents;

            bool hasPositive = false;
            bool hasNegative = false;

            for (int ix = -1; ix <= 1; ix += 2)
            {
                for (int iy = -1; iy <= 1; iy += 2)
                {
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        Vector3 corner = new Vector3(c.x + ix * e.x, c.y + iy * e.y, c.z + iz * e.z);
                        float dist = worldPlane.GetDistanceToPoint(corner);
                        if (dist >= 0f) hasPositive = true;
                        if (dist <= 0f) hasNegative = true;
                        if (hasPositive && hasNegative) return true;
                    }
                }
            }

            return false;
        }
    }
}
