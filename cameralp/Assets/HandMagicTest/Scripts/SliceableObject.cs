using UnityEngine;

namespace HandMagicTest
{
    public class SliceableObject : MonoBehaviour
    {
        public int sliceDepth = 0;
        public int maxSliceDepth = 4;

        public bool CanSlice => sliceDepth < maxSliceDepth;

        public bool IntersectsPlane(Plane worldPlane)
        {
            Bounds bounds;
            if (TryGetComponent(out Renderer rend))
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
