using UnityEngine;

namespace HandMagicTest
{
    public class OneEuroFilter
    {
        public float MinCutoff { get; private set; }
        public float Beta { get; private set; }
        public float DCutoff { get; private set; }
        public float Velocity => _initialized ? _prevDerivative : 0f;

        private bool _initialized;
        private float _prevValue;
        private float _prevDerivative;

        public OneEuroFilter(float minCutoff = 1.0f, float beta = 0.05f, float dCutoff = 1.0f)
        {
            UpdateParams(minCutoff, beta, dCutoff);
        }

        public void UpdateParams(float minCutoff, float beta, float dCutoff)
        {
            MinCutoff = Mathf.Max(0.0001f, minCutoff);
            Beta = Mathf.Max(0f, beta);
            DCutoff = Mathf.Max(0.0001f, dCutoff);
        }

        public void Reset()
        {
            _initialized = false;
            _prevValue = 0f;
            _prevDerivative = 0f;
        }

        public float Filter(float value, float dt)
        {
            if (!_initialized)
            {
                _initialized = true;
                _prevValue = value;
                _prevDerivative = 0f;
                return value;
            }

            dt = Mathf.Max(dt, 1e-4f);

            float dValue = (value - _prevValue) / dt;
            float edValue = Mathf.Lerp(_prevDerivative, dValue, Alpha(DCutoff, dt));
            float cutoff = MinCutoff + Beta * Mathf.Abs(edValue);
            float filtered = Mathf.Lerp(_prevValue, value, Alpha(cutoff, dt));

            _prevValue = filtered;
            _prevDerivative = edValue;
            return filtered;
        }

        private static float Alpha(float cutoff, float dt)
        {
            float tau = 1f / (2f * Mathf.PI * Mathf.Max(cutoff, 0.0001f));
            return 1f / (1f + tau / dt);
        }
    }

    public class OneEuroFilter2
    {
        private readonly OneEuroFilter _x;
        private readonly OneEuroFilter _y;

        public OneEuroFilter2(float minCutoff = 1.0f, float beta = 0.05f, float dCutoff = 1.0f)
        {
            _x = new OneEuroFilter(minCutoff, beta, dCutoff);
            _y = new OneEuroFilter(minCutoff, beta, dCutoff);
        }

        public void UpdateParams(float minCutoff, float beta, float dCutoff)
        {
            _x.UpdateParams(minCutoff, beta, dCutoff);
            _y.UpdateParams(minCutoff, beta, dCutoff);
        }

        public void Reset()
        {
            _x.Reset();
            _y.Reset();
        }

        public Vector2 Velocity => new Vector2(_x.Velocity, _y.Velocity);

        public Vector2 Filter(Vector2 value, float dt)
        {
            return new Vector2(_x.Filter(value.x, dt), _y.Filter(value.y, dt));
        }
    }

    public class OneEuroFilter3
    {
        private readonly OneEuroFilter _x;
        private readonly OneEuroFilter _y;
        private readonly OneEuroFilter _z;

        public OneEuroFilter3(float minCutoff = 1.0f, float beta = 0.05f, float dCutoff = 1.0f)
        {
            _x = new OneEuroFilter(minCutoff, beta, dCutoff);
            _y = new OneEuroFilter(minCutoff, beta, dCutoff);
            _z = new OneEuroFilter(minCutoff, beta, dCutoff);
        }

        public void UpdateParams(float minCutoff, float beta, float dCutoff)
        {
            _x.UpdateParams(minCutoff, beta, dCutoff);
            _y.UpdateParams(minCutoff, beta, dCutoff);
            _z.UpdateParams(minCutoff, beta, dCutoff);
        }

        public void Reset()
        {
            _x.Reset();
            _y.Reset();
            _z.Reset();
        }

        public Vector3 Velocity => new Vector3(_x.Velocity, _y.Velocity, _z.Velocity);

        public Vector3 Filter(Vector3 value, float dt)
        {
            return new Vector3(_x.Filter(value.x, dt), _y.Filter(value.y, dt), _z.Filter(value.z, dt));
        }
    }
}
