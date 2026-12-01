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
        private const int MaxHands = 2;

        private static readonly Color CyanColor = new Color(0.22f, 0.74f, 0.97f);
        private static readonly Color GoldColor = new Color(0.98f, 0.80f, 0.08f);
        private static readonly Color PinchColor = new Color(1.00f, 0.94f, 0.55f);
        private static readonly Color FistColor = new Color(0.91f, 0.47f, 0.98f);
        private static readonly Color HdrBladeColor = new Color(3.6f, 2.7f, 0.9f, 1f);
        private static readonly Color HdrArmedSparkColor = new Color(5.4f, 4.0f, 1.0f, 1f);
        private static readonly Color HdrImpactFlashColor = new Color(5.2f, 4.6f, 2.8f, 1f);
        private static readonly Color HdrRuneColor = new Color(3.4f, 2.5f, 0.85f, 1f);
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        [Header("FPS Arm & Glove Appearance")]
        [SerializeField] private GameObject customRiggedHandPrefab;
        [SerializeField] private Vector3 armAnchorLocalOffset = new Vector3(0.38f, -0.44f, 0.08f);
        [SerializeField, Range(0.45f, 0.80f)] private float handMinDepth = 0.55f;
        [SerializeField, Range(0.60f, 1.00f)] private float handBaseDepth = 0.78f;
        [SerializeField, Range(0.85f, 1.40f)] private float handMaxDepth = 1.10f;
        [SerializeField, Range(0.05f, 0.40f)] private float recoilDuration = 0.22f;
        [SerializeField, Range(0f, 0.15f)] private float recoilKickDistance = 0.075f;

        [Header("One-Euro Filter")]
        [SerializeField] private float jointMinCutoff = 1.8f;
        [SerializeField] private float jointBeta = 0.08f;
        [SerializeField] private float cursorMinCutoff = 2.0f;
        [SerializeField] private float cursorBeta = 0.12f;
        [SerializeField] private float dCutoff = 1.0f;

        [Header("Latency Compensation (Velocity Extrapolation)")]
        [SerializeField, Range(0f, 0.05f)] private float extrapolationSeconds = 0.015f;
        [SerializeField, Range(0f, 0.15f)] private float maxExtrapolationDistance = 0.04f;

        [Header("Gesture Stability & Grace Window")]
        [SerializeField] private float handLostGraceSeconds = 0.15f;
        [SerializeField] private float handFadeOutSeconds = 0.25f;
        [SerializeField] private int gestureDebounceFrames = 2;

        [Header("Arm & Cut State Machine")]
        [SerializeField] private float pointArmHoldSeconds = 0.15f;
        [SerializeField] private float cutArmDurationSeconds = 2.5f;
        [SerializeField] private float minSlashDragDistance = 0.08f;

        [Header("Anime Slash Feel (Hit-Stop & VFX)")]
        [SerializeField] private float hitStopDuration = 0.06f;
        [SerializeField] private float hitStopTimeScale = 0.05f;
        [SerializeField] private float impactPostDuration = 0.24f;
        [SerializeField] private float impactVfxDuration = 0.18f;

        [Header("FPS Exploration Movement")]
        [SerializeField] private float walkSpeed = 3.8f;
        [SerializeField] private float sprintSpeed = 6.2f;
        [SerializeField] private float lookSensitivity = 0.22f;
        [SerializeField] private float keyboardTurnSpeed = 70f;
        [SerializeField] private float playerEyeHeight = 1.7f;

        private HandTrackingServer _server;
        private HandMagicArenaBuilder _arenaBuilder;
        private Camera _cam;

        private readonly VisualHandRig[] _handRigs = new VisualHandRig[MaxHands];
        private readonly HandPacket[] _frameSlotPackets = new HandPacket[MaxHands];
        private int _primaryRigIndex;

        private LineRenderer _slashLine;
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

        private HandFlowState _flowState = HandFlowState.None;
        private float _releaseFlashTimer;

        private bool _isCutArmed;
        private float _pointHoldTimer;
        private float _armExpireTime;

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
        private float _camYaw;
        private float _camPitch;
        private int _sliceCount;
        private string _lastStatusText = "NONE";
        private float _trackerFps;
        private int _detectedHandCount;
        private bool _hasReceivedAnyPacket;
        private float _lastPacketLatencyMs;

        private readonly List<ImpactSlashVfx> _activeImpactVfx = new List<ImpactSlashVfx>();
        private readonly List<SliceableObject> _sliceCandidateBuffer = new List<SliceableObject>(32);

        private class VisualHandRig
        {
            public FpsHandArmRig ArmRig;
            public bool IsRightHand;
            public readonly Vector3[] SmoothedJointWorld = new Vector3[21];
            public readonly OneEuroFilter3[] JointFilters = new OneEuroFilter3[21];
            public OneEuroFilter2 PinchVpFilter;
            public OneEuroFilter2 PalmVpFilter;

            public bool HasValidPose;
            public float LostTimer;
            public float Visibility;

            public HandPacket LastProcessedPacket;
            public uint LastProcessedSequence;
            public string ConfirmedGesture = "NONE";
            public string CandidateGesture = "NONE";
            public int CandidateCount;

            public Vector2 LatestPinchVp;
            public Vector2 LatestPalmVp;
            public bool IsLiveThisFrame;
        }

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
                _cam.nearClipPlane = 0.05f;
                SyncCameraAnglesFromTransform();
            }

            _cutCapMaterial = CreateUrpLitMaterial(new Color(1.0f, 0.96f, 0.80f), 0.78f, 3.6f);
            _runeTexture = CreateMagicRuneTexture();
            _sparkTexture = CreateSoftParticleTexture();
            _particleMaterial = CreateParticleAdditiveMaterial(_sparkTexture);
            _slashAimMat = CreateUrpAdditiveMaterial(HdrBladeColor);
            _fingerSparkMat = CreateUrpAdditiveMaterial(HdrBladeColor, _sparkTexture);
            _impactSlashLineMat = CreateUrpAdditiveMaterial(HdrImpactFlashColor);
            _impactRuneMat = CreateUrpAdditiveMaterial(HdrRuneColor, _runeTexture);
            _vfxMpb = new MaterialPropertyBlock();

            BuildVisualHands();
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
            for (int i = 0; i < _handRigs.Length; i++)
            {
                VisualHandRig rig = _handRigs[i];
                rig?.ArmRig?.Dispose();
            }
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

        private void InitRigFilters(VisualHandRig rig)
        {
            for (int i = 0; i < 21; i++)
            {
                rig.JointFilters[i] = new OneEuroFilter3(jointMinCutoff, jointBeta, dCutoff);
            }
            rig.PinchVpFilter = new OneEuroFilter2(cursorMinCutoff, cursorBeta, dCutoff);
            rig.PalmVpFilter = new OneEuroFilter2(cursorMinCutoff, cursorBeta, dCutoff);
        }

        private void UpdateFilterParameters()
        {
            for (int r = 0; r < _handRigs.Length; r++)
            {
                VisualHandRig rig = _handRigs[r];
                if (rig == null) continue;
                for (int i = 0; i < 21; i++)
                {
                    rig.JointFilters[i]?.UpdateParams(jointMinCutoff, jointBeta, dCutoff);
                }
                rig.PinchVpFilter?.UpdateParams(cursorMinCutoff, cursorBeta, dCutoff);
                rig.PalmVpFilter?.UpdateParams(cursorMinCutoff, cursorBeta, dCutoff);
            }
        }

        private static void ResetRigFilters(VisualHandRig rig)
        {
            if (rig == null) return;
            for (int i = 0; i < 21; i++)
            {
                rig.JointFilters[i]?.Reset();
            }
            rig.PinchVpFilter?.Reset();
            rig.PalmVpFilter?.Reset();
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

        private void BuildVisualHands()
        {
            for (int i = 0; i < MaxHands; i++)
            {
                _handRigs[i] = CreateVisualHandRig(i);
            }
        }

        private VisualHandRig CreateVisualHandRig(int rigIndex)
        {
            bool isRightHand = rigIndex == 1;
            var rig = new VisualHandRig
            {
                IsRightHand = isRightHand,
                ArmRig = new FpsHandArmRig(transform, rigIndex, isRightHand, _fingerSparkMat, customRiggedHandPrefab)
            };
            InitRigFilters(rig);
            return rig;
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

        private void SyncCameraAnglesFromTransform()
        {
            if (_cam == null) return;
            Vector3 euler = _cam.transform.eulerAngles;
            _camYaw = euler.y;
            _camPitch = euler.x > 180f ? euler.x - 360f : euler.x;
            _camPitch = Mathf.Clamp(_camPitch, -55f, 65f);
            _camBaseLocalPos = _cam.transform.position;
            _camBaseLocalPos.y = playerEyeHeight;
            _cam.transform.position = _camBaseLocalPos;
        }

        private void Update()
        {
            if (_cam == null)
            {
                _cam = Camera.main;
                if (_cam != null)
                {
                    _cam.nearClipPlane = 0.05f;
                    SyncCameraAnglesFromTransform();
                }
            }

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

            HandleKeyboardAndMouseFallback(unscaledDt);
            UpdateCameraShake(unscaledDt);
            UpdateHandFromServer(unscaledDt);
            UpdateImpactVfx(unscaledDt);
        }

        private void HandleKeyboardAndMouseFallback(float unscaledDt)
        {
            if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
            {
                _sliceCount = 0;
                _arenaBuilder?.ResetArena();
            }

            if (_cam == null) return;

            UpdateFpsCameraMovement(unscaledDt);

            if (Mouse.current == null) return;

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

        private void UpdateFpsCameraMovement(float unscaledDt)
        {
            if (Mouse.current != null && Mouse.current.rightButton.isPressed)
            {
                Vector2 delta = Mouse.current.delta.ReadValue();
                _camYaw += delta.x * lookSensitivity;
                _camPitch = Mathf.Clamp(_camPitch - delta.y * lookSensitivity, -55f, 65f);
            }

            if (Keyboard.current != null)
            {
                float turn = 0f;
                if (Keyboard.current.leftArrowKey.isPressed) turn -= 1f;
                if (Keyboard.current.rightArrowKey.isPressed) turn += 1f;
                if (Mathf.Abs(turn) > 0.01f)
                {
                    _camYaw += turn * keyboardTurnSpeed * unscaledDt;
                }

                float moveForward = 0f;
                float moveRight = 0f;
                if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed) moveForward += 1f;
                if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed) moveForward -= 1f;
                if (Keyboard.current.dKey.isPressed) moveRight += 1f;
                if (Keyboard.current.aKey.isPressed) moveRight -= 1f;

                if (Mathf.Abs(moveForward) > 0.01f || Mathf.Abs(moveRight) > 0.01f)
                {
                    Quaternion yawRot = Quaternion.Euler(0f, _camYaw, 0f);
                    Vector3 flatFwd = yawRot * Vector3.forward;
                    Vector3 flatRight = yawRot * Vector3.right;
                    Vector3 moveDir = (flatFwd * moveForward + flatRight * moveRight).normalized;

                    bool sprinting = Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed;
                    float speed = sprinting ? sprintSpeed : walkSpeed;
                    _camBaseLocalPos += moveDir * (speed * unscaledDt);
                    _camBaseLocalPos.x = Mathf.Clamp(_camBaseLocalPos.x, -18f, 18f);
                    _camBaseLocalPos.z = Mathf.Clamp(_camBaseLocalPos.z, -18f, 14f);
                }
            }

            _camBaseLocalPos.y = playerEyeHeight;
            _cam.transform.rotation = Quaternion.Euler(_camPitch, _camYaw, 0f);
        }

        private void UpdateHandFromServer(float unscaledDt)
        {
            if (_server == null || _cam == null) return;

            bool hasFrame = _server.TryGetLatestFrame(out HandFrame frame, out float ageSeconds);
            _hasReceivedAnyPacket = hasFrame;
            _lastPacketLatencyMs = hasFrame ? Mathf.Max(0f, ageSeconds * 1000f) : 0f;
            _trackerFps = hasFrame && frame != null ? frame.fps : 0f;

            _frameSlotPackets[0] = null;
            _frameSlotPackets[1] = null;

            int liveHandCount = 0;
            if (hasFrame && ageSeconds < 0.75f && frame != null && frame.hands != null)
            {
                int count = Mathf.Min(frame.handCount, frame.hands.Length);
                for (int i = 0; i < count; i++)
                {
                    HandPacket pkt = frame.hands[i];
                    if (pkt == null || !pkt.detected || pkt.landmarks == null || pkt.landmarks.Length < 63)
                    {
                        continue;
                    }

                    int slot = pkt.handedness == 1 ? 1 : 0;
                    if (_frameSlotPackets[slot] != null)
                    {
                        slot = 1 - slot;
                    }

                    _frameSlotPackets[slot] = pkt;
                    liveHandCount++;
                }
            }

            _detectedHandCount = liveHandCount;
            UpdateFilterParameters();

            uint frameSequence = frame != null ? frame.sequence : 0u;
            for (int slot = 0; slot < MaxHands; slot++)
            {
                VisualHandRig rig = _handRigs[slot];
                if (rig == null) continue;

                HandPacket slotPacket = _frameSlotPackets[slot];
                if (slotPacket != null)
                {
                    UpdateLiveRig(rig, slotPacket, frameSequence, unscaledDt);
                }
                else
                {
                    UpdateMissingRig(rig, unscaledDt);
                }
            }

            int nextPrimary = _primaryRigIndex;
            if (_isPinchDragging && _handRigs[_primaryRigIndex] != null && _handRigs[_primaryRigIndex].HasValidPose)
            {
                // Keep driving the active pinch drag on the same hand until released or grace expires.
            }
            else if (_frameSlotPackets[_primaryRigIndex] != null)
            {
                // Current primary hand is still active.
            }
            else if (_frameSlotPackets[1] != null)
            {
                nextPrimary = 1;
            }
            else if (_frameSlotPackets[0] != null)
            {
                nextPrimary = 0;
            }

            if (nextPrimary != _primaryRigIndex)
            {
                _primaryRigIndex = nextPrimary;
                ResetCutArmState();
            }

            VisualHandRig primary = _handRigs[_primaryRigIndex];
            if (primary == null || !primary.IsLiveThisFrame)
            {
                if (primary == null || !primary.HasValidPose)
                {
                    ResetCutArmState();
                    _lastStatusText = hasFrame && ageSeconds < 2.0f ? "NONE" : "DISCONNECTED";
                    if (!_isMouseDragging) _slashLine.enabled = false;
                    _flowState = _releaseFlashTimer > 0f ? HandFlowState.ReleaseCut : HandFlowState.None;
                    UpdateAllArmPoses(unscaledDt);
                    return;
                }

                if (primary.LostTimer <= handLostGraceSeconds)
                {
                    // Grace window (<150ms): preserve active PINCH drag and armed state without flickering.
                    UpdateAllArmPoses(unscaledDt);
                    return;
                }

                if (_isPinchDragging)
                {
                    _isPinchDragging = false;
                    if (!_isMouseDragging) _slashLine.enabled = false;
                }

                ResetCutArmState();
                _prevGesture = "NONE";
                _flowState = _releaseFlashTimer > 0f ? HandFlowState.ReleaseCut : HandFlowState.None;
                _lastStatusText = hasFrame && ageSeconds < 2.0f ? "NONE" : "DISCONNECTED";
                UpdateAllArmPoses(unscaledDt);
                return;
            }

            string gesture = primary.ConfirmedGesture;
            _lastStatusText = gesture;

            if (_isCutArmed && !_isPinchDragging && Time.unscaledTime > _armExpireTime)
            {
                _isCutArmed = false;
            }

            // Stage 1: Armed (POINT held for >= 0.15s arms the cut window for 2.5s)
            if (gesture == "POINT")
            {
                _pointHoldTimer += unscaledDt;
                if (_pointHoldTimer >= pointArmHoldSeconds)
                {
                    _isCutArmed = true;
                    _armExpireTime = Time.unscaledTime + cutArmDurationSeconds;
                }
            }
            else
            {
                _pointHoldTimer = 0f;
            }

            Vector2 pinchVp = primary.LatestPinchVp;
            Vector2 palmVp = primary.LatestPalmVp;

            // Stage 2: Draw (PINCH starts dragging only when armed)
            bool canPinch = _isCutArmed || _isPinchDragging;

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
                // Stage 3: Release & Cut
                if (_isPinchDragging)
                {
                    _isPinchDragging = false;
                    if (!_isMouseDragging) _slashLine.enabled = false;

                    if (Vector2.Distance(_dragStartVp, _dragCurrentVp) > minSlashDragDistance)
                    {
                        PerformSpatialSlash(_dragStartVp, _dragCurrentVp);
                        ResetCutArmState();
                        _releaseFlashTimer = 0.35f;
                        _flowState = HandFlowState.ReleaseCut;
                    }
                    else
                    {
                        _flowState = _isCutArmed ? HandFlowState.PointReady : HandFlowState.HandDetected;
                    }
                }
                else if (_releaseFlashTimer > 0f)
                {
                    _flowState = HandFlowState.ReleaseCut;
                }
                else if (_isCutArmed)
                {
                    _flowState = HandFlowState.PointReady;
                }
                else
                {
                    _flowState = HandFlowState.HandDetected;
                }
            }

            UpdateAllArmPoses(unscaledDt);
            UpdatePrimaryFingerSpark(primary, gesture);

            VisualHandRig secondary = _handRigs[1 - _primaryRigIndex];
            if (secondary != null && secondary.IsLiveThisFrame)
            {
                string secGesture = secondary.ConfirmedGesture;
                UpdateRigFingerSpark(secondary, secGesture == "POINT" || secGesture == "PINCH", secGesture == "PINCH");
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

        private void UpdateAllArmPoses(float unscaledDt)
        {
            for (int slot = 0; slot < MaxHands; slot++)
            {
                VisualHandRig rig = _handRigs[slot];
                if (rig == null || rig.ArmRig == null || !rig.HasValidPose) continue;

                bool isPrimary = slot == _primaryRigIndex;
                bool isArmed = isPrimary && _isCutArmed;
                bool isDragging = isPrimary ? _isPinchDragging : (rig.IsLiveThisFrame && rig.ConfirmedGesture == "PINCH");

                rig.ArmRig.UpdatePose(
                    _cam,
                    rig.SmoothedJointWorld,
                    armAnchorLocalOffset,
                    rig.Visibility,
                    rig.ConfirmedGesture,
                    isArmed,
                    isDragging,
                    unscaledDt);
            }
        }

        private void ResetCutArmState()
        {
            _isCutArmed = false;
            _pointHoldTimer = 0f;
            _armExpireTime = 0f;
        }

        private void UpdateLiveRig(VisualHandRig rig, HandPacket pkt, uint frameSequence, float unscaledDt)
        {
            rig.IsLiveThisFrame = true;
            rig.LostTimer = 0f;
            rig.HasValidPose = true;
            rig.ArmRig?.SetActive(true);
            rig.Visibility = Mathf.MoveTowards(rig.Visibility, 1f, unscaledDt * 12f);

            bool isNewPacket = frameSequence != rig.LastProcessedSequence || !ReferenceEquals(pkt, rig.LastProcessedPacket);
            rig.LastProcessedSequence = frameSequence;
            rig.LastProcessedPacket = pkt;

            string rawGesture = string.IsNullOrEmpty(pkt.gesture) ? "OPEN" : pkt.gesture;
            ResolveDebouncedGesture(rig, rawGesture, isNewPacket);

            bool applyExtrapolation = extrapolationSeconds > 0f && maxExtrapolationDistance > 0f;

            for (int i = 0; i < 21; i++)
            {
                float nx = pkt.landmarks[i * 3 + 0];
                float ny = pkt.landmarks[i * 3 + 1];
                float nz = pkt.landmarks[i * 3 + 2];

                float vpX = 0.5f + (nx - 0.5f) * 1.15f;
                float vpY = 0.5f + ((1f - ny) - 0.5f) * 1.15f;
                float depth = Mathf.Clamp(handBaseDepth + nz * 0.95f, handMinDepth, handMaxDepth);

                Vector3 targetWorld = _cam.ViewportToWorldPoint(new Vector3(vpX, vpY, depth));
                Vector3 filteredWorld = rig.JointFilters[i].Filter(targetWorld, unscaledDt);
                if (applyExtrapolation)
                {
                    filteredWorld += Vector3.ClampMagnitude(
                        rig.JointFilters[i].Velocity * extrapolationSeconds,
                        maxExtrapolationDistance);
                }

                rig.SmoothedJointWorld[i] = filteredWorld;
            }

            Vector2 rawPinchVp = LandmarkToViewport(
                (pkt.landmarks[4 * 3] + pkt.landmarks[8 * 3]) * 0.5f,
                (pkt.landmarks[4 * 3 + 1] + pkt.landmarks[8 * 3 + 1]) * 0.5f);

            Vector2 rawPalmVp = LandmarkToViewport(pkt.landmarks[9 * 3], pkt.landmarks[9 * 3 + 1]);

            Vector2 filteredPinchVp = rig.PinchVpFilter.Filter(rawPinchVp, unscaledDt);
            if (applyExtrapolation)
            {
                float maxVpExtrap = ComputeMaxViewportExtrapolation();
                if (maxVpExtrap > 0f)
                {
                    filteredPinchVp += Vector2.ClampMagnitude(
                        rig.PinchVpFilter.Velocity * extrapolationSeconds,
                        maxVpExtrap);
                }
            }

            rig.LatestPinchVp = filteredPinchVp;
            rig.LatestPalmVp = rig.PalmVpFilter.Filter(rawPalmVp, unscaledDt);
        }

        private void UpdateMissingRig(VisualHandRig rig, float unscaledDt)
        {
            rig.IsLiveThisFrame = false;

            if (!rig.HasValidPose)
            {
                rig.ArmRig?.SetActive(false);
                if (rig.ArmRig?.FingerSpark != null) rig.ArmRig.FingerSpark.gameObject.SetActive(false);
                return;
            }

            rig.LostTimer += unscaledDt;
            if (rig.LostTimer <= handLostGraceSeconds)
            {
                // Grace window (<150ms): preserve pose without flickering.
                rig.Visibility = 1f;
                return;
            }

            if (rig.ArmRig?.FingerSpark != null) rig.ArmRig.FingerSpark.gameObject.SetActive(false);
            rig.ConfirmedGesture = "NONE";
            rig.CandidateGesture = "NONE";
            rig.CandidateCount = 0;

            rig.Visibility = Mathf.MoveTowards(
                rig.Visibility,
                0f,
                unscaledDt / Mathf.Max(0.05f, handFadeOutSeconds));

            if (rig.Visibility <= 0.001f)
            {
                rig.ArmRig?.SetActive(false);
                rig.HasValidPose = false;
                ResetRigFilters(rig);
            }
        }

        private float ComputeMaxViewportExtrapolation()
        {
            if (_cam == null || maxExtrapolationDistance <= 0f) return 0f;

            float worldHeight = _cam.orthographic
                ? Mathf.Max(0.01f, _cam.orthographicSize * 2f)
                : Mathf.Max(0.01f, 2f * handBaseDepth * Mathf.Tan(_cam.fieldOfView * 0.5f * Mathf.Deg2Rad));

            return maxExtrapolationDistance / worldHeight;
        }

        private void UpdatePrimaryFingerSpark(VisualHandRig rig, string gesture)
        {
            if (rig.ArmRig == null || rig.ArmRig.FingerSpark == null) return;

            bool active = gesture == "POINT" || _isCutArmed || _isPinchDragging;
            rig.ArmRig.FingerSpark.gameObject.SetActive(active);
            if (!active) return;

            rig.ArmRig.FingerSpark.position = _isPinchDragging
                ? (rig.ArmRig.GetRenderJoint(4) + rig.ArmRig.GetRenderJoint(8)) * 0.5f
                : rig.ArmRig.GetRenderJoint(8);

            float palmLen = rig.ArmRig.CurrentPalmLength;
            float scale;
            Color sparkColor;
            if (_isPinchDragging)
            {
                scale = palmLen * (0.42f + 0.06f * Mathf.Sin(Time.unscaledTime * 16f));
                sparkColor = HdrArmedSparkColor;
            }
            else if (_isCutArmed)
            {
                scale = palmLen * (0.48f + 0.10f * Mathf.Sin(Time.unscaledTime * 14f));
                sparkColor = HdrArmedSparkColor;
            }
            else
            {
                float charge = Mathf.Clamp01(_pointHoldTimer / Mathf.Max(0.01f, pointArmHoldSeconds));
                scale = palmLen * (0.24f + 0.08f * charge);
                sparkColor = HdrBladeColor;
            }

            rig.ArmRig.FingerSpark.localScale = Vector3.one * scale;
            if (rig.ArmRig.FingerSparkRenderer != null)
            {
                _vfxMpb.Clear();
                _vfxMpb.SetColor(BaseColorId, sparkColor);
                rig.ArmRig.FingerSparkRenderer.SetPropertyBlock(_vfxMpb);
            }
        }

        private void UpdateRigFingerSpark(VisualHandRig rig, bool active, bool pinchMidpoint)
        {
            if (rig.ArmRig == null || rig.ArmRig.FingerSpark == null) return;

            rig.ArmRig.FingerSpark.gameObject.SetActive(active);
            if (!active) return;

            rig.ArmRig.FingerSpark.position = pinchMidpoint
                ? (rig.ArmRig.GetRenderJoint(4) + rig.ArmRig.GetRenderJoint(8)) * 0.5f
                : rig.ArmRig.GetRenderJoint(8);

            float palmLen = rig.ArmRig.CurrentPalmLength;
            float pulse = pinchMidpoint
                ? palmLen * 0.34f
                : palmLen * (0.26f + 0.05f * Mathf.Sin(Time.unscaledTime * 9f));
            rig.ArmRig.FingerSpark.localScale = Vector3.one * pulse;
            if (rig.ArmRig.FingerSparkRenderer != null)
            {
                _vfxMpb.Clear();
                _vfxMpb.SetColor(BaseColorId, HdrBladeColor);
                rig.ArmRig.FingerSparkRenderer.SetPropertyBlock(_vfxMpb);
            }
        }

        private string ResolveDebouncedGesture(VisualHandRig rig, string rawGesture, bool isNewPacket)
        {
            if (rawGesture == "PINCH")
            {
                rig.ConfirmedGesture = "PINCH";
                rig.CandidateGesture = "PINCH";
                rig.CandidateCount = 0;
                return rig.ConfirmedGesture;
            }

            if (rig.ConfirmedGesture == "PINCH")
            {
                // Live pinch release triggers cut immediately.
                rig.ConfirmedGesture = rawGesture;
                rig.CandidateGesture = rawGesture;
                rig.CandidateCount = 0;
                return rig.ConfirmedGesture;
            }

            if (rig.ConfirmedGesture == "NONE")
            {
                rig.ConfirmedGesture = rawGesture;
                rig.CandidateGesture = rawGesture;
                rig.CandidateCount = 0;
                return rig.ConfirmedGesture;
            }

            if (rawGesture == rig.ConfirmedGesture)
            {
                rig.CandidateGesture = rawGesture;
                rig.CandidateCount = 0;
                return rig.ConfirmedGesture;
            }

            if (isNewPacket)
            {
                if (rawGesture == rig.CandidateGesture)
                {
                    rig.CandidateCount++;
                }
                else
                {
                    rig.CandidateGesture = rawGesture;
                    rig.CandidateCount = 1;
                }

                if (rig.CandidateCount >= Mathf.Max(1, gestureDebounceFrames))
                {
                    rig.ConfirmedGesture = rawGesture;
                    rig.CandidateCount = 0;
                }
            }

            return rig.ConfirmedGesture;
        }

        private static Vector2 LandmarkToViewport(float nx, float ny)
        {
            return new Vector2(
                0.5f + (nx - 0.5f) * 1.15f,
                0.5f + ((1f - ny) - 0.5f) * 1.15f);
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
            _handRigs[_primaryRigIndex]?.ArmRig?.TriggerCutRecoil(worldSlashDir, _cam, recoilDuration, recoilKickDistance);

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
                _cam.transform.position = _camBaseLocalPos + Random.insideUnitSphere * 0.06f;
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
            string transportLabel = _server != null ? _server.ActiveTransportLabel : "None";

            GUIStyle boxStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 14,
                richText = true,
                padding = new RectOffset(14, 14, 10, 10)
            };

            string connStatus = connected
                ? $"<color=#34d399><b>Bagli: {transportLabel}</b></color>"
                : (wsActive
                    ? "<color=#fbbf24><b>WebSocket Acik - Veri Bekleniyor</b></color>"
                    : "<color=#fbbf24><b>Baglanti Bekleniyor (UDP:8766 / HTTP:8765)</b></color>");

            string statusWithArm = _isCutArmed
                ? $"{_lastStatusText} <color=#facc15>[ARMED]</color>"
                : _lastStatusText;

            string latencyStr = _hasReceivedAnyPacket ? $"{_lastPacketLatencyMs:0.0} ms" : "-- ms";
            string topText =
                $"{connStatus}\n" +
                $"FPS: <b>{_trackerFps:0}</b>   |   El: <b>{_detectedHandCount}/2</b>   |   Gecikme: <b>{latencyStr}</b>\n" +
                $"Jest: <b>{statusWithArm}</b>   |   Kesilen Parca: <b>{_sliceCount}</b>";

            GUI.Box(new Rect(16, 16, 540, 84), topText, boxStyle);

            string promptText;
            Color promptColor;
            if (_isPinchDragging || _flowState == HandFlowState.PinchDragging)
            {
                promptText = "Kesmek için bırak";
                promptColor = PinchColor;
            }
            else if (_flowState == HandFlowState.ReleaseCut)
            {
                promptText = "Kesildi!";
                promptColor = GoldColor;
            }
            else if (_flowState == HandFlowState.None)
            {
                promptText = "Elini kameraya göster";
                promptColor = Color.white;
            }
            else if (_isCutArmed)
            {
                promptText = "Başparmak + işaret parmağını birleştirip sürükle";
                promptColor = GoldColor;
            }
            else
            {
                promptText = "Kesmek için işaret parmağını kaldır";
                promptColor = Color.white;
            }

            GUIStyle promptShadowStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 26,
                fontStyle = FontStyle.Italic,
                normal = { textColor = new Color(0f, 0f, 0f, 0.75f) }
            };
            GUIStyle promptStyle = new GUIStyle(promptShadowStyle)
            {
                normal = { textColor = promptColor }
            };

            float promptWidth = Mathf.Min(Screen.width - 40f, 860f);
            Rect promptRect = new Rect((Screen.width - promptWidth) * 0.5f, 108f, promptWidth, 46f);
            Rect shadowRect = new Rect(promptRect.x + 2f, promptRect.y + 2f, promptRect.width, promptRect.height);
            GUI.Label(shadowRect, promptText, promptShadowStyle);
            GUI.Label(promptRect, promptText, promptStyle);

            string guide =
                "<b>Kontroller:</b>\n" +
                "• <b>POINT (0.15s) → PINCH + Sürükle + Bırak:</b> Objeleri ikiye kes   |   <b>FIST:</b> Çek   |   <b>OPEN:</b> Patlat\n" +
                "• <b>WASD + Sağ Tık / Ok Tuşları:</b> Yürü & Bak   |   <b>Mouse Sol Sürükle:</b> Yedek kesme   |   <b>R:</b> Sıfırla";

            GUI.Box(new Rect(16, Screen.height - 92, 740, 76), guide, boxStyle);
        }
    }
}
