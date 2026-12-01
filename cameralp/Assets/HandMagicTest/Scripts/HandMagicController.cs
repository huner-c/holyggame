using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace HandMagicTest
{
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

        private HandTrackingServer _server;
        private HandMagicArenaBuilder _arenaBuilder;
        private Camera _cam;

        private Transform _handRoot;
        private readonly Transform[] _joints = new Transform[21];
        private readonly Renderer[] _jointRenderers = new Renderer[21];
        private readonly Transform[] _bones = new Transform[21];
        private readonly Renderer[] _boneRenderers = new Renderer[21];
        private readonly Vector3[] _smoothedJointWorld = new Vector3[21];
        private bool _hasSmoothedPose;

        private Transform _fingerSpark;
        private LineRenderer _slashLine;
        private Material _handJointMat;
        private Material _handBoneMat;
        private Material _cutCapMaterial;

        private bool _isPinchDragging;
        private Vector2 _dragStartVp;
        private Vector2 _dragCurrentVp;
        private string _prevGesture = "NONE";
        private float _lastFistTime = -10f;

        private bool _isMouseDragging;
        private Vector2 _mouseStartVp;

        private float _shakeTimer;
        private Vector3 _camBaseLocalPos;
        private int _sliceCount;
        private string _lastStatusText = "NONE";
        private float _phoneFps;

        private readonly List<SlashFlash> _activeFlashes = new List<SlashFlash>();

        private struct SlashFlash
        {
            public GameObject Obj;
            public float Remaining;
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

            _cutCapMaterial = CreateUrpLitMaterial(new Color(1.0f, 0.55f, 0.18f), 0.35f, 1.4f);
            BuildVisualHand();
            BuildSlashEffects();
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

        private void BuildVisualHand()
        {
            _handRoot = new GameObject("Virtual3DHand").transform;
            _handRoot.SetParent(transform, false);

            _handJointMat = CreateUrpLitMaterial(CyanColor, 0.7f, 1.6f);
            _handBoneMat = CreateUrpLitMaterial(CyanColor, 0.5f, 0.9f);

            for (int i = 0; i < 21; i++)
            {
                GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = $"Joint_{i}";
                sphere.transform.SetParent(_handRoot, false);
                Destroy(sphere.GetComponent<Collider>());

                bool isTip = i == 4 || i == 8 || i == 12 || i == 16 || i == 20;
                sphere.transform.localScale = Vector3.one * (isTip ? 0.085f : 0.062f);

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
            _fingerSpark.GetComponent<Renderer>().sharedMaterial = CreateUrpUnlitMaterial(GoldColor);
            _fingerSpark.gameObject.SetActive(false);

            _handRoot.gameObject.SetActive(false);
        }

        private void BuildSlashEffects()
        {
            var lineGo = new GameObject("SlashAimLine");
            lineGo.transform.SetParent(transform, false);

            _slashLine = lineGo.AddComponent<LineRenderer>();
            _slashLine.useWorldSpace = true;
            _slashLine.positionCount = 2;
            _slashLine.startWidth = 0.06f;
            _slashLine.endWidth = 0.025f;
            _slashLine.numCapVertices = 4;
            _slashLine.sharedMaterial = CreateUrpUnlitMaterial(PinchColor);
            _slashLine.startColor = PinchColor;
            _slashLine.endColor = Color.white;
            _slashLine.enabled = false;
        }

        private void Update()
        {
            if (_cam == null) _cam = Camera.main;

            HandleKeyboardAndMouseFallback();
            UpdateHandFromServer();
            UpdateCameraShake();
            UpdateSlashFlashes();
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
                }
            }
        }

        private void UpdateHandFromServer()
        {
            if (_server == null || _cam == null) return;

            bool hasPacket = _server.TryGetLatest(out HandPacket pkt, out float ageSeconds);
            bool active = hasPacket && ageSeconds < 0.75f && pkt != null && pkt.detected && pkt.landmarks != null && pkt.landmarks.Length >= 63;

            if (!active)
            {
                _phoneFps = hasPacket && pkt != null ? pkt.fps : 0f;
                _lastStatusText = hasPacket && ageSeconds < 2.0f ? "NONE" : "DISCONNECTED";
                _handRoot.gameObject.SetActive(false);
                _fingerSpark.gameObject.SetActive(false);
                if (!_isMouseDragging) _slashLine.enabled = false;
                _isPinchDragging = false;
                _hasSmoothedPose = false;
                _prevGesture = "NONE";
                return;
            }

            _handRoot.gameObject.SetActive(true);
            _phoneFps = pkt.fps;
            string gesture = string.IsNullOrEmpty(pkt.gesture) ? "OPEN" : pkt.gesture;
            _lastStatusText = gesture;

            float lerpT = Mathf.Clamp01(Time.deltaTime * 22f);
            for (int i = 0; i < 21; i++)
            {
                float nx = pkt.landmarks[i * 3 + 0];
                float ny = pkt.landmarks[i * 3 + 1];
                float nz = pkt.landmarks[i * 3 + 2];

                float vpX = 0.5f + (nx - 0.5f) * 1.15f;
                float vpY = 0.5f + ((1f - ny) - 0.5f) * 1.15f;
                float depth = Mathf.Clamp(3.1f + nz * 3.0f, 1.8f, 4.5f);

                Vector3 targetWorld = _cam.ViewportToWorldPoint(new Vector3(vpX, vpY, depth));
                _smoothedJointWorld[i] = _hasSmoothedPose
                    ? Vector3.Lerp(_smoothedJointWorld[i], targetWorld, lerpT)
                    : targetWorld;

                _joints[i].position = _smoothedJointWorld[i];
            }
            _hasSmoothedPose = true;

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
                bone.localScale = new Vector3(0.036f, len * 0.5f, 0.036f);
            }

            Color gestureColor = gesture switch
            {
                "POINT" => GoldColor,
                "PINCH" => PinchColor,
                "FIST" => FistColor,
                _ => CyanColor
            };
            UpdateHandMaterialColor(gestureColor);

            Vector2 pinchVp = LandmarkToViewport(
                (pkt.landmarks[4 * 3] + pkt.landmarks[8 * 3]) * 0.5f,
                (pkt.landmarks[4 * 3 + 1] + pkt.landmarks[8 * 3 + 1]) * 0.5f);

            Vector2 palmVp = LandmarkToViewport(pkt.landmarks[9 * 3], pkt.landmarks[9 * 3 + 1]);

            _fingerSpark.gameObject.SetActive(gesture == "POINT" || gesture == "PINCH");
            if (_fingerSpark.gameObject.activeSelf)
            {
                _fingerSpark.position = gesture == "PINCH"
                    ? (_smoothedJointWorld[4] + _smoothedJointWorld[8]) * 0.5f
                    : _smoothedJointWorld[8];
            }

            if (gesture == "PINCH")
            {
                if (!_isPinchDragging)
                {
                    _isPinchDragging = true;
                    _dragStartVp = pinchVp;
                }
                _dragCurrentVp = pinchVp;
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
                    }
                }
            }

            if (gesture == "FIST")
            {
                _lastFistTime = Time.time;
                ApplyGravityPull(palmVp);
            }
            else if (_prevGesture == "FIST" && gesture == "OPEN" && Time.time - _lastFistTime < 1.2f)
            {
                ApplyOpenHandBlast(palmVp);
            }

            _prevGesture = gesture;
        }

        private static Vector2 LandmarkToViewport(float nx, float ny)
        {
            return new Vector2(
                0.5f + (nx - 0.5f) * 1.15f,
                0.5f + ((1f - ny) - 0.5f) * 1.15f);
        }

        private void UpdateHandMaterialColor(Color color)
        {
            _handJointMat.color = color;
            if (_handJointMat.HasProperty("_BaseColor")) _handJointMat.SetColor("_BaseColor", color);
            if (_handJointMat.HasProperty("_EmissionColor")) _handJointMat.SetColor("_EmissionColor", color * 1.6f);

            _handBoneMat.color = color;
            if (_handBoneMat.HasProperty("_BaseColor")) _handBoneMat.SetColor("_BaseColor", color);
            if (_handBoneMat.HasProperty("_EmissionColor")) _handBoneMat.SetColor("_EmissionColor", color * 0.9f);
        }

        private void UpdateLinePreview(Vector2 vpA, Vector2 vpB)
        {
            if (_cam == null) return;
            _slashLine.enabled = true;
            _slashLine.SetPosition(0, _cam.ViewportToWorldPoint(new Vector3(vpA.x, vpA.y, 2.75f)));
            _slashLine.SetPosition(1, _cam.ViewportToWorldPoint(new Vector3(vpB.x, vpB.y, 2.75f)));
        }

        private void PerformSpatialSlash(Vector2 startVp, Vector2 endVp)
        {
            if (_cam == null) return;

            Vector3 camPos = _cam.transform.position;
            Vector3 worldA = _cam.ViewportToWorldPoint(new Vector3(startVp.x, startVp.y, 6f));
            Vector3 worldB = _cam.ViewportToWorldPoint(new Vector3(endVp.x, endVp.y, 6f));

            Vector3 planeNormal = Vector3.Cross(worldA - camPos, worldB - camPos).normalized;
            if (planeNormal.sqrMagnitude < 1e-5f) return;

            var cutPlane = new Plane(planeNormal, camPos);
            SpawnSlashFlash(startVp, endVp);

            SliceableObject[] targets = FindObjectsByType<SliceableObject>();
            int slicedThisSwing = 0;

            for (int i = 0; i < targets.Length; i++)
            {
                SliceableObject target = targets[i];
                if (target == null || !target.CanSlice) continue;
                if (!target.IntersectsPlane(cutPlane)) continue;

                if (!target.TryGetComponent(out Renderer rend)) continue;
                Vector3 vpCenter = _cam.WorldToViewportPoint(rend.bounds.center);
                if (vpCenter.z <= 0f) continue;

                float dist2D = DistancePointToSegment(new Vector2(vpCenter.x, vpCenter.y), startVp, endVp);
                if (dist2D > 0.30f) continue;

                if (SimpleMeshSlicer.Slice(target.gameObject, camPos, planeNormal, _cutCapMaterial))
                {
                    slicedThisSwing++;
                }
            }

            if (slicedThisSwing > 0)
            {
                _sliceCount += slicedThisSwing;
                _shakeTimer = 0.16f;
            }
        }

        private void SpawnSlashFlash(Vector2 startVp, Vector2 endVp)
        {
            var flashObj = new GameObject("SlashFlash");
            var lr = flashObj.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.startWidth = 0.18f;
            lr.endWidth = 0.08f;
            lr.sharedMaterial = CreateUrpUnlitMaterial(Color.white);
            lr.startColor = Color.white;
            lr.endColor = PinchColor;

            Vector2 dir = (endVp - startVp).normalized;
            Vector2 extA = startVp - dir * 0.12f;
            Vector2 extB = endVp + dir * 0.12f;
            lr.SetPosition(0, _cam.ViewportToWorldPoint(new Vector3(extA.x, extA.y, 3.2f)));
            lr.SetPosition(1, _cam.ViewportToWorldPoint(new Vector3(extB.x, extB.y, 3.2f)));

            _activeFlashes.Add(new SlashFlash { Obj = flashObj, Remaining = 0.22f });
        }

        private void UpdateSlashFlashes()
        {
            for (int i = _activeFlashes.Count - 1; i >= 0; i--)
            {
                SlashFlash flash = _activeFlashes[i];
                flash.Remaining -= Time.deltaTime;
                if (flash.Remaining <= 0f)
                {
                    Destroy(flash.Obj);
                    _activeFlashes.RemoveAt(i);
                }
                else
                {
                    _activeFlashes[i] = flash;
                }
            }
        }

        private void ApplyGravityPull(Vector2 palmVp)
        {
            Vector3 pullTarget = _cam.ViewportToWorldPoint(new Vector3(palmVp.x, palmVp.y, 7.5f));
            Rigidbody[] bodies = FindObjectsByType<Rigidbody>();

            for (int i = 0; i < bodies.Length; i++)
            {
                Rigidbody rb = bodies[i];
                if (rb == null || rb.isKinematic) continue;

                Vector3 toHand = pullTarget - rb.position;
                if (toHand.sqrMagnitude > 484f) continue;

                rb.AddForce(toHand.normalized * 26f - rb.linearVelocity * 2.5f, ForceMode.Acceleration);
            }
        }

        private void ApplyOpenHandBlast(Vector2 palmVp)
        {
            Vector3 blastCenter = _cam.ViewportToWorldPoint(new Vector3(palmVp.x, palmVp.y, 7.5f));
            Rigidbody[] bodies = FindObjectsByType<Rigidbody>();

            for (int i = 0; i < bodies.Length; i++)
            {
                Rigidbody rb = bodies[i];
                if (rb == null || rb.isKinematic) continue;
                rb.AddExplosionForce(520f, blastCenter, 22f, 1.5f, ForceMode.Impulse);
            }

            _shakeTimer = 0.12f;
        }

        private void UpdateCameraShake()
        {
            if (_cam == null) return;

            if (_shakeTimer > 0f)
            {
                _shakeTimer -= Time.deltaTime;
                _cam.transform.position = _camBaseLocalPos + Random.insideUnitSphere * 0.12f;
            }
            else
            {
                _cam.transform.position = _camBaseLocalPos;
            }
        }

        private static float DistancePointToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return Vector2.Distance(p, a + ab * t);
        }

        private void OnGUI()
        {
            bool connected = _server != null && _server.IsConnected;
            GUIStyle boxStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 15,
                richText = true,
                padding = new RectOffset(14, 14, 10, 10)
            };

            string connStatus = connected
                ? "<color=#34d399><b>Telefon Bagli</b></color>"
                : "<color=#fbbf24><b>Telefon Bekleniyor (http://localhost:8765)</b></color>";

            string topText =
                $"{connStatus}\n" +
                $"Telefon FPS: <b>{_phoneFps:0}</b>   |   Jest: <b>{_lastStatusText}</b>   |   Kesilen Parca: <b>{_sliceCount}</b>";

            GUI.Box(new Rect(16, 16, 490, 68), topText, boxStyle);

            string guide =
                "<b>Kontroller:</b>\n" +
                "• <b>PINCH (Basparmak + Isaret) + Surukle + Birak:</b> Objeleri ikiye kes\n" +
                "• <b>FIST (Yumruk):</b> Kesilen parcalari cek   |   <b>OPEN (Acik El):</b> Patlat / it\n" +
                "• <b>Mouse Surukle:</b> Yedek kesme testi   |   <b>R Tusu:</b> Sahneyi sifirla";

            GUI.Box(new Rect(16, Screen.height - 114, 560, 98), guide, boxStyle);
        }
    }
}
