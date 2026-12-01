using System.Collections.Generic;
using UnityEngine;

namespace HandMagicTest
{
    public class FloatingTarget : MonoBehaviour
    {
        private Vector3 _origin;
        private float _phase;

        private void Start()
        {
            _origin = transform.position;
            _phase = Random.Range(0f, Mathf.PI * 2f);
        }

        private void Update()
        {
            float yOffset = Mathf.Sin(Time.time * 1.8f + _phase) * 0.25f;
            transform.position = _origin + new Vector3(0f, yOffset, 0f);
            transform.Rotate(Vector3.up, 25f * Time.deltaTime, Space.World);
        }
    }

    public class HandMagicArenaBuilder : MonoBehaviour
    {
        private Transform _targetsRoot;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (FindAnyObjectByType<HandMagicController>() != null)
            {
                return;
            }
            BuildArena();
        }

        public static void BuildArena()
        {
            Camera cam = Camera.main ?? FindAnyObjectByType<Camera>();
            if (cam != null)
            {
                cam.transform.position = new Vector3(0f, 3.3f, -10.5f);
                cam.transform.LookAt(new Vector3(0f, 2.2f, 0f));
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.16f, 0.28f, 0.45f);
            }

            var root = new GameObject("HandMagicRoot");
            var server = root.AddComponent<HandTrackingServer>();
            var builder = root.AddComponent<HandMagicArenaBuilder>();
            var controller = root.AddComponent<HandMagicController>();

            controller.Initialize(server, builder);
            builder.BuildOrResetTargets();
        }

        public void ResetArena()
        {
            var existing = new List<SliceableObject>(SliceableObject.ActiveInstances);
            for (int i = 0; i < existing.Count; i++)
            {
                if (existing[i] != null)
                {
                    Destroy(existing[i].gameObject);
                }
            }

            if (_targetsRoot != null)
            {
                Destroy(_targetsRoot.gameObject);
            }

            BuildOrResetTargets();
        }

        public void BuildOrResetTargets()
        {
            if (GameObject.Find("ArenaGround") == null)
            {
                GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "ArenaGround";
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(4.5f, 1f, 4.5f);
                ground.GetComponent<Renderer>().sharedMaterial =
                    HandMagicController.CreateUrpLitMaterial(new Color(0.28f, 0.56f, 0.30f), 0.15f);
            }

            _targetsRoot = new GameObject("SliceableTargets").transform;

            // Center glowing crystal monolith
            CreateTarget(
                "CrystalMonolith",
                PrimitiveType.Cube,
                new Vector3(0f, 2.2f, 0f),
                new Vector3(1.3f, 4.4f, 1.3f),
                new Color(0.20f, 0.72f, 0.96f),
                emission: 0.45f,
                floating: false);

            // Right mini stone tower + roof
            CreateTarget(
                "StoneTowerBody",
                PrimitiveType.Cylinder,
                new Vector3(4.2f, 1.9f, 1.6f),
                new Vector3(1.9f, 1.9f, 1.9f),
                new Color(0.72f, 0.70f, 0.65f),
                emission: 0f,
                floating: false);

            CreateTarget(
                "StoneTowerRoof",
                PrimitiveType.Cube,
                new Vector3(4.2f, 4.4f, 1.6f),
                new Vector3(1.6f, 1.2f, 1.6f),
                new Color(0.84f, 0.40f, 0.24f),
                emission: 0f,
                floating: false);

            // Left stylized grassy hill (inspired by the video)
            CreateTarget(
                "GrassyHill",
                PrimitiveType.Sphere,
                new Vector3(-4.3f, 0.8f, 2.0f),
                new Vector3(4.6f, 2.8f, 3.8f),
                new Color(0.32f, 0.68f, 0.30f),
                emission: 0f,
                floating: false);

            // 3 floating magic cubes
            CreateTarget(
                "FloatingCube_Amber",
                PrimitiveType.Cube,
                new Vector3(-2.1f, 4.7f, 1.4f),
                new Vector3(1.0f, 1.0f, 1.0f),
                new Color(0.98f, 0.65f, 0.18f),
                emission: 0.3f,
                floating: true);

            CreateTarget(
                "FloatingCube_Violet",
                PrimitiveType.Cube,
                new Vector3(0f, 5.6f, 2.0f),
                new Vector3(1.1f, 1.1f, 1.1f),
                new Color(0.76f, 0.38f, 0.96f),
                emission: 0.3f,
                floating: true);

            CreateTarget(
                "FloatingCube_Emerald",
                PrimitiveType.Cube,
                new Vector3(2.1f, 4.8f, 1.4f),
                new Vector3(1.0f, 1.0f, 1.0f),
                new Color(0.20f, 0.85f, 0.62f),
                emission: 0.3f,
                floating: true);
        }

        private void CreateTarget(
            string name,
            PrimitiveType primitive,
            Vector3 position,
            Vector3 scale,
            Color color,
            float emission,
            bool floating)
        {
            GameObject go = GameObject.CreatePrimitive(primitive);
            go.name = name;
            go.transform.SetParent(_targetsRoot, false);
            go.transform.position = position;
            go.transform.localScale = scale;

            go.GetComponent<Renderer>().sharedMaterial =
                HandMagicController.CreateUrpLitMaterial(color, 0.35f, emission);

            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;

            var sliceable = go.AddComponent<SliceableObject>();
            sliceable.sliceDepth = 0;
            sliceable.maxSliceDepth = 4;

            if (floating)
            {
                go.AddComponent<FloatingTarget>();
            }
        }
    }
}
