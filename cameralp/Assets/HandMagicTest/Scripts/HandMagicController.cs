using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace HandMagicTest
{
    public enum HandFlowState
    {
        None,
        HandDetected,
        PointReady,
        PinchDragging,
        ReleaseCut
    }

    public class HandMagicController : MonoBehaviour
    {
        private static readonly int[][] HandConnections =
        {
            new[] { 0, 1 }, new[] { 1, 2 }, new[] { 2, 3 }, new[] { 3, 4 },
            new[] { 0, 5 }, new[] { 5, 6 }, new[] { 6, 7 }, new[] { 7, 8 },
            new[] { 5, 9 }, new[] { 9, 10 }, new[] { 10, 11 }, new[] { 11, 12 },
            new[] { 9, 13 }, new[] { 13, 14 }, new[] { 14, 15 }, new[] { 15, 16 },
            new[] { 13, 17 }, new[] { 17, 18 }, new[] { 18, 19 }, new[] { 19, 20 },
            new[] { 0, 17 }
        };

        private static readonly Color CyanColor = new Color(0.22f, 0.74f, 0.97f);
        private static readonly Color GoldColor = new Color(0.98f, 0.80f, 0.08f);
        private static readonly Color PinchColor = new Color(1.00f, 0.94f, 0.55f);
        private static readonly Color FistColor = new Color(0.91f, 0.47f, 0.98f);
        private static readonly Color HdrBladeColor = new Color(3.6f, 2.7f, 0.9f, 1f);
        private static readonly Color HdrImpactFlashColor = new Color(5.2f, 4.6f, 2.8f, 1f);
        private static readonly Color HdrRuneColor = new Color(3.4f, 2.5f, 0.85f, 1f);
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        [Header("One-Euro Filter")]
        [SerializeField] private float jointMinCutoff = 1.5f;
        [SerializeField] private float jointBeta = 0.08f;
        [SerializeField] private float cursorMinCutoff = 1.2f;
        [SerializeField] private float cursorBeta = 0.15f;
        [SerializeField] private float dCutoff = 1.0f;

        [Header("Gesture Stability & Grace Window")]
        [SerializeField] private float handLostGraceSeconds = 0.15f;
        [SerializeField] private float handFadeOutSeconds = 0.25f;
        [SerializeField] private int gestureDebounceFrames = 2;
        [SerializeField] private bool requirePointBeforePinch = false;

        [Header("Anime Slash Feel (Hit-Stop & VFX)")]
        [SerializeField] private float hitStopDuration = 0.06f;
        [SerializeField] private float hitStopTimeScale = 0.05f;
        [SerializeField] private float impactPostDuration = 0.24f;
        [SerializeField] private float impactVfxDuration = 0.18f;

        private HandTrackingServer _server;
        private HandMagicArenaBuilder _arenaBuilder;
        private Camera _cam;

        private Transform _handRoot;
        private readonly Transform[] _joints = new Transform[21];
        private readonly Renderer[] _jointRenderers = new Renderer[21];
        private readonly float[] _jointBaseScales = new float[21];
        private readonly Transform[] _bones = new Transform[21];
        private readonly Renderer[] _boneRenderers = new Renderer[21];
        private readonly float[] _boneLengths = new float[21];
        private readonly Vector3[] _smoothedJointWorld = new Vector3[21];
        private readonly OneEuroFilter3[] _jointFilters = new OneEuroFilter3[21];
        private OneEuroFilter2 _pinchVpFilter;
        private OneEuroFilter2 _palmVpFilter;

        private Transform _fingerSpark;
        private LineRenderer _slashLine;
        private Material _handJointMat;
        private Material _handBoneMat;
        private Material _cutCapMaterial;
        private Material _particleMaterial;
        private Material _slashAimMat;
        private Material _fingerSparkMat;
        private Material _impactSlashLineMat;
        private Material _impactRuneMat;
        private MaterialPropertyBlock _vfxMpb;
        private Texture2D _runeTexture;
        private Texture2D _sparkTexture;
        private Volume _impactVolume;
        private VolumeProfile _impactProfile;

        private Color _currentHandColor = CyanColor;

        private bool _hasValidPose;
        private float _lostTimer;
        private float _handVisibility;

        private HandPacket _lastProcessedPacket;
        private string _confirmedGesture = "NONE";
        private string _candidateGesture = "NONE";
        private int _candidateCount;

        private HandFlowState _flowState = HandFlowState.None;
        private float _releaseFlashTimer;

        private bool _isPinchDragging;
        private Vector2 _dragStartVp;
        private Vector2 _dragCurrentVp;
        private string _prevGesture = "NONE";
        private float _lastFistTime = -10f;

        private bool _isMouseDragging;
        private Vector2 _mouseStartVp;

        private bool _hitStopActive;
        private float _hitStopRemaining;
        private float _impactPostRemaining;
        private float _shakeTimer;
        private Vector3 _camBaseLocalPos;
        private int _sliceCount;
        private string _lastStatusText = "NONE";
        private float _phoneFps;

        private readonly List<ImpactSlashVfx> _activeImpactVfx = new List<ImpactSlashVfx>();
        private readonly List<SliceableObject> _sliceCandidateBuffer = new List<SliceableObject>(32);

        private class ImpactSlashVfx
        {
            public LineRenderer SlashLine;
            public GameObject RuneQuad;
            public Renderer RuneRenderer;
            public float Elapsed;
            public float Duration;
        }

        public void Initialize(HandTrackingServer server, HandMagicArenaBuilder arenaBuilder)
        {
            _server = server;
            _arenaBuilder = arenaBuilder;
        }

        private void Awake()
        {
            Application.runInBackground = true;

            if (_server == null) _server = GetComponent<HandTrackingServer>() ?? FindAnyObjectByType<HandTrackingServer>();
            if (_arenaBuilder == null) _arenaBuilder = GetComponent<HandMagicArenaBuilder>() ?? FindAnyObjectByType<HandMagicArenaBuilder>();

            _cam = Camera.main;
            if (_cam == null)
            {
                _cam = FindAnyObjectByType<Camera>();
            }

            if (_cam != null)
            {
                _camBaseLocalPos = _cam.transform.position;
            }

            _cutCapMaterial = CreateUrpLitMaterial(new Color(1.0f, 0.55f, 0.18f), 0.35f, 1.8f);
            _runeTexture = CreateMagicRuneTexture();
            _sparkTexture = CreateSoftParticleTexture();
            _particleMaterial = CreateParticleAdditiveMaterial(_sparkTexture);
            _slashAimMat = CreateUrpAdditiveMaterial(HdrBladeColor);
            _fingerSparkMat = CreateUrpAdditiveMaterial(HdrBladeColor, _sparkTexture);
            _impactSlashLineMat = CreateUrpAdditiveMaterial(HdrImpactFlashColor);
            _impactRuneMat = CreateUrpAdditiveMaterial(HdrRuneColor, _runeTexture);
            _vfxMpb = new MaterialPropertyBlock();

            InitFilters();
            BuildVisualHand();
            BuildSlashEffects();
            BuildImpactPostVolume();
        }

        private void OnDisable()
        {
            RestoreTimeScale();
        }

        private void OnDestroy()
        {
            RestoreTimeScale();
            if (_handJointMat != null) Destroy(_handJointMat);
            if (_handBoneMat != null) Destroy(_handBoneMat);
            if (_cutCapMaterial != null) Destroy(_cutCapMaterial);
            if (_particleMaterial != null) Destroy(_particleMaterial);
            if (_slashAimMat != null) Destroy(_slashAimMat);
            if (_fingerSparkMat != null) Destroy(_fingerSparkMat);
            if (_impactSlashLineMat != null) Destroy(_impactSlashLineMat);
            if (_impactRuneMat != null) Destroy(_impactRuneMat);
            if (_impactProfile != null) Destroy(_impactProfile);
            if (_runeTexture != null) Destroy(_runeTexture);
            if (_sparkTexture != null) Destroy(_sparkTexture);
        }

        private void RestoreTimeScale()
        {
            if (_hitStopActive || !Mathf.Approximately(Time.timeScale, 1f))
            {
                Time.timeScale = 1f;
                _hitStopActive = false;
                _hitStopRemaining = 0f;
            }
        }

        private void InitFilters()
        {
            for (int i = 0; i < 21; i++)
            {
                _jointFilters[i] = new OneEuroFilter3(jointMinCutoff, jointBeta, dCutoff);
            }
            _pinchVpFilter = new OneEuroFilter2(cursorMinCutoff, cursorBeta, dCutoff);
            _palmVpFilter = new OneEuroFilter2(cursorMinCutoff, cursorBeta, dCutoff);
        }

        private void UpdateFilterParameters()
        {
            for (int i = 0; i < 21; i++)
            {
                _jointFilters[i].UpdateParams(jointMinCutoff, jointBeta, dCutoff);
            }
            _pinchVpFilter.UpdateParams(cursorMinCutoff, cursorBeta, dCutoff);
            _palmVpFilter.UpdateParams(cursorMinCutoff, cursorBeta, dCutoff);
        }

        private void ResetFilters()
        {
            for (int i = 0; i < 21; i++)
            {
                _jointFilters[i]?.Reset();
            }
            _pinchVpFilter?.Reset();
            _palmVpFilter?.Reset();
        }

        public static Material CreateUrpLitMaterial(Color baseColor, float smoothness = 0.4f, float emissionIntensity = 0f)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = baseColor };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (emissionIntensity > 0f && mat.HasProperty("_EmissionColor"))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", baseColor * emissionIntensity);
            }
            return mat;
        }

        public static Material CreateUrpUnlitMaterial(Color baseColor)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = baseColor };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            return mat;
        }

        private static Material CreateUrpAdditiveMaterial(Color hdrColor, Texture2D mainTex = null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = hdrColor };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", hdrColor);
            if (mainTex != null && mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", mainTex);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 2f); // Additive
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.One);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            return mat;
        }

        private static Material CreateParticleAdditiveMaterial(Texture2D softTex)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = Color.white };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (softTex != null && mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", softTex);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 2f);
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.One);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            return mat;
        }

        private static void ConfigureUrpTransparent(Material mat)
        {
            if (mat == null) return;
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.renderQueue = (int)RenderQueue.Transparent;
        }

        private void BuildImpactPostVolume()
        {
            var volGo = new GameObject("ImpactPostVolume");
            volGo.transform.SetParent(transform, false);

            _impactVolume = volGo.AddComponent<Volume>();
            _impactVolume.isGlobal = true;
            _impactVolume.priority = 50f;
            _impactVolume.weight = 0f;

            _impactProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            Bloom bloom = _impactProfile.Add<Bloom>(true);
            bloom.intensity.Override(3.2f);
            bloom.threshold.Override(0.65f);
            bloom.scatter.Override(0.72f);

            ChromaticAberration ca = _impactProfile.Add<ChromaticAberration>(true);
            ca.intensity.Override(0.65f);

            _impactVolume.profile = _impactProfile;
        }

        private void BuildVisualHand()
        {
            _handRoot = new GameObject("Virtual3DHand").transform;
            _handRoot.SetParent(transform, false);

            _handJointMat = CreateUrpLitMaterial(CyanColor, 0.7f, 1.6f);
            _handBoneMat = CreateUrpLitMaterial(CyanColor, 0.5f, 0.9f);
            ConfigureUrpTransparent(_handJointMat);
            ConfigureUrpTransparent(_handBoneMat);

            for (int i = 0; i < 21; i++)
            {
                GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = $"Joint_{i}";
                sphere.transform.SetParent(_handRoot, false);
                Destroy(sphere.GetComponent<Collider>());

                bool isTip = i == 4 || i == 8 || i == 12 || i == 16 || i == 20;
                float baseScale = isTip ? 0.085f : 0.062f;
                _jointBaseScales[i] = baseScale;
                sphere.transform.localScale = Vector3.one * baseScale;

                Renderer rend = sphere.GetComponent<Renderer>();
                rend.sharedMaterial = _handJointMat;

                _joints[i] = sphere.transform;
                _jointRenderers[i] = rend;
            }

            for (int i = 0; i < HandConnections.Length; i++)
            {
                GameObject cyl = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                cyl.name = $"Bone_{i}";
                cyl.transform.SetParent(_handRoot, false);
                Destroy(cyl.GetComponent<Collider>());

                Renderer rend = cyl.GetComponent<Renderer>();
                rend.sharedMaterial = _handBoneMat;

                _bones[i] = cyl.transform;
                _boneRenderers[i] = rend;
            }

            _fingerSpark = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
            _fingerSpark.name = "FingerSpark";
            _fingerSpark.SetParent(_handRoot, false);
            Destroy(_fingerSpark.GetComponent<Collider>());
            _fingerSpark.localScale = Vector3.one * 0.14f;
            _fingerSpark.GetComponent<Renderer>().sharedMaterial = _fingerSparkMat;
            _fingerSpark.gameObject.SetActive(false);

            _handRoot.gameObject.SetActive(false);
        }

        private void BuildSlashEffects()
        {
            var lineGo = new GameObject("SlashAimLine");
            lineGo.transform.SetParent(transform, false);

            _slashLine = lineGo.AddComponent<LineRenderer>();
            _slashLine.useWorldSpace = true;
            _slashLine.positionCount = 7;
            _slashLine.numCapVertices = 4;
            _slashLine.alignment = LineAlignment.View;
            _slashLine.sharedMaterial = _slashAimMat;
            _slashLine.widthCurve = CreateEnergyBladeWidthCurve();
            _slashLine.widthMultiplier = 0.095f;

            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1f, 0.78f, 0.25f), 0f),
                    new GradientColorKey(Color.white, 0.5f),
                    new GradientColorKey(new Color(1f, 0.78f, 0.25f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0.15f, 0f),
                    new GradientAlphaKey(1f, 0.25f),
                    new GradientAlphaKey(1f, 0.75f),
                    new GradientAlphaKey(0.15f, 1f)
                });
            _slashLine.colorGradient = grad;
            _slashLine.enabled = false;
        }

        private static AnimationCurve CreateEnergyBladeWidthCurve()
        {
            return new AnimationCurve(
                new Keyframe(0f, 0.08f),
                new Keyframe(0.18f, 0.78f),
                new Keyframe(0.5f, 1f),
                new Keyframe(0.82f, 0.78f),
                new Keyframe(1f, 0.08f));
        }

        private static Texture2D CreateMagicRuneTexture()
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float angle = Mathf.Atan2(dy, dx);

                    float outerRing = Mathf.Exp(-Mathf.Pow((r - 0.86f) / 0.032f, 2f));
                    float midRing = Mathf.Exp(-Mathf.Pow((r - 0.68f) / 0.022f, 2f)) * 0.85f;
                    float innerRing = Mathf.Exp(-Mathf.Pow((r - 0.44f) / 0.018f, 2f)) * 0.65f;

                    float radialBand = r > 0.68f && r < 0.86f ? 1f : 0f;
                    float runeTicks = Mathf.Pow(Mathf.Max(0f, Mathf.Cos(angle * 12f)), 14f) * radialBand;
                    float outerGlow = Mathf.Exp(-Mathf.Pow((r - 0.86f) / 0.09f, 2f)) * 0.35f;

                    float alpha = Mathf.Clamp01(outerRing + midRing + innerRing + runeTicks + outerGlow);
                    if (r > 0.98f) alpha = 0f;

                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private static Texture2D CreateSoftParticleTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r2 = dx * dx + dy * dy;
                    float alpha = Mathf.Clamp01(Mathf.Exp(-r2 * 4.2f) * (1f - Mathf.Clamp01(r2)));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private void Update()
        {
            if (_cam == null) _cam = Camera.main;

            float unscaledDt = Mathf.Max(Time.unscaledDeltaTime, 1e-4f);

            if (_hitStopActive)
            {
                _hitStopRemaining -= unscaledDt;
                if (_hitStopRemaining <= 0f)
                {
                    Time.timeScale = 1f;
                    _hitStopActive = false;
                }
            }

            if (_impactPostRemaining > 0f)
            {
                _impactPostRemaining = Mathf.Max(0f, _impactPostRemaining - unscaledDt);
                if (_impactVolume != null)
                {
                    float norm = _impactPostRemaining / Mathf.Max(0.01f, impactPostDuration);
                    _impactVolume.weight = norm * norm;
                }
            }
            else if (_impactVolume != null && _impactVolume.weight > 0f)
            {
                _impactVolume.weight = 0f;
            }

            if (_releaseFlashTimer > 0f)
            {
                _releaseFlashTimer = Mathf.Max(0f, _releaseFlashTimer - unscaledDt);
            }

            HandleKeyboardAndMouseFallback();
            UpdateHandFromServer(unscaledDt);
            UpdateCameraShake(unscaledDt);
            UpdateImpactVfx(unscaledDt);
        }

        private void HandleKeyboardAndMouseFallback()
        {
            if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
            {
                _sliceCount = 0;
                _arenaBuilder?.ResetArena();
            }

            if (_cam == null || Mouse.current == null) return;

            Vector2 mousePos = Mouse.current.position.ReadValue();
            Vector2 mouseVp = new Vector2(mousePos.x / Mathf.Max(1f, Screen.width), mousePos.y / Mathf.Max(1f, Screen.height));

            if (Mouse.current.leftButton.wasPressedThisFrame)
            {
                _isMouseDragging = true;
                _mouseStartVp = mouseVp;
            }
            else if (Mouse.current.leftButton.isPressed && _isMouseDragging)
            {
                UpdateLinePreview(_mouseStartVp, mouseVp);
            }
            else if (Mouse.current.leftButton.wasReleasedThisFrame && _isMouseDragging)
            {
                _isMouseDragging = false;
                if (!_isPinchDragging) _slashLine.enabled = false;

                if (Vector2.Distance(_mouseStartVp, mouseVp) > 0.06f)
                {
                    PerformSpatialSlash(_mouseStartVp, mouseVp);
                    _releaseFlashTimer = 0.35f;
                }
            }
        }

        private void UpdateHandFromServer(float unscaledDt)
        {
            if (_server == null || _cam == null) return;

            bool hasPacket = _server.TryGetLatest(out HandPacket pkt, out float ageSeconds);
            bool liveDetected = hasPacket && ageSeconds < 0.75f && pkt != null && pkt.detected && pkt.landmarks != null && pkt.landmarks.Length >= 63;

            if (!liveDetected)
            {
                _phoneFps = hasPacket && pkt != null ? pkt.fps : 0f;

                if (!_hasValidPose)
                {
                    _lastStatusText = hasPacket && ageSeconds < 2.0f ? "NONE" : "DISCONNECTED";
                    _handRoot.gameObject.SetActive(false);
                    _fingerSpark.gameObject.SetActive(false);
                    if (!_isMouseDragging) _slashLine.enabled = false;
                    _flowState = _releaseFlashTimer > 0f ? HandFlowState.ReleaseCut : HandFlowState.None;
                    return;
                }

                _lostTimer += unscaledDt;
                if (_lostTimer <= handLostGraceSeconds)
                {
                    // Grace window (<150ms): preserve pose and any active PINCH drag without triggering a false cut.
                    _handVisibility = 1f;
                    ApplyHandVisualState(_currentHandColor, 1f);
                    return;
                }

                // Grace window expired: cancel active drag without cutting and smoothly fade out the 3D hand.
                if (_isPinchDragging)
                {
                    _isPinchDragging = false;
                    if (!_isMouseDragging) _slashLine.enabled = false;
                }

                _fingerSpark.gameObject.SetActive(false);
                _confirmedGesture = "NONE";
                _candidateGesture = "NONE";
                _candidateCount = 0;
                _prevGesture = "NONE";
                _flowState = _releaseFlashTimer > 0f ? HandFlowState.ReleaseCut : HandFlowState.None;
                _lastStatusText = hasPacket && ageSeconds < 2.0f ? "NONE" : "DISCONNECTED";

                _handVisibility = Mathf.MoveTowards(
                    _handVisibility,
                    0f,
                    unscaledDt / Mathf.Max(0.05f, handFadeOutSeconds));
                ApplyHandVisualState(_currentHandColor, _handVisibility);

                if (_handVisibility <= 0.001f)
                {
                    _handRoot.gameObject.SetActive(false);
                    _hasValidPose = false;
                    ResetFilters();
                }
                return;
            }

            _lostTimer = 0f;
            _hasValidPose = true;
            _handRoot.gameObject.SetActive(true);
            _handVisibility = Mathf.MoveTowards(_handVisibility, 1f, unscaledDt * 12f);

            bool isNewPacket = !ReferenceEquals(pkt, _lastProcessedPacket);
            _lastProcessedPacket = pkt;

            _phoneFps = pkt.fps;
            string rawGesture = string.IsNullOrEmpty(pkt.gesture) ? "OPEN" : pkt.gesture;
            string gesture = ResolveDebouncedGesture(rawGesture, isNewPacket);
            _lastStatusText = gesture;

            UpdateFilterParameters();

            for (int i = 0; i < 21; i++)
            {
                float nx = pkt.landmarks[i * 3 + 0];
                float ny = pkt.landmarks[i * 3 + 1];
                float nz = pkt.landmarks[i * 3 + 2];

                float vpX = 0.5f + (nx - 0.5f) * 1.15f;
                float vpY = 0.5f + ((1f - ny) - 0.5f) * 1.15f;
                float depth = Mathf.Clamp(3.1f + nz * 3.0f, 1.8f, 4.5f);

                Vector3 targetWorld = _cam.ViewportToWorldPoint(new Vector3(vpX, vpY, depth));
                _smoothedJointWorld[i] = _jointFilters[i].Filter(targetWorld, unscaledDt);

                _joints[i].position = _smoothedJointWorld[i];
            }

            for (int i = 0; i < HandConnections.Length; i++)
            {
                Vector3 a = _smoothedJointWorld[HandConnections[i][0]];
                Vector3 b = _smoothedJointWorld[HandConnections[i][1]];
                Vector3 diff = b - a;
                float len = diff.magnitude;

                Transform bone = _bones[i];
                bone.position = (a + b) * 0.5f;
                if (len > 0.0001f)
                {
                    bone.up = diff / len;
                }
                _boneLengths[i] = len;
            }

            _currentHandColor = gesture switch
            {
                "POINT" => GoldColor,
                "PINCH" => PinchColor,
                "FIST" => FistColor,
                _ => CyanColor
            };
            ApplyHandVisualState(_currentHandColor, _handVisibility);

            Vector2 rawPinchVp = LandmarkToViewport(
                (pkt.landmarks[4 * 3] + pkt.landmarks[8 * 3]) * 0.5f,
                (pkt.landmarks[4 * 3 + 1] + pkt.landmarks[8 * 3 + 1]) * 0.5f);

            Vector2 rawPalmVp = LandmarkToViewport(pkt.landmarks[9 * 3], pkt.landmarks[9 * 3 + 1]);

            Vector2 pinchVp = _pinchVpFilter.Filter(rawPinchVp, unscaledDt);
            Vector2 palmVp = _palmVpFilter.Filter(rawPalmVp, unscaledDt);

            bool canPinch = !requirePointBeforePinch ||
                            _flowState == HandFlowState.PointReady ||
                            _flowState == HandFlowState.PinchDragging;

            if (gesture == "PINCH" && canPinch)
            {
                if (!_isPinchDragging)
                {
                    _isPinchDragging = true;
                    _dragStartVp = pinchVp;
                }
                _dragCurrentVp = pinchVp;
                _flowState = HandFlowState.PinchDragging;
                UpdateLinePreview(_dragStartVp, _dragCurrentVp);
            }
            else
            {
                if (_isPinchDragging)
                {
                    _isPinchDragging = false;
                    if (!_isMouseDragging) _slashLine.enabled = false;

                    if (Vector2.Distance(_dragStartVp, _dragCurrentVp) > 0.09f)
                    {
                        PerformSpatialSlash(_dragStartVp, _dragCurrentVp);
                        _releaseFlashTimer = 0.35f;
                        _flowState = HandFlowState.ReleaseCut;
                    }
                    else
                    {
                        _flowState = gesture == "POINT" ? HandFlowState.PointReady : HandFlowState.HandDetected;
                    }
                }
                else if (_releaseFlashTimer > 0f)
                {
                    _flowState = HandFlowState.ReleaseCut;
                }
                else if (gesture == "POINT")
                {
                    _flowState = HandFlowState.PointReady;
                }
                else
                {
                    _flowState = HandFlowState.HandDetected;
                }
            }

            _fingerSpark.gameObject.SetActive(gesture == "POINT" || _isPinchDragging);
            if (_fingerSpark.gameObject.activeSelf)
            {
                _fingerSpark.position = _isPinchDragging
                    ? (_smoothedJointWorld[4] + _smoothedJointWorld[8]) * 0.5f
                    : _smoothedJointWorld[8];

                float pulse = _isPinchDragging ? 0.16f : 0.13f + 0.03f * Mathf.Sin(Time.unscaledTime * 9f);
                _fingerSpark.localScale = Vector3.one * pulse;
            }

            if (gesture == "FIST")
            {
                _lastFistTime = Time.unscaledTime;
                ApplyGravityPull(palmVp);
            }
            else if (_prevGesture == "FIST" && gesture == "OPEN" && Time.unscaledTime - _lastFistTime < 1.2f)
            {
                ApplyOpenHandBlast(palmVp);
            }

            _prevGesture = gesture;
        }

        private string ResolveDebouncedGesture(string rawGesture, bool isNewPacket)
        {
            if (rawGesture == "PINCH")
            {
                _confirmedGesture = "PINCH";
                _candidateGesture = "PINCH";
                _candidateCount = 0;
                return _confirmedGesture;
            }

            if (_confirmedGesture == "PINCH")
            {
                // Live pinch release triggers cut immediately.
                _confirmedGesture = rawGesture;
                _candidateGesture = rawGesture;
                _candidateCount = 0;
                return _confirmedGesture;
            }

            if (_confirmedGesture == "NONE")
            {
                _confirmedGesture = rawGesture;
                _candidateGesture = rawGesture;
                _candidateCount = 0;
                return _confirmedGesture;
            }

            if (rawGesture == _confirmedGesture)
            {
                _candidateGesture = rawGesture;
                _candidateCount = 0;
                return _confirmedGesture;
            }

            if (isNewPacket)
            {
                if (rawGesture == _candidateGesture)
                {
                    _candidateCount++;
                }
                else
                {
                    _candidateGesture = rawGesture;
                    _candidateCount = 1;
                }

                if (_candidateCount >= Mathf.Max(1, gestureDebounceFrames))
                {
                    _confirmedGesture = rawGesture;
                    _candidateCount = 0;
                }
            }

            return _confirmedGesture;
        }

        private static Vector2 LandmarkToViewport(float nx, float ny)
        {
            return new Vector2(
                0.5f + (nx - 0.5f) * 1.15f,
                0.5f + ((1f - ny) - 0.5f) * 1.15f);
        }

        private void ApplyHandVisualState(Color color, float visibility)
        {
            float clampedVis = Mathf.Clamp01(visibility);
            Color faded = new Color(color.r, color.g, color.b, clampedVis);

            _handJointMat.color = faded;
            if (_handJointMat.HasProperty("_BaseColor")) _handJointMat.SetColor("_BaseColor", faded);
            if (_handJointMat.HasProperty("_EmissionColor")) _handJointMat.SetColor("_EmissionColor", color * (1.6f * clampedVis));

            _handBoneMat.color = faded;
            if (_handBoneMat.HasProperty("_BaseColor")) _handBoneMat.SetColor("_BaseColor", faded);
            if (_handBoneMat.HasProperty("_EmissionColor")) _handBoneMat.SetColor("_EmissionColor", color * (0.9f * clampedVis));

            float scaleFactor = Mathf.Lerp(0.65f, 1f, clampedVis);
            for (int i = 0; i < 21; i++)
            {
                if (_joints[i] != null)
                {
                    _joints[i].localScale = Vector3.one * (_jointBaseScales[i] * scaleFactor);
                }
            }

            float boneThickness = 0.036f * scaleFactor;
            for (int i = 0; i < HandConnections.Length; i++)
            {
                if (_bones[i] != null)
                {
                    _bones[i].localScale = new Vector3(boneThickness, _boneLengths[i] * 0.5f, boneThickness);
                }
            }
        }

        private void UpdateLinePreview(Vector2 vpA, Vector2 vpB)
        {
            if (_cam == null) return;
            _slashLine.enabled = true;
            int count = _slashLine.positionCount;
            for (int i = 0; i < count; i++)
            {
                float t = count > 1 ? i / (float)(count - 1) : 0f;
                Vector2 vp = Vector2.Lerp(vpA, vpB, t);
                _slashLine.SetPosition(i, _cam.ViewportToWorldPoint(new Vector3(vp.x, vp.y, 2.75f)));
            }
        }

        private void PerformSpatialSlash(Vector2 startVp, Vector2 endVp)
        {
            if (_cam == null) return;

            Vector3 camPos = _cam.transform.position;
            Vector3 worldA = _cam.ViewportToWorldPoint(new Vector3(startVp.x, startVp.y, 6f));
            Vector3 worldB = _cam.ViewportToWorldPoint(new Vector3(endVp.x, endVp.y, 6f));

            Vector3 worldSlashDir = (worldB - worldA).normalized;
            Vector3 planeNormal = Vector3.Cross(worldA - camPos, worldB - camPos).normalized;
            if (planeNormal.sqrMagnitude < 1e-5f) return;

            var cutPlane = new Plane(planeNormal, camPos);
            SpawnImpactVfx(startVp, endVp);

            _sliceCandidateBuffer.Clear();
            _sliceCandidateBuffer.AddRange(SliceableObject.ActiveInstances);
            int slicedThisSwing = 0;

            for (int i = 0; i < _sliceCandidateBuffer.Count; i++)
            {
                SliceableObject target = _sliceCandidateBuffer[i];
                if (target == null || !target.CanSlice) continue;
                if (!target.IntersectsPlane(cutPlane)) continue;

                Renderer rend = target.CachedRenderer != null ? target.CachedRenderer : target.GetComponent<Renderer>();
                if (rend == null) continue;
                if (!BoundsIntersectsViewportSegment(rend.bounds, startVp, endVp)) continue;

                if (SimpleMeshSlicer.Slice(target.gameObject, camPos, planeNormal, _cutCapMaterial, worldSlashDir))
                {
                    slicedThisSwing++;
                }
            }

            _sliceCandidateBuffer.Clear();

            if (slicedThisSwing > 0)
            {
                _sliceCount += slicedThisSwing;
                TriggerAnimeImpactFeedback();
            }
        }

        private void TriggerAnimeImpactFeedback()
        {
            _shakeTimer = 0.16f;

            _hitStopRemaining = hitStopDuration;
            _hitStopActive = true;
            Time.timeScale = hitStopTimeScale;

            _impactPostRemaining = impactPostDuration;
            if (_impactVolume != null)
            {
                _impactVolume.weight = 1f;
            }
        }

        private void SpawnImpactVfx(Vector2 startVp, Vector2 endVp)
        {
            Vector2 dir = (endVp - startVp).normalized;
            Vector2 extA = startVp - dir * 0.16f;
            Vector2 extB = endVp + dir * 0.16f;
            Vector2 midVp = (startVp + endVp) * 0.5f;

            // 1. High-contrast thin impact slash line (0.18s)
            var lineObj = new GameObject("ImpactSlashLine");
            var lr = lineObj.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 5;
            lr.alignment = LineAlignment.View;
            lr.numCapVertices = 4;
            lr.sharedMaterial = _impactSlashLineMat;
            lr.widthCurve = CreateEnergyBladeWidthCurve();
            lr.widthMultiplier = 0.22f;
            lr.startColor = HdrImpactFlashColor;
            lr.endColor = HdrImpactFlashColor;

            for (int i = 0; i < 5; i++)
            {
                float t = i / 4f;
                Vector2 vp = Vector2.Lerp(extA, extB, t);
                lr.SetPosition(i, _cam.ViewportToWorldPoint(new Vector3(vp.x, vp.y, 3.4f)));
            }

            // 2. Expanding magic / rune circle quad (0.18s)
            GameObject runeQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            runeQuad.name = "ImpactRuneCircle";
            Destroy(runeQuad.GetComponent<Collider>());
            Renderer runeRenderer = runeQuad.GetComponent<Renderer>();
            runeRenderer.sharedMaterial = _impactRuneMat;

            Vector3 runeWorldPos = _cam.ViewportToWorldPoint(new Vector3(midVp.x, midVp.y, 4.6f));
            runeQuad.transform.position = runeWorldPos;
            runeQuad.transform.rotation = Quaternion.LookRotation(runeWorldPos - _cam.transform.position, _cam.transform.up);
            runeQuad.transform.localScale = Vector3.one * 0.6f;

            _activeImpactVfx.Add(new ImpactSlashVfx
            {
                SlashLine = lr,
                RuneQuad = runeQuad,
                RuneRenderer = runeRenderer,
                Elapsed = 0f,
                Duration = Mathf.Max(0.05f, impactVfxDuration)
            });

            // 3. Slash-line dust & spark ParticleSystem
            SpawnSlashParticles(extA, extB);
        }

        private void SpawnSlashParticles(Vector2 extA, Vector2 extB)
        {
            Vector3 pA = _cam.ViewportToWorldPoint(new Vector3(extA.x, extA.y, 6.2f));
            Vector3 pB = _cam.ViewportToWorldPoint(new Vector3(extB.x, extB.y, 6.2f));
            Vector3 mid = (pA + pB) * 0.5f;
            Vector3 span = pB - pA;
            float spanLen = Mathf.Max(0.5f, span.magnitude);

            var psObj = new GameObject("SlashParticles");
            psObj.transform.position = mid;
            psObj.transform.rotation = Quaternion.LookRotation(_cam.transform.forward, span.normalized);

            var ps = psObj.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.duration = 0.5f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.22f, 0.52f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.4f, 5.2f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.05f, 0.16f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(4.5f, 3.6f, 1.5f, 1f), Color.white);
            main.gravityModifier = 0.25f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.useUnscaledTime = true;

            var emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 36) });

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(0.22f, spanLen, 0.22f);

            var renderer = psObj.GetComponent<ParticleSystemRenderer>();
            if (_particleMaterial != null)
            {
                renderer.sharedMaterial = _particleMaterial;
            }

            ps.Play();
            Destroy(psObj, 1.2f);
        }

        private void UpdateImpactVfx(float unscaledDt)
        {
            for (int i = _activeImpactVfx.Count - 1; i >= 0; i--)
            {
                ImpactSlashVfx vfx = _activeImpactVfx[i];
                vfx.Elapsed += unscaledDt;
                float t = Mathf.Clamp01(vfx.Elapsed / vfx.Duration);

                if (t >= 1f)
                {
                    if (vfx.SlashLine != null) Destroy(vfx.SlashLine.gameObject);
                    if (vfx.RuneQuad != null) Destroy(vfx.RuneQuad);
                    _activeImpactVfx.RemoveAt(i);
                    continue;
                }

                float fade = 1f - t;

                if (vfx.SlashLine != null)
                {
                    vfx.SlashLine.widthMultiplier = Mathf.Lerp(0.22f, 0.015f, t);
                    Color lc = HdrImpactFlashColor * fade;
                    lc.a = fade;
                    vfx.SlashLine.startColor = lc;
                    vfx.SlashLine.endColor = lc;
                    _vfxMpb.Clear();
                    _vfxMpb.SetColor(BaseColorId, lc);
                    vfx.SlashLine.SetPropertyBlock(_vfxMpb);
                }

                if (vfx.RuneQuad != null && vfx.RuneRenderer != null)
                {
                    float easeOut = 1f - Mathf.Pow(1f - t, 3f);
                    float scale = Mathf.Lerp(0.6f, 4.6f, easeOut);
                    vfx.RuneQuad.transform.localScale = Vector3.one * scale;
                    vfx.RuneQuad.transform.Rotate(Vector3.forward, 140f * unscaledDt, Space.Self);

                    Color rc = HdrRuneColor * fade;
                    rc.a = fade;
                    _vfxMpb.Clear();
                    _vfxMpb.SetColor(BaseColorId, rc);
                    vfx.RuneRenderer.SetPropertyBlock(_vfxMpb);
                }
            }
        }

        private void ApplyGravityPull(Vector2 palmVp)
        {
            Vector3 pullTarget = _cam.ViewportToWorldPoint(new Vector3(palmVp.x, palmVp.y, 7.5f));

            foreach (SliceableObject target in SliceableObject.ActiveInstances)
            {
                if (target == null) continue;
                Rigidbody rb = target.CachedRigidbody;
                if (rb == null || rb.isKinematic) continue;

                Vector3 toHand = pullTarget - rb.position;
                if (toHand.sqrMagnitude > 484f) continue;

                rb.AddForce(toHand.normalized * 26f - rb.linearVelocity * 2.5f, ForceMode.Acceleration);
            }
        }

        private void ApplyOpenHandBlast(Vector2 palmVp)
        {
            Vector3 blastCenter = _cam.ViewportToWorldPoint(new Vector3(palmVp.x, palmVp.y, 7.5f));

            foreach (SliceableObject target in SliceableObject.ActiveInstances)
            {
                if (target == null) continue;
                Rigidbody rb = target.CachedRigidbody;
                if (rb == null || rb.isKinematic) continue;
                rb.AddExplosionForce(520f, blastCenter, 22f, 1.5f, ForceMode.Impulse);
            }

            _shakeTimer = 0.12f;
        }

        private void UpdateCameraShake(float unscaledDt)
        {
            if (_cam == null) return;

            if (_shakeTimer > 0f)
            {
                _shakeTimer -= unscaledDt;
                _cam.transform.position = _camBaseLocalPos + Random.insideUnitSphere * 0.12f;
            }
            else
            {
                _cam.transform.position = _camBaseLocalPos;
            }
        }

        private bool BoundsIntersectsViewportSegment(Bounds bounds, Vector2 segA, Vector2 segB, float padding = 0.02f)
        {
            Vector3 c = bounds.center;
            Vector3 e = bounds.extents;

            bool anyInFront = false;
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;

            for (int ix = -1; ix <= 1; ix += 2)
            {
                for (int iy = -1; iy <= 1; iy += 2)
                {
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        Vector3 corner = new Vector3(c.x + ix * e.x, c.y + iy * e.y, c.z + iz * e.z);
                        Vector3 vp = _cam.WorldToViewportPoint(corner);
                        if (vp.z <= 0f) continue;

                        anyInFront = true;
                        if (vp.x < minX) minX = vp.x;
                        if (vp.x > maxX) maxX = vp.x;
                        if (vp.y < minY) minY = vp.y;
                        if (vp.y > maxY) maxY = vp.y;
                    }
                }
            }

            if (!anyInFront) return false;

            return SegmentIntersectsRect(
                segA,
                segB,
                minX - padding,
                minY - padding,
                maxX + padding,
                maxY + padding);
        }

        private static bool SegmentIntersectsRect(Vector2 a, Vector2 b, float minX, float minY, float maxX, float maxY)
        {
            float t0 = 0f;
            float t1 = 1f;
            Vector2 d = b - a;

            if (!ClipEdge(-d.x, a.x - minX, ref t0, ref t1)) return false;
            if (!ClipEdge(d.x, maxX - a.x, ref t0, ref t1)) return false;
            if (!ClipEdge(-d.y, a.y - minY, ref t0, ref t1)) return false;
            if (!ClipEdge(d.y, maxY - a.y, ref t0, ref t1)) return false;

            return t0 <= t1;
        }

        private static bool ClipEdge(float p, float q, ref float t0, ref float t1)
        {
            if (Mathf.Abs(p) < 1e-6f)
            {
                return q >= 0f;
            }

            float r = q / p;
            if (p < 0f)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }

            return true;
        }

        private void OnGUI()
        {
            bool connected = _server != null && _server.IsConnected;
            bool wsActive = _server != null && _server.IsWebSocketActive;

            GUIStyle boxStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 14,
                richText = true,
                padding = new RectOffset(14, 14, 10, 10)
            };

            string connStatus = connected
                ? (wsActive
                    ? "<color=#34d399><b>Telefon Bagli (WS)</b></color>"
                    : "<color=#34d399><b>Telefon Bagli (HTTP)</b></color>")
                : (wsActive
                    ? "<color=#fbbf24><b>WS Acik - Veri Bekleniyor</b></color>"
                    : "<color=#fbbf24><b>Telefon Bekleniyor (http://127.0.0.1:8765)</b></color>");

            string topText =
                $"{connStatus}\n" +
                $"Telefon FPS: <b>{_phoneFps:0}</b>   |   Jest: <b>{_lastStatusText}</b>   |   Kesilen Parca: <b>{_sliceCount}</b>";

            GUI.Box(new Rect(16, 16, 470, 64), topText, boxStyle);

            string promptText = _flowState switch
            {
                HandFlowState.None => "Elini kaldır",
                HandFlowState.HandDetected => "İşaret et",
                HandFlowState.PointReady => "Sıkıştır ve sürükle",
                HandFlowState.PinchDragging => "Bırak ve kes",
                HandFlowState.ReleaseCut => "Kesildi!",
                _ => "Elini kaldır"
            };

            GUIStyle promptShadowStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 26,
                fontStyle = FontStyle.Italic,
                normal = { textColor = new Color(0f, 0f, 0f, 0.75f) }
            };
            GUIStyle promptStyle = new GUIStyle(promptShadowStyle)
            {
                normal = { textColor = _flowState == HandFlowState.PinchDragging ? PinchColor : Color.white }
            };

            Rect promptRect = new Rect(Screen.width * 0.5f - 220f, 22f, 440f, 46f);
            Rect shadowRect = new Rect(promptRect.x + 2f, promptRect.y + 2f, promptRect.width, promptRect.height);
            GUI.Label(shadowRect, promptText, promptShadowStyle);
            GUI.Label(promptRect, promptText, promptStyle);

            string guide =
                "<b>Kontroller:</b>\n" +
                "• <b>PINCH + Sürükle + Bırak:</b> Objeleri ikiye kes   |   <b>FIST:</b> Çek   |   <b>OPEN:</b> Patlat\n" +
                "• <b>Mouse Sürükle:</b> Yedek kesme   |   <b>R Tuşu:</b> Sahneyi sıfırla";

            GUI.Box(new Rect(16, Screen.height - 92, 575, 76), guide, boxStyle);
        }
    }
}
