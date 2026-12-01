using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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
            float yOffset = Mathf.Sin(Time.time * 1.15f + _phase) * 0.18f;
            transform.position = _origin + new Vector3(0f, yOffset, 0f);
            transform.Rotate(Vector3.up, 14f * Time.deltaTime, Space.World);
        }
    }

    public class StructuralSupportWatcher : MonoBehaviour
    {
        private readonly List<GameObject> _supports = new List<GameObject>();
        private Rigidbody _rb;
        private int _minIntactSupports = 1;
        private Vector3 _collapseSlideDir = Vector3.down;

        public void Initialize(
            IReadOnlyList<GameObject> supports,
            Rigidbody rb,
            int minIntactSupports,
            Vector3 collapseSlideDir)
        {
            _supports.Clear();
            if (supports != null)
            {
                for (int i = 0; i < supports.Count; i++)
                {
                    if (supports[i] != null) _supports.Add(supports[i]);
                }
            }
            _rb = rb;
            _minIntactSupports = Mathf.Max(1, minIntactSupports);
            _collapseSlideDir = collapseSlideDir.sqrMagnitude > 1e-5f
                ? collapseSlideDir.normalized
                : Vector3.right;
        }

        private void Update()
        {
            if (_rb == null)
            {
                Destroy(this);
                return;
            }

            int intact = 0;
            for (int i = 0; i < _supports.Count; i++)
            {
                if (_supports[i] != null) intact++;
            }

            if (intact < _minIntactSupports)
            {
                _rb.isKinematic = false;
                _rb.WakeUp();
                _rb.AddForce(_collapseSlideDir * 1.5f + Vector3.down * 0.7f, ForceMode.VelocityChange);
                _rb.AddTorque(new Vector3(0.35f, 0.15f, -0.45f), ForceMode.VelocityChange);
                Destroy(this);
            }
        }
    }

    public class HandMagicArenaBuilder : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");

        private Transform _targetsRoot;
        private Transform _environmentRoot;

        private readonly List<Texture2D> _ownedTextures = new List<Texture2D>();
        private readonly List<Material> _ownedMaterials = new List<Material>();
        private VolumeProfile _ruinsPostProfile;
        private Material _skyboxMat;

        private Material _concreteMat;
        private Material _rustSteelMat;
        private Material _mossyStoneMat;
        private Material _asphaltMat;
        private Material _yorhaMonolithMat;
        private Material _mossFoliageMat;
        private Material _grassMat;
        private Material _puddleMat;
        private Material _lunarTearMat;
        private Material _distantTowerMat;
        private Material _ashParticleMat;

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
            var root = new GameObject("HandMagicRoot");
            var server = root.AddComponent<HandTrackingServer>();
            var builder = root.AddComponent<HandMagicArenaBuilder>();

            builder.EnsureRuinsAssets();
            builder.SetupCityRuinsAtmosphere();
            builder.BuildStaticEnvironment();
            builder.BuildOrResetTargets();

            // Add HandMagicController after camera 1.7m pose is configured so Awake captures initial yaw/pitch/pos.
            var controller = root.AddComponent<HandMagicController>();
            controller.Initialize(server, builder);
        }

        private void Awake()
        {
            EnsureRuinsAssets();
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                if (_ownedMaterials[i] != null) Destroy(_ownedMaterials[i]);
            }
            _ownedMaterials.Clear();

            for (int i = 0; i < _ownedTextures.Count; i++)
            {
                if (_ownedTextures[i] != null) Destroy(_ownedTextures[i]);
            }
            _ownedTextures.Clear();

            if (_ruinsPostProfile != null)
            {
                Destroy(_ruinsPostProfile);
                _ruinsPostProfile = null;
            }

            if (_skyboxMat != null)
            {
                if (RenderSettings.skybox == _skyboxMat)
                {
                    RenderSettings.skybox = null;
                }
                Destroy(_skyboxMat);
                _skyboxMat = null;
            }
        }

        private void EnsureRuinsAssets()
        {
            if (_concreteMat != null) return;

            Texture2D concreteTex = CreateConcreteTexture(256);
            Texture2D rustTex = CreateRustSteelTexture(256);
            Texture2D mossyTex = CreateMossyStoneTexture(256);
            Texture2D asphaltTex = CreateAsphaltTexture(256);
            CreateYorhaMonolithTextures(256, out Texture2D yorhaBaseTex, out Texture2D yorhaEmissiveTex);
            Texture2D ashTex = CreateSoftAshTexture(64);

            _concreteMat = CreateTexturedLitMaterial(Color.white, concreteTex, smoothness: 0.14f, metallic: 0.04f, tile: Vector2.one);
            _rustSteelMat = CreateTexturedLitMaterial(Color.white, rustTex, smoothness: 0.28f, metallic: 0.58f, tile: Vector2.one);
            _mossyStoneMat = CreateTexturedLitMaterial(Color.white, mossyTex, smoothness: 0.16f, metallic: 0.02f, tile: Vector2.one);
            _asphaltMat = CreateTexturedLitMaterial(Color.white, asphaltTex, smoothness: 0.14f, metallic: 0.02f, tile: new Vector2(10f, 10f));
            _yorhaMonolithMat = CreateTexturedLitMaterial(
                Color.white,
                yorhaBaseTex,
                smoothness: 0.42f,
                metallic: 0.24f,
                tile: Vector2.one,
                emissionColor: new Color(2.6f, 2.2f, 1.25f, 1f),
                emissionMap: yorhaEmissiveTex);

            _mossFoliageMat = CreateTexturedLitMaterial(
                new Color(0.24f, 0.30f, 0.20f, 1f),
                mossyTex,
                smoothness: 0.10f,
                metallic: 0f,
                tile: Vector2.one);

            _grassMat = TrackMat(HandMagicController.CreateUrpLitMaterial(new Color(0.35f, 0.40f, 0.28f), 0.12f));
            _distantTowerMat = TrackMat(HandMagicController.CreateUrpLitMaterial(new Color(0.42f, 0.41f, 0.38f), 0.10f));
            _lunarTearMat = TrackMat(HandMagicController.CreateUrpLitMaterial(new Color(0.96f, 0.98f, 0.94f), 0.35f, 2.2f));
            _puddleMat = CreatePuddleMaterial();
            _ashParticleMat = CreateAshParticleMaterial(ashTex);
        }

        private void SetupCityRuinsAtmosphere()
        {
            Camera cam = Camera.main ?? FindAnyObjectByType<Camera>();
            if (cam != null)
            {
                cam.transform.position = new Vector3(0f, 1.7f, -12.5f);
                cam.transform.LookAt(new Vector3(0f, 2.35f, 2f));
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 160f;
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.backgroundColor = new Color(0.71f, 0.69f, 0.63f);

                UniversalAdditionalCameraData camData = cam.TryGetComponent(out UniversalAdditionalCameraData existingData)
                    ? existingData
                    : cam.gameObject.AddComponent<UniversalAdditionalCameraData>();
                camData.renderPostProcessing = true;
            }

            Shader skyShader = Shader.Find("Skybox/Procedural");
            if (skyShader != null && _skyboxMat == null)
            {
                _skyboxMat = new Material(skyShader);
                if (_skyboxMat.HasProperty("_SkyTint")) _skyboxMat.SetColor("_SkyTint", new Color(0.76f, 0.74f, 0.68f));
                if (_skyboxMat.HasProperty("_GroundColor")) _skyboxMat.SetColor("_GroundColor", new Color(0.54f, 0.52f, 0.47f));
                if (_skyboxMat.HasProperty("_AtmosphereThickness")) _skyboxMat.SetFloat("_AtmosphereThickness", 0.85f);
                if (_skyboxMat.HasProperty("_SunSize")) _skyboxMat.SetFloat("_SunSize", 0.035f);
                if (_skyboxMat.HasProperty("_SunSizeConvergence")) _skyboxMat.SetFloat("_SunSizeConvergence", 6f);
                if (_skyboxMat.HasProperty("_Exposure")) _skyboxMat.SetFloat("_Exposure", 1.08f);
                RenderSettings.skybox = _skyboxMat;
            }

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.022f;
            RenderSettings.fogColor = new Color(0.70f, 0.68f, 0.62f);

            Light sun = null;
            Light[] lights = FindObjectsByType<Light>();
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i].type == LightType.Directional)
                {
                    sun = lights[i];
                    break;
                }
            }

            if (sun == null)
            {
                var sunGo = new GameObject("CityRuinsSun");
                sun = sunGo.AddComponent<Light>();
                sun.type = LightType.Directional;
            }

            sun.transform.rotation = Quaternion.Euler(21f, -38f, 0f);
            sun.color = new Color(1.0f, 0.91f, 0.76f);
            sun.intensity = 1.55f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.72f;

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.56f, 0.59f, 0.63f);
            RenderSettings.ambientEquatorColor = new Color(0.54f, 0.53f, 0.50f);
            RenderSettings.ambientGroundColor = new Color(0.32f, 0.31f, 0.29f);

            if (GameObject.Find("CityRuinsPostVolume") == null)
            {
                var volGo = new GameObject("CityRuinsPostVolume");
                volGo.transform.SetParent(transform, false);
                var vol = volGo.AddComponent<Volume>();
                vol.isGlobal = true;
                vol.priority = 10f;
                vol.weight = 1f;

                _ruinsPostProfile = ScriptableObject.CreateInstance<VolumeProfile>();
                Tonemapping tone = _ruinsPostProfile.Add<Tonemapping>(true);
                tone.mode.Override(TonemappingMode.ACES);

                ColorAdjustments colorAdj = _ruinsPostProfile.Add<ColorAdjustments>(true);
                colorAdj.saturation.Override(-24f);
                colorAdj.contrast.Override(12f);
                colorAdj.postExposure.Override(0.08f);
                colorAdj.colorFilter.Override(new Color(1.0f, 0.97f, 0.91f));

                WhiteBalance wb = _ruinsPostProfile.Add<WhiteBalance>(true);
                wb.temperature.Override(9f);

                Bloom bloom = _ruinsPostProfile.Add<Bloom>(true);
                bloom.intensity.Override(0.45f);
                bloom.threshold.Override(1.05f);
                bloom.scatter.Override(0.68f);
                bloom.tint.Override(new Color(1.0f, 0.95f, 0.84f));

                Vignette vignette = _ruinsPostProfile.Add<Vignette>(true);
                vignette.intensity.Override(0.24f);
                vignette.smoothness.Override(0.55f);
                vignette.color.Override(new Color(0.08f, 0.08f, 0.07f));

                vol.profile = _ruinsPostProfile;
            }

            if (GameObject.Find("CityRuinsAshParticles") == null)
            {
                CreateAshParticleField();
            }
        }

        private void CreateAshParticleField()
        {
            var go = new GameObject("CityRuinsAshParticles");
            go.transform.SetParent(transform, false);
            go.transform.position = new Vector3(0f, 5.5f, 2f);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.duration = 12f;
            main.loop = true;
            main.prewarm = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(6f, 11f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.15f, 0.55f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.07f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.95f, 0.93f, 0.88f, 0.45f),
                new Color(1.0f, 0.98f, 0.92f, 0.70f));
            main.gravityModifier = -0.008f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 320;

            var emission = ps.emission;
            emission.rateOverTime = 26f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(32f, 12f, 32f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.x = new ParticleSystem.MinMaxCurve(0.10f, 0.32f);
            vel.y = new ParticleSystem.MinMaxCurve(-0.08f, 0.14f);
            vel.z = new ParticleSystem.MinMaxCurve(-0.12f, 0.12f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.28f;
            noise.frequency = 0.25f;

            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.75f, 0.25f),
                    new GradientAlphaKey(0.75f, 0.75f),
                    new GradientAlphaKey(0f, 1f)
                });
            col.color = grad;

            var rend = go.GetComponent<ParticleSystemRenderer>();
            rend.sharedMaterial = _ashParticleMat;
            ps.Play();
        }

        private void BuildStaticEnvironment()
        {
            if (_environmentRoot != null) return;

            _environmentRoot = new GameObject("CityRuinsEnvironment").transform;
            _environmentRoot.SetParent(transform, false);

            GameObject existingPlane = GameObject.Find("ArenaGround");
            if (existingPlane == null)
            {
                GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "ArenaGround";
                ground.transform.SetParent(_environmentRoot, false);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(6.0f, 1f, 6.0f);
                ground.GetComponent<Renderer>().sharedMaterial = _asphaltMat;
            }
            else
            {
                existingPlane.transform.localScale = new Vector3(6.0f, 1f, 6.0f);
                existingPlane.GetComponent<Renderer>().sharedMaterial = _asphaltMat;
            }

            // Reflective shallow rain puddle
            GameObject puddle = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            puddle.name = "CityPuddle";
            puddle.transform.SetParent(_environmentRoot, false);
            Destroy(puddle.GetComponent<Collider>());
            puddle.transform.position = new Vector3(-0.8f, 0.018f, -5.2f);
            puddle.transform.localScale = new Vector3(6.2f, 0.005f, 4.4f);
            puddle.GetComponent<Renderer>().sharedMaterial = _puddleMat;

            // Grass tufts sprouting through cracks & around puddle
            Vector3[] grassPositions =
            {
                new Vector3(-3.9f, 0f, -4.1f),
                new Vector3(-3.4f, 0f, -6.5f),
                new Vector3(1.9f, 0f, -5.8f),
                new Vector3(2.4f, 0f, -3.2f),
                new Vector3(-6.2f, 0f, -0.5f),
                new Vector3(-4.8f, 0f, 3.2f),
                new Vector3(3.1f, 0f, 1.4f),
                new Vector3(5.6f, 0f, -1.6f),
                new Vector3(0.4f, 0f, 4.2f),
                new Vector3(-1.8f, 0f, -8.2f)
            };
            for (int i = 0; i < grassPositions.Length; i++)
            {
                CreateGrassTuft($"GrassTuft_{i}", grassPositions[i]);
            }

            // Lunar Tear glowing white flowers near puddle & mossy tower base
            Vector3[] lunarPositions =
            {
                new Vector3(-3.5f, 0f, -4.8f),
                new Vector3(-3.2f, 0f, -4.4f),
                new Vector3(2.1f, 0f, -5.3f),
                new Vector3(-5.0f, 0f, 0.1f),
                new Vector3(-4.5f, 0f, -0.4f)
            };
            for (int i = 0; i < lunarPositions.Length; i++)
            {
                CreateLunarTear($"LunarTear_{i}", lunarPositions[i]);
            }

            // Distant background ruined skyscraper silhouettes dissolving in fog
            CreateDistantSilhouette("DistantRuin_0", new Vector3(-18f, 11f, 28f), new Vector3(6.5f, 22f, 6.5f), 4f);
            CreateDistantSilhouette("DistantRuin_1", new Vector3(-8f, 14f, 34f), new Vector3(7.5f, 28f, 7.0f), -6f);
            CreateDistantSilhouette("DistantRuin_2", new Vector3(3f, 9.5f, 38f), new Vector3(8.0f, 19f, 6.0f), 8f);
            CreateDistantSilhouette("DistantRuin_3", new Vector3(15f, 13f, 31f), new Vector3(6.5f, 26f, 6.5f), -3f);
            CreateDistantSilhouette("DistantRuin_4", new Vector3(-25f, 8.5f, 22f), new Vector3(5.5f, 17f, 5.5f), 11f);
            CreateDistantSilhouette("DistantRuin_5", new Vector3(23f, 10.5f, 25f), new Vector3(6.0f, 21f, 6.0f), -9f);
        }

        private void CreateGrassTuft(string tuftName, Vector3 basePos)
        {
            var root = new GameObject(tuftName).transform;
            root.SetParent(_environmentRoot, false);
            root.position = basePos;

            for (int i = 0; i < 4; i++)
            {
                GameObject blade = GameObject.CreatePrimitive(PrimitiveType.Cube);
                blade.name = $"Blade_{i}";
                blade.transform.SetParent(root, false);
                Destroy(blade.GetComponent<Collider>());
                float angle = i * 82f + (basePos.x * 19f);
                blade.transform.localPosition = new Vector3(Mathf.Cos(angle) * 0.12f, 0.15f, Mathf.Sin(angle) * 0.12f);
                blade.transform.localRotation = Quaternion.Euler(Random.Range(-18f, 18f), angle, Random.Range(-22f, 22f));
                blade.transform.localScale = new Vector3(0.06f, 0.34f, 0.025f);
                blade.GetComponent<Renderer>().sharedMaterial = _grassMat;
            }
        }

        private void CreateLunarTear(string flowerName, Vector3 basePos)
        {
            var root = new GameObject(flowerName).transform;
            root.SetParent(_environmentRoot, false);
            root.position = basePos;

            GameObject stem = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            stem.name = "Stem";
            stem.transform.SetParent(root, false);
            Destroy(stem.GetComponent<Collider>());
            stem.transform.localPosition = new Vector3(0f, 0.20f, 0f);
            stem.transform.localScale = new Vector3(0.022f, 0.20f, 0.022f);
            stem.GetComponent<Renderer>().sharedMaterial = _grassMat;

            for (int p = 0; p < 5; p++)
            {
                GameObject petal = GameObject.CreatePrimitive(PrimitiveType.Quad);
                petal.name = $"Petal_{p}";
                petal.transform.SetParent(root, false);
                Destroy(petal.GetComponent<Collider>());
                float yaw = p * 72f;
                petal.transform.localPosition = new Vector3(0f, 0.40f, 0f);
                petal.transform.localRotation = Quaternion.Euler(58f, yaw, 0f);
                petal.transform.localScale = new Vector3(0.11f, 0.16f, 0.11f);
                petal.GetComponent<Renderer>().sharedMaterial = _lunarTearMat;
            }
        }

        private void CreateDistantSilhouette(string name, Vector3 pos, Vector3 scale, float zTilt)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(_environmentRoot, false);
            Destroy(go.GetComponent<Collider>());
            go.transform.position = pos;
            go.transform.rotation = Quaternion.Euler(0f, 0f, zTilt);
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = _distantTowerMat;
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
            EnsureRuinsAssets();
            BuildStaticEnvironment();

            _targetsRoot = new GameObject("SliceableCityRuins").transform;

            BuildRuinedHighwayViaduct();
            BuildMossySkyscraperSkeleton();
            BuildMonumentalMachineRelic();
            BuildYorhaObsidianMonoliths();
        }

        private void BuildRuinedHighwayViaduct()
        {
            var pillars = new List<GameObject>(3);
            pillars.Add(CreateSliceablePart(
                "ViaductPillar_0",
                PrimitiveType.Cube,
                new Vector3(2.8f, 2.1f, 2.5f),
                Vector3.zero,
                new Vector3(1.1f, 4.2f, 1.1f),
                _mossyStoneMat,
                maxSliceDepth: 4));

            pillars.Add(CreateSliceablePart(
                "ViaductPillar_1",
                PrimitiveType.Cube,
                new Vector3(5.6f, 1.85f, 3.1f),
                Vector3.zero,
                new Vector3(1.1f, 3.7f, 1.1f),
                _concreteMat,
                maxSliceDepth: 4));

            pillars.Add(CreateSliceablePart(
                "ViaductPillar_2",
                PrimitiveType.Cube,
                new Vector3(8.3f, 1.55f, 3.7f),
                Vector3.zero,
                new Vector3(1.1f, 3.1f, 1.1f),
                _mossyStoneMat,
                maxSliceDepth: 4));

            Vector3 deckSlope = new Vector3(0.95f, -0.22f, 0.15f).normalized;
            Quaternion deckRot = Quaternion.Euler(2f, -12f, -10.5f);

            var deckParts = new List<GameObject>
            {
                CreateSliceablePart(
                    "ViaductDeckMain",
                    PrimitiveType.Cube,
                    new Vector3(5.5f, 4.15f, 3.1f),
                    deckRot.eulerAngles,
                    new Vector3(6.8f, 0.72f, 3.4f),
                    _concreteMat,
                    maxSliceDepth: 4),
                CreateSliceablePart(
                    "ViaductDeckOverhang",
                    PrimitiveType.Cube,
                    new Vector3(2.0f, 4.78f, 2.35f),
                    new Vector3(4f, -14f, -16f),
                    new Vector3(2.6f, 0.62f, 3.1f),
                    _mossyStoneMat,
                    maxSliceDepth: 4),
                CreateSliceablePart(
                    "ViaductCurb_Front",
                    PrimitiveType.Cube,
                    new Vector3(5.4f, 4.62f, 1.65f),
                    deckRot.eulerAngles,
                    new Vector3(6.6f, 0.45f, 0.38f),
                    _concreteMat,
                    maxSliceDepth: 3),
                CreateSliceablePart(
                    "ViaductCurb_Back",
                    PrimitiveType.Cube,
                    new Vector3(5.7f, 4.55f, 4.65f),
                    deckRot.eulerAngles,
                    new Vector3(6.4f, 0.45f, 0.38f),
                    _mossyStoneMat,
                    maxSliceDepth: 3)
            };

            // Protruding & dangling rusty steel rebar/girders
            for (int i = 0; i < 5; i++)
            {
                float zOff = -1.1f + i * 0.55f;
                deckParts.Add(CreateSliceablePart(
                    $"ViaductSteelGirder_{i}",
                    PrimitiveType.Cube,
                    new Vector3(0.45f + (i % 2) * 0.25f, 4.72f - i * 0.08f, 2.2f + zOff),
                    new Vector3(-6f + i * 3f, -12f, -24f - i * 4f),
                    new Vector3(2.4f, 0.14f, 0.16f),
                    _rustSteelMat,
                    maxSliceDepth: 3));
            }

            // Cut 2 of the 3 pillars -> upper viaduct deck & girders collapse!
            for (int i = 0; i < deckParts.Count; i++)
            {
                GameObject part = deckParts[i];
                if (part != null && part.TryGetComponent(out Rigidbody rb))
                {
                    var watcher = part.AddComponent<StructuralSupportWatcher>();
                    watcher.Initialize(pillars, rb, minIntactSupports: 2, collapseSlideDir: deckSlope);
                }
            }
        }

        private void BuildMossySkyscraperSkeleton()
        {
            // Vertical columns
            CreateSliceablePart("SkyscraperCol_FL", PrimitiveType.Cube, new Vector3(-7.6f, 3.6f, 1.4f), Vector3.zero, new Vector3(0.85f, 7.2f, 0.85f), _mossyStoneMat, 4);
            CreateSliceablePart("SkyscraperCol_FR", PrimitiveType.Cube, new Vector3(-4.2f, 3.1f, 1.4f), Vector3.zero, new Vector3(0.85f, 6.2f, 0.85f), _concreteMat, 4);
            CreateSliceablePart("SkyscraperCol_BL", PrimitiveType.Cube, new Vector3(-7.6f, 4.1f, 4.8f), Vector3.zero, new Vector3(0.85f, 8.2f, 0.85f), _concreteMat, 4);
            CreateSliceablePart("SkyscraperCol_BR", PrimitiveType.Cube, new Vector3(-4.2f, 2.7f, 4.8f), Vector3.zero, new Vector3(0.85f, 5.4f, 0.85f), _mossyStoneMat, 4);

            // Multi-story broken floor slabs
            CreateSliceablePart("SkyscraperFloor_1", PrimitiveType.Cube, new Vector3(-5.9f, 2.4f, 3.1f), new Vector3(0f, 0f, -2f), new Vector3(4.3f, 0.45f, 4.1f), _concreteMat, 4);
            CreateSliceablePart("SkyscraperFloor_2", PrimitiveType.Cube, new Vector3(-6.2f, 4.7f, 3.2f), new Vector3(2f, 0f, -6f), new Vector3(3.8f, 0.45f, 3.9f), _mossyStoneMat, 4);
            CreateSliceablePart("SkyscraperFloor_3", PrimitiveType.Cube, new Vector3(-6.8f, 6.7f, 3.9f), new Vector3(4f, 5f, -12f), new Vector3(2.8f, 0.42f, 2.6f), _concreteMat, 4);

            // Shattered wall panels
            CreateSliceablePart("SkyscraperWall_0", PrimitiveType.Cube, new Vector3(-7.6f, 1.4f, 3.1f), Vector3.zero, new Vector3(0.45f, 2.8f, 3.2f), _mossyStoneMat, 4);
            CreateSliceablePart("SkyscraperWall_1", PrimitiveType.Cube, new Vector3(-5.9f, 3.5f, 4.8f), new Vector3(0f, 0f, 4f), new Vector3(3.4f, 2.1f, 0.45f), _concreteMat, 4);
            CreateSliceablePart("SkyscraperWall_2", PrimitiveType.Cube, new Vector3(-4.2f, 1.3f, 3.1f), new Vector3(3f, 0f, 0f), new Vector3(0.45f, 2.4f, 2.6f), _concreteMat, 4);

            // Overgrown moss & ivy clusters draped over ledges and columns
            CreateSliceablePart("SkyscraperMoss_0", PrimitiveType.Sphere, new Vector3(-4.2f, 2.6f, 1.2f), Vector3.zero, new Vector3(1.3f, 0.9f, 1.1f), _mossFoliageMat, 3);
            CreateSliceablePart("SkyscraperMoss_1", PrimitiveType.Sphere, new Vector3(-5.7f, 2.68f, 1.3f), Vector3.zero, new Vector3(1.8f, 0.7f, 1.2f), _mossFoliageMat, 3);
            CreateSliceablePart("SkyscraperMoss_2", PrimitiveType.Sphere, new Vector3(-7.4f, 4.85f, 1.6f), Vector3.zero, new Vector3(1.4f, 1.1f, 1.3f), _mossFoliageMat, 3);
            CreateSliceablePart("SkyscraperMoss_3", PrimitiveType.Sphere, new Vector3(-4.5f, 0.75f, 1.35f), Vector3.zero, new Vector3(1.6f, 1.3f, 1.4f), _mossFoliageMat, 3);
        }

        private void BuildMonumentalMachineRelic()
        {
            Vector3 relicCenter = new Vector3(8.5f, 2.6f, 10.5f);
            Vector3 relicRot = new Vector3(14f, -28f, 24f);

            // Giant embedded rusted machine core cylinder
            CreateSliceablePart(
                "MachineRelicCore",
                PrimitiveType.Cylinder,
                relicCenter,
                relicRot,
                new Vector3(3.0f, 3.4f, 3.0f),
                _rustSteelMat,
                maxSliceDepth: 4);

            // Giant gear wheel hub + radial gear teeth
            Vector3 gearPos = new Vector3(7.4f, 3.9f, 9.6f);
            Quaternion gearRot = Quaternion.Euler(relicRot);
            CreateSliceablePart(
                "MachineGearHub",
                PrimitiveType.Cylinder,
                gearPos,
                (gearRot * Quaternion.Euler(90f, 0f, 0f)).eulerAngles,
                new Vector3(3.5f, 0.35f, 3.5f),
                _rustSteelMat,
                maxSliceDepth: 4);

            for (int i = 0; i < 8; i++)
            {
                float angle = i * 45f * Mathf.Deg2Rad;
                Vector3 localOffset = new Vector3(Mathf.Cos(angle) * 2.0f, Mathf.Sin(angle) * 2.0f, 0f);
                Vector3 toothPos = gearPos + gearRot * localOffset;
                Quaternion toothRot = gearRot * Quaternion.Euler(0f, 0f, i * 45f);
                CreateSliceablePart(
                    $"MachineGearTooth_{i}",
                    PrimitiveType.Cube,
                    toothPos,
                    toothRot.eulerAngles,
                    new Vector3(0.85f, 0.55f, 0.52f),
                    _rustSteelMat,
                    maxSliceDepth: 3);
            }

            // Broken rusted support struts
            CreateSliceablePart("MachineStrut_0", PrimitiveType.Cube, new Vector3(6.2f, 1.4f, 9.1f), new Vector3(10f, 15f, -35f), new Vector3(0.55f, 3.4f, 0.55f), _rustSteelMat, 3);
            CreateSliceablePart("MachineStrut_1", PrimitiveType.Cube, new Vector3(10.3f, 1.6f, 11.4f), new Vector3(-8f, -20f, 28f), new Vector3(0.55f, 3.8f, 0.55f), _rustSteelMat, 3);
        }

        private void BuildYorhaObsidianMonoliths()
        {
            CreateSliceablePart(
                "YorhaMonolith_Left",
                PrimitiveType.Cube,
                new Vector3(-2.1f, 2.35f, -2.4f),
                new Vector3(12f, 22f, -8f),
                new Vector3(0.92f, 1.55f, 0.92f),
                _yorhaMonolithMat,
                maxSliceDepth: 4,
                floating: true);

            CreateSliceablePart(
                "YorhaMonolith_Center",
                PrimitiveType.Cube,
                new Vector3(0.0f, 2.95f, -1.2f),
                new Vector3(-8f, 45f, 10f),
                new Vector3(1.05f, 1.95f, 1.05f),
                _yorhaMonolithMat,
                maxSliceDepth: 4,
                floating: true);

            CreateSliceablePart(
                "YorhaMonolith_Right",
                PrimitiveType.Cube,
                new Vector3(2.1f, 2.45f, -2.1f),
                new Vector3(10f, -30f, 12f),
                new Vector3(0.92f, 1.55f, 0.92f),
                _yorhaMonolithMat,
                maxSliceDepth: 4,
                floating: true);
        }

        private GameObject CreateSliceablePart(
            string partName,
            PrimitiveType primitive,
            Vector3 position,
            Vector3 eulerAngles,
            Vector3 scale,
            Material mat,
            int maxSliceDepth = 4,
            bool floating = false)
        {
            GameObject go = GameObject.CreatePrimitive(primitive);
            go.name = partName;
            go.transform.SetParent(_targetsRoot, false);
            go.transform.position = position;
            go.transform.eulerAngles = eulerAngles;
            go.transform.localScale = scale;

            go.GetComponent<Renderer>().sharedMaterial = mat;

            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;

            var sliceable = go.AddComponent<SliceableObject>();
            sliceable.sliceDepth = 0;
            sliceable.maxSliceDepth = maxSliceDepth;

            if (floating)
            {
                go.AddComponent<FloatingTarget>();
            }

            return go;
        }

        private Material CreateTexturedLitMaterial(
            Color tint,
            Texture2D baseMap,
            float smoothness,
            float metallic,
            Vector2 tile,
            Color? emissionColor = null,
            Texture2D emissionMap = null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = tint };
            if (mat.HasProperty(BaseColorId)) mat.SetColor(BaseColorId, tint);
            if (baseMap != null && mat.HasProperty(BaseMapId))
            {
                mat.SetTexture(BaseMapId, baseMap);
                mat.SetTextureScale(BaseMapId, tile);
            }
            if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, smoothness);
            if (mat.HasProperty(MetallicId)) mat.SetFloat(MetallicId, metallic);

            if (emissionColor.HasValue && mat.HasProperty(EmissionColorId))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor(EmissionColorId, emissionColor.Value);
                if (emissionMap != null && mat.HasProperty(EmissionMapId))
                {
                    mat.SetTexture(EmissionMapId, emissionMap);
                }
            }

            return TrackMat(mat);
        }

        private Material CreatePuddleMaterial()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            Color waterColor = new Color(0.22f, 0.24f, 0.23f, 0.82f);
            var mat = new Material(shader) { color = waterColor };
            if (mat.HasProperty(BaseColorId)) mat.SetColor(BaseColorId, waterColor);
            if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, 0.88f);
            if (mat.HasProperty(MetallicId)) mat.SetFloat(MetallicId, 0.28f);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            return TrackMat(mat);
        }

        private Material CreateAshParticleMaterial(Texture2D softTex)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = Color.white };
            if (mat.HasProperty(BaseColorId)) mat.SetColor(BaseColorId, Color.white);
            if (softTex != null && mat.HasProperty(BaseMapId)) mat.SetTexture(BaseMapId, softTex);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            return TrackMat(mat);
        }

        private Texture2D TrackTex(Texture2D tex)
        {
            _ownedTextures.Add(tex);
            return tex;
        }

        private Material TrackMat(Material mat)
        {
            _ownedMaterials.Add(mat);
            return mat;
        }

        private static float SampleFbm(float x, float y, float seed)
        {
            float n = 0f;
            float amp = 0.55f;
            float freq = 1f;
            for (int o = 0; o < 4; o++)
            {
                n += Mathf.PerlinNoise(x * freq + seed, y * freq + seed * 1.7f) * amp;
                freq *= 2.05f;
                amp *= 0.48f;
            }
            return Mathf.Clamp01(n);
        }

        private Texture2D CreateConcreteTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color32[] px = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float fbm = SampleFbm(u * 6f, v * 6f, 11.3f);
                    float fine = Mathf.PerlinNoise(u * 28f + 3.1f, v * 28f + 7.4f);
                    float grime = Mathf.Clamp01(Mathf.PerlinNoise(u * 3.5f + 2.0f, v * 1.1f + 9.0f) - 0.35f);

                    float crackWave = Mathf.Abs(Mathf.PerlinNoise(u * 12f + 1.5f, v * 12f + 5.2f) - 0.5f);
                    float crack = crackWave < 0.018f ? (1f - crackWave / 0.018f) * 0.45f : 0f;

                    bool seam = (y % 64) <= 1 || (x % 128) == 0;
                    float baseVal = 0.46f + fbm * 0.18f + (fine - 0.5f) * 0.08f - grime * 0.16f - crack - (seam ? 0.10f : 0f);
                    baseVal = Mathf.Clamp(baseVal, 0.14f, 0.78f);

                    byte r = (byte)Mathf.RoundToInt(baseVal * 248f);
                    byte g = (byte)Mathf.RoundToInt(baseVal * 244f);
                    byte b = (byte)Mathf.RoundToInt(baseVal * 232f);
                    px[y * size + x] = new Color32(r, g, b, 255);
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true, false);
            return TrackTex(tex);
        }

        private Texture2D CreateRustSteelTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color32[] px = new Color32[size * size];

            Color steelDark = new Color(0.18f, 0.19f, 0.21f);
            Color rustDeep = new Color(0.38f, 0.20f, 0.11f);
            Color rustOchre = new Color(0.49f, 0.30f, 0.16f);

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float rustMask = SampleFbm(u * 5.5f, v * 5.5f, 37.2f);
                    float grain = Mathf.PerlinNoise(u * 32f + 1.2f, v * 16f + 4.8f);

                    Color c = Color.Lerp(steelDark, rustDeep, Mathf.SmoothStep(0.38f, 0.68f, rustMask));
                    c = Color.Lerp(c, rustOchre, Mathf.SmoothStep(0.62f, 0.85f, rustMask));
                    c *= 0.82f + grain * 0.32f;

                    px[y * size + x] = (Color32)c;
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true, false);
            return TrackTex(tex);
        }

        private Texture2D CreateMossyStoneTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color32[] px = new Color32[size * size];

            Color stoneBase = new Color(0.45f, 0.44f, 0.40f);
            Color mossTone = new Color(0.24f, 0.31f, 0.19f);

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float stoneFbm = SampleFbm(u * 7f, v * 7f, 19.8f);
                    float mossNoise = SampleFbm(u * 4.5f, v * 4.5f, 64.1f);
                    float mossAmount = Mathf.SmoothStep(0.46f, 0.72f, mossNoise);

                    Color stone = stoneBase * (0.76f + stoneFbm * 0.42f);
                    Color c = Color.Lerp(stone, mossTone * (0.85f + stoneFbm * 0.30f), mossAmount);
                    px[y * size + x] = (Color32)c;
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true, false);
            return TrackTex(tex);
        }

        private Texture2D CreateAsphaltTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color32[] px = new Color32[size * size];

            Color asphaltDark = new Color(0.22f, 0.22f, 0.21f);
            Color dustBeige = new Color(0.42f, 0.40f, 0.35f);

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float dust = SampleFbm(u * 4f, v * 4f, 83.4f);
                    float grit = Mathf.PerlinNoise(u * 46f, v * 46f);
                    float crackBand = Mathf.Abs(Mathf.PerlinNoise(u * 10f + 4f, v * 10f + 8f) - 0.5f);
                    float crack = crackBand < 0.015f ? 0.55f : 1f;

                    Color c = Color.Lerp(asphaltDark, dustBeige, Mathf.SmoothStep(0.42f, 0.75f, dust));
                    c *= (0.84f + grit * 0.26f) * crack;
                    px[y * size + x] = (Color32)c;
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true, false);
            return TrackTex(tex);
        }

        private void CreateYorhaMonolithTextures(int size, out Texture2D baseTex, out Texture2D emissionTex)
        {
            baseTex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            emissionTex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };

            Color32[] basePx = new Color32[size * size];
            Color32[] emPx = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float grain = Mathf.PerlinNoise(u * 18f, v * 18f) * 0.03f;
                    byte bVal = (byte)Mathf.RoundToInt((0.055f + grain) * 255f);
                    basePx[y * size + x] = new Color32(bVal, bVal, (byte)(bVal + 4), 255);

                    bool border = x < 4 || x >= size - 4 || y < 4 || y >= size - 4;
                    bool innerLine = Mathf.Abs(u - 0.5f) < 0.012f && v > 0.14f && v < 0.86f;
                    bool crossBar = (Mathf.Abs(v - 0.22f) < 0.010f || Mathf.Abs(v - 0.78f) < 0.010f) && u > 0.16f && u < 0.84f;

                    emPx[y * size + x] = (border || innerLine || crossBar)
                        ? new Color32(255, 226, 148, 255)
                        : new Color32(0, 0, 0, 255);
                }
            }

            baseTex.SetPixels32(basePx);
            baseTex.Apply(true, false);
            emissionTex.SetPixels32(emPx);
            emissionTex.Apply(true, false);

            TrackTex(baseTex);
            TrackTex(emissionTex);
        }

        private Texture2D CreateSoftAshTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Color32[] px = new Color32[size * size];
            float half = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r2 = dx * dx + dy * dy;
                    float alpha = Mathf.Clamp01(Mathf.Exp(-r2 * 4.5f) * (1f - Mathf.Clamp01(r2)));
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false, false);
            return TrackTex(tex);
        }
    }
}
