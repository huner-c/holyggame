using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace HandMagicTest
{
    public sealed class FpsHandArmRig
    {
        private static readonly int[][] FingerSegmentPairs =
        {
            // Thumb (0..2)
            new[] { 1, 2 }, new[] { 2, 3 }, new[] { 3, 4 },
            // Index (3..5)
            new[] { 5, 6 }, new[] { 6, 7 }, new[] { 7, 8 },
            // Middle (6..8)
            new[] { 9, 10 }, new[] { 10, 11 }, new[] { 11, 12 },
            // Ring (9..11)
            new[] { 13, 14 }, new[] { 14, 15 }, new[] { 15, 16 },
            // Pinky (12..14)
            new[] { 17, 18 }, new[] { 18, 19 }, new[] { 19, 20 }
        };

        private static readonly float[] FingerBaseScale =
        {
            1.15f, // Thumb
            1.00f, // Index
            1.04f, // Middle
            0.96f, // Ring
            0.84f  // Pinky
        };

        private static readonly float[] SegmentRadiusFactor =
        {
            0.125f, // Proximal
            0.104f, // Middle
            0.084f  // Distal
        };

        private static readonly int[] KnuckleJointIndices =
        {
            1, 2, 3,
            5, 6, 7,
            9, 10, 11,
            13, 14, 15,
            17, 18, 19
        };

        private static readonly int[] PalmContourIndices = { 0, 1, 5, 9, 13, 17 };

        private static readonly Color GloveBaseColor = new Color(0.085f, 0.088f, 0.102f, 1f);
        private static readonly Color SleeveBaseColor = new Color(0.050f, 0.053f, 0.064f, 1f);
        private static readonly Color TrimBaseColor = new Color(0.95f, 0.87f, 0.65f, 1f);
        private static readonly Color IdleTrimEmission = new Color(0.75f, 0.62f, 0.34f, 1f);
        private static readonly Color FistTrimEmission = new Color(1.55f, 0.85f, 1.95f, 1f);
        private static readonly Color ArmedTrimEmission = new Color(3.40f, 2.65f, 1.05f, 1f);
        private static readonly Color PinchTrimEmission = new Color(4.90f, 4.35f, 2.40f, 1f);
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private readonly bool _isRightHand;
        private readonly Vector3[] _renderJoints = new Vector3[21];
        private readonly List<Mesh> _ownedMeshes = new List<Mesh>(16);

        private Material _gloveMat;
        private Material _sleeveMat;
        private Material _runeTrimMat;

        private GameObject _customPrefabInstance;
        private bool _usingCustomPrefab;

        private Mesh _palmMesh;
        private Vector3[] _palmVertices;
        private Transform _palmTransform;
        private Transform _thenarTransform;

        private readonly Transform[] _phalanxTransforms = new Transform[15];
        private readonly Transform[] _knuckleTransforms = new Transform[15];

        private Transform _gauntletTransform;
        private Transform _cuffBandMain;
        private Transform _cuffBandAccent;
        private Transform _sleeveTransform;
        private Transform _sleeveSeamStrip;
        private readonly Transform[] _dorsalRuneStrips = new Transform[3];

        private bool _recoilActive;
        private float _recoilElapsed;
        private float _recoilDuration = 0.22f;
        private Vector3 _recoilImpulseWorld;
        private float _runeFlashBoost;
        private Color _currentEmission = IdleTrimEmission;

        public Transform Root { get; }
        public Transform FingerSpark { get; }
        public Renderer FingerSparkRenderer { get; }
        public float CurrentPalmLength { get; private set; } = 0.09f;

        public FpsHandArmRig(
            Transform parent,
            int rigIndex,
            bool isRightHand,
            Material fingerSparkMat,
            GameObject customRiggedHandPrefab = null)
        {
            _isRightHand = isRightHand;

            Root = new GameObject($"FpsHandArm_{(isRightHand ? "R" : "L")}_{rigIndex}").transform;
            Root.SetParent(parent, false);

            _gloveMat = CreateOpaqueUrpLitMaterial(GloveBaseColor, 0.35f, 0.14f);
            _sleeveMat = CreateOpaqueUrpLitMaterial(SleeveBaseColor, 0.30f, 0.05f);
            _runeTrimMat = CreateOpaqueUrpLitMaterial(TrimBaseColor, 0.72f, 0.55f, IdleTrimEmission);

            if (customRiggedHandPrefab != null)
            {
                _usingCustomPrefab = true;
                _customPrefabInstance = Object.Instantiate(customRiggedHandPrefab, Root, false);
                _customPrefabInstance.name = "CustomRiggedHand";
                Collider[] colliders = _customPrefabInstance.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < colliders.Length; i++)
                {
                    Object.Destroy(colliders[i]);
                }
            }
            else
            {
                BuildProceduralGloveAndArm();
            }

            FingerSpark = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
            FingerSpark.name = "FingerSpark";
            FingerSpark.SetParent(Root, false);
            Collider sparkCol = FingerSpark.GetComponent<Collider>();
            if (sparkCol != null) Object.Destroy(sparkCol);
            FingerSpark.localScale = Vector3.one * 0.035f;
            FingerSparkRenderer = FingerSpark.GetComponent<Renderer>();
            FingerSparkRenderer.sharedMaterial = fingerSparkMat;
            FingerSpark.gameObject.SetActive(false);

            Root.gameObject.SetActive(false);
        }

        public Vector3 GetRenderJoint(int index)
        {
            if (index < 0 || index >= _renderJoints.Length) return Vector3.zero;
            return _renderJoints[index];
        }

        public void SetActive(bool active)
        {
            if (Root != null && Root.gameObject.activeSelf != active)
            {
                Root.gameObject.SetActive(active);
            }
        }

        public void TriggerCutRecoil(Vector3 worldSlashDir, Camera cam, float duration, float kickDistance)
        {
            _recoilActive = true;
            _recoilElapsed = 0f;
            _recoilDuration = Mathf.Max(0.05f, duration);
            _runeFlashBoost = 2.2f;

            Vector3 forward = cam != null ? cam.transform.forward : Vector3.forward;
            Vector3 up = cam != null ? cam.transform.up : Vector3.up;
            Vector3 slashNorm = worldSlashDir.sqrMagnitude > 1e-5f ? worldSlashDir.normalized : Vector3.right;

            _recoilImpulseWorld =
                (-forward * kickDistance) +
                (slashNorm * (kickDistance * 0.45f)) +
                (up * (kickDistance * 0.25f));
        }

        public void UpdatePose(
            Camera cam,
            Vector3[] smoothedJoints,
            Vector3 anchorLocalOffset,
            float visibility,
            string gesture,
            bool isArmed,
            bool isDragging,
            float unscaledDt)
        {
            if (cam == null || smoothedJoints == null || smoothedJoints.Length < 21) return;

            Vector3 recoilOffset = EvaluateRecoilOffset(unscaledDt);
            float clampedVis = Mathf.Clamp01(visibility);
            Vector3 retractOffset = (1f - clampedVis) * (-cam.transform.up * 0.22f - cam.transform.forward * 0.12f);
            Vector3 totalOffset = recoilOffset + retractOffset;

            for (int i = 0; i < 21; i++)
            {
                _renderJoints[i] = smoothedJoints[i] + totalOffset;
            }

            Vector3 p0 = _renderJoints[0];
            Vector3 p5 = _renderJoints[5];
            Vector3 p9 = _renderJoints[9];
            Vector3 p17 = _renderJoints[17];

            float palmLen = Mathf.Clamp(Vector3.Distance(p0, p9), 0.045f, 0.22f);
            CurrentPalmLength = palmLen;

            Vector3 palmFwd = p9 - p0;
            if (palmFwd.sqrMagnitude < 1e-6f) palmFwd = cam.transform.up;
            palmFwd.Normalize();

            Vector3 acrossHand = _isRightHand ? (p17 - p5) : (p5 - p17);
            Vector3 dorsalNormal = Vector3.Cross(palmFwd, acrossHand);
            if (dorsalNormal.sqrMagnitude < 1e-6f)
            {
                dorsalNormal = -cam.transform.forward;
            }
            else
            {
                dorsalNormal.Normalize();
            }

            UpdateRuneGlow(gesture, isArmed, isDragging, unscaledDt);

            if (_usingCustomPrefab)
            {
                if (_customPrefabInstance != null)
                {
                    _customPrefabInstance.transform.position = p0;
                    _customPrefabInstance.transform.rotation = Quaternion.LookRotation(palmFwd, dorsalNormal);
                    _customPrefabInstance.transform.localScale = Vector3.one * (palmLen / 0.09f);
                }
                return;
            }

            // 1. Update sculpted 3D palm cushion
            UpdatePalmMesh(dorsalNormal, palmLen);

            // 2. Update thenar (thumb muscle) fullness bridging wrist -> thumb base -> index knuckle
            UpdateThenarVolume(dorsalNormal, palmLen);

            // 3. Update 15 tapered finger phalanges and 15 knuckle joint spheres
            UpdateFingers(dorsalNormal, palmLen);

            // 4. Update dorsal YoRHa rune strips on back of hand
            UpdateDorsalRuneStrips(p0, p5, p9, p17, dorsalNormal, palmLen);

            // 5. Update forearm glove, cuff rings, and flared jacket sleeve anchored to FPS camera
            UpdateForearmAndSleeve(cam, p0, dorsalNormal, anchorLocalOffset, palmLen);
        }

        public void Dispose()
        {
            for (int i = 0; i < _ownedMeshes.Count; i++)
            {
                if (_ownedMeshes[i] != null) Object.Destroy(_ownedMeshes[i]);
            }
            _ownedMeshes.Clear();

            if (_gloveMat != null) Object.Destroy(_gloveMat);
            if (_sleeveMat != null) Object.Destroy(_sleeveMat);
            if (_runeTrimMat != null) Object.Destroy(_runeTrimMat);
            _gloveMat = null;
            _sleeveMat = null;
            _runeTrimMat = null;
        }

        private Vector3 EvaluateRecoilOffset(float unscaledDt)
        {
            if (_runeFlashBoost > 0f)
            {
                _runeFlashBoost = Mathf.Max(0f, _runeFlashBoost - unscaledDt * 11f);
            }

            if (!_recoilActive) return Vector3.zero;

            _recoilElapsed += unscaledDt;
            if (_recoilElapsed >= _recoilDuration)
            {
                _recoilActive = false;
                return Vector3.zero;
            }

            float t = _recoilElapsed / _recoilDuration;
            float envelope = Mathf.Sin(t * Mathf.PI) * Mathf.Pow(1f - t, 1.35f) * 1.45f;
            return _recoilImpulseWorld * envelope;
        }

        private void UpdateRuneGlow(string gesture, bool isArmed, bool isDragging, float unscaledDt)
        {
            if (_runeTrimMat == null) return;

            Color targetEmission;
            if (isDragging || gesture == "PINCH")
            {
                float pulse = 1.0f + 0.14f * Mathf.Sin(Time.unscaledTime * 18f);
                targetEmission = PinchTrimEmission * pulse;
            }
            else if (isArmed || gesture == "POINT")
            {
                float pulse = 0.92f + 0.18f * Mathf.Sin(Time.unscaledTime * 11f);
                targetEmission = ArmedTrimEmission * pulse;
            }
            else if (gesture == "FIST")
            {
                targetEmission = FistTrimEmission;
            }
            else
            {
                targetEmission = IdleTrimEmission;
            }

            if (_runeFlashBoost > 0f)
            {
                targetEmission += PinchTrimEmission * (_runeFlashBoost * 0.45f);
            }

            _currentEmission = Color.Lerp(_currentEmission, targetEmission, 1f - Mathf.Exp(-18f * unscaledDt));
            if (_runeTrimMat.HasProperty(EmissionColorId))
            {
                _runeTrimMat.SetColor(EmissionColorId, _currentEmission);
            }
        }

        private void BuildProceduralGloveAndArm()
        {
            // Dynamic palm mesh
            _palmMesh = CreatePalmMesh(_isRightHand, out _palmVertices);
            _ownedMeshes.Add(_palmMesh);
            _palmTransform = CreateMeshObject("PalmVolume", _palmMesh, _gloveMat);

            // Tapered meshes for phalanges, thenar, gauntlet, cuff rings, sleeve, and strips
            Mesh proxMesh = CreateTaperedCapsuleMesh(0.54f, 0.44f, 12, 3);
            Mesh midMesh = CreateTaperedCapsuleMesh(0.45f, 0.36f, 12, 3);
            Mesh distMesh = CreateTaperedCapsuleMesh(0.37f, 0.21f, 12, 4);
            Mesh knuckleMesh = CreateSphereMesh(10, 8);
            Mesh thenarMesh = CreateTaperedCapsuleMesh(0.50f, 0.34f, 12, 3);
            Mesh gauntletMesh = CreateTaperedCapsuleMesh(0.47f, 0.56f, 16, 2);
            Mesh sleeveMesh = CreateTaperedCapsuleMesh(0.56f, 0.84f, 18, 2);
            Mesh cuffBandMesh = CreateCylinderMesh(18);
            Mesh stripMesh = CreateTaperedCapsuleMesh(0.45f, 0.35f, 8, 2);

            _ownedMeshes.Add(proxMesh);
            _ownedMeshes.Add(midMesh);
            _ownedMeshes.Add(distMesh);
            _ownedMeshes.Add(knuckleMesh);
            _ownedMeshes.Add(thenarMesh);
            _ownedMeshes.Add(gauntletMesh);
            _ownedMeshes.Add(sleeveMesh);
            _ownedMeshes.Add(cuffBandMesh);
            _ownedMeshes.Add(stripMesh);

            _thenarTransform = CreateMeshObject("ThenarMuscle", thenarMesh, _gloveMat);

            for (int i = 0; i < 15; i++)
            {
                int segType = i % 3;
                Mesh m = segType == 0 ? proxMesh : (segType == 1 ? midMesh : distMesh);
                _phalanxTransforms[i] = CreateMeshObject($"Phalanx_{i}", m, _gloveMat);
                _knuckleTransforms[i] = CreateMeshObject($"Knuckle_{KnuckleJointIndices[i]}", knuckleMesh, _gloveMat);
            }

            _gauntletTransform = CreateMeshObject("GloveGauntlet", gauntletMesh, _gloveMat);
            _cuffBandMain = CreateMeshObject("CuffTrimMain", cuffBandMesh, _runeTrimMat);
            _cuffBandAccent = CreateMeshObject("CuffTrimAccent", cuffBandMesh, _runeTrimMat);
            _sleeveTransform = CreateMeshObject("JacketSleeve", sleeveMesh, _sleeveMat);
            _sleeveSeamStrip = CreateMeshObject("SleeveRuneSeam", stripMesh, _runeTrimMat);

            for (int i = 0; i < _dorsalRuneStrips.Length; i++)
            {
                _dorsalRuneStrips[i] = CreateMeshObject($"DorsalRune_{i}", stripMesh, _runeTrimMat);
            }
        }

        private Transform CreateMeshObject(string objName, Mesh mesh, Material mat)
        {
            var go = new GameObject(objName);
            go.transform.SetParent(Root, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;
            return go.transform;
        }

        private void UpdatePalmMesh(Vector3 dorsalNormal, float palmLen)
        {
            // 0..5: outer contour (0, 1, 5, 9, 13, 17)
            Vector3 center = Vector3.zero;
            for (int i = 0; i < 6; i++)
            {
                Vector3 pt = _renderJoints[PalmContourIndices[i]];
                _palmVertices[i] = pt;
                center += pt;
            }
            center /= 6f;

            float halfDorsal = palmLen * 0.145f;
            float halfPalmar = palmLen * 0.125f;

            for (int i = 0; i < 6; i++)
            {
                Vector3 radial = (_palmVertices[i] - center);
                Vector3 insetPt = Vector3.Lerp(_palmVertices[i], center, 0.22f);
                // Slightly fuller cushion toward wrist & palm center
                float localThicknessScale = i == 0 || i == 1 ? 1.12f : 0.96f;
                _palmVertices[6 + i] = insetPt + dorsalNormal * (halfDorsal * localThicknessScale) + radial * 0.02f;
                _palmVertices[12 + i] = insetPt - dorsalNormal * (halfPalmar * localThicknessScale) + radial * 0.02f;
            }

            _palmVertices[18] = center + dorsalNormal * (halfDorsal * 1.28f);
            _palmVertices[19] = center - dorsalNormal * (halfPalmar * 1.18f);

            _palmMesh.vertices = _palmVertices;
            _palmMesh.RecalculateNormals();
            _palmMesh.RecalculateBounds();
        }

        private void UpdateThenarVolume(Vector3 dorsalNormal, float palmLen)
        {
            Vector3 basePt = Vector3.Lerp(_renderJoints[0], _renderJoints[1], 0.35f) - dorsalNormal * (palmLen * 0.03f);
            Vector3 tipPt = Vector3.Lerp(_renderJoints[2], _renderJoints[5], 0.32f) - dorsalNormal * (palmLen * 0.02f);
            Vector3 diff = tipPt - basePt;
            float len = Mathf.Max(diff.magnitude, palmLen * 0.30f);
            Vector3 dir = diff.sqrMagnitude > 1e-6f ? diff / diff.magnitude : Vector3.up;

            Vector3 fwd = ProjectOntoPlane(dorsalNormal, dir, Vector3.forward);
            _thenarTransform.position = (basePt + tipPt) * 0.5f;
            _thenarTransform.rotation = Quaternion.LookRotation(fwd, dir);
            _thenarTransform.localScale = new Vector3(palmLen * 0.30f, len * 1.05f, palmLen * 0.25f);
        }

        private void UpdateFingers(Vector3 dorsalNormal, float palmLen)
        {
            for (int i = 0; i < 15; i++)
            {
                int fingerIdx = i / 3;
                int segIdx = i % 3;
                int idxA = FingerSegmentPairs[i][0];
                int idxB = FingerSegmentPairs[i][1];

                Vector3 a = _renderJoints[idxA];
                Vector3 b = _renderJoints[idxB];
                Vector3 diff = b - a;
                float len = diff.magnitude;

                if (segIdx == 2 && len > 1e-4f)
                {
                    // Extend fingertip slightly past distal landmark for natural silhouette
                    b += (diff / len) * (palmLen * 0.045f);
                    diff = b - a;
                    len = diff.magnitude;
                }

                Vector3 dir = len > 1e-5f ? diff / len : Vector3.up;
                Vector3 fwd = ProjectOntoPlane(dorsalNormal, dir, Vector3.forward);

                float baseRadius = palmLen * SegmentRadiusFactor[segIdx] * FingerBaseScale[fingerIdx];
                float width = baseRadius * 2.0f;
                float depth = baseRadius * 1.78f;

                Transform segTf = _phalanxTransforms[i];
                segTf.position = (a + b) * 0.5f;
                segTf.rotation = Quaternion.LookRotation(fwd, dir);
                segTf.localScale = new Vector3(width, Mathf.Max(len, 0.004f), depth);

                int knuckleJoint = KnuckleJointIndices[i];
                float knuckleRadius = baseRadius * 0.96f;
                Transform knuckleTf = _knuckleTransforms[i];
                knuckleTf.position = _renderJoints[knuckleJoint];
                knuckleTf.rotation = segTf.rotation;
                knuckleTf.localScale = new Vector3(knuckleRadius * 1.04f, knuckleRadius * 0.98f, knuckleRadius * 0.94f);
            }
        }

        private void UpdateDorsalRuneStrips(
            Vector3 p0,
            Vector3 p5,
            Vector3 p9,
            Vector3 p17,
            Vector3 dorsalNormal,
            float palmLen)
        {
            Vector3 lift = dorsalNormal * (palmLen * 0.165f);
            Vector3 centerStart = Vector3.Lerp(p0, p9, 0.18f) + lift;
            Vector3 centerEnd = Vector3.Lerp(p0, p9, 0.78f) + lift;
            PlaceRuneStrip(_dorsalRuneStrips[0], centerStart, centerEnd, dorsalNormal, palmLen * 0.048f, palmLen * 0.022f);

            Vector3 vOrigin = Vector3.Lerp(p0, p9, 0.34f) + lift;
            Vector3 leftTarget = Vector3.Lerp(p0, p5, 0.80f) + lift;
            Vector3 rightTarget = Vector3.Lerp(p0, p17, 0.80f) + lift;
            PlaceRuneStrip(_dorsalRuneStrips[1], vOrigin, leftTarget, dorsalNormal, palmLen * 0.036f, palmLen * 0.018f);
            PlaceRuneStrip(_dorsalRuneStrips[2], vOrigin, rightTarget, dorsalNormal, palmLen * 0.036f, palmLen * 0.018f);
        }

        private void UpdateForearmAndSleeve(
            Camera cam,
            Vector3 wristPos,
            Vector3 dorsalNormal,
            Vector3 anchorLocalOffset,
            float palmLen)
        {
            Vector3 sideAnchorLocal = new Vector3(
                _isRightHand ? Mathf.Abs(anchorLocalOffset.x) : -Mathf.Abs(anchorLocalOffset.x),
                anchorLocalOffset.y,
                anchorLocalOffset.z);

            // Gently follow wrist sweep so the elbow anchor feels attached to the player's shoulder
            Vector3 wristLocal = cam.transform.InverseTransformPoint(wristPos);
            sideAnchorLocal.x += wristLocal.x * 0.18f;
            sideAnchorLocal.y += wristLocal.y * 0.12f;

            Vector3 elbowPos = cam.transform.TransformPoint(sideAnchorLocal);
            Vector3 armVec = wristPos - elbowPos;
            float armLen = armVec.magnitude;
            Vector3 armDir = armLen > 1e-4f ? armVec / armLen : cam.transform.forward;

            // Twist forearm naturally using the palm's dorsal normal
            Vector3 armDorsal = ProjectOntoPlane(dorsalNormal, armDir, -cam.transform.forward);
            Quaternion armRot = Quaternion.LookRotation(armDorsal, armDir);

            // Glove gauntlet extends from wrist down toward cuff
            float gauntletLen = palmLen * 0.95f;
            Vector3 gauntletEnd = wristPos - armDir * gauntletLen;
            _gauntletTransform.position = (wristPos + gauntletEnd) * 0.5f;
            _gauntletTransform.rotation = armRot;
            _gauntletTransform.localScale = new Vector3(palmLen * 0.72f, gauntletLen, palmLen * 0.52f);

            // Twin YoRHa gold/white wrist cuff bands
            Vector3 cuffMainPos = wristPos - armDir * (palmLen * 0.86f);
            _cuffBandMain.position = cuffMainPos;
            _cuffBandMain.rotation = armRot;
            _cuffBandMain.localScale = new Vector3(palmLen * 0.64f, palmLen * 0.09f, palmLen * 0.48f);

            Vector3 cuffAccentPos = wristPos - armDir * (palmLen * 0.99f);
            _cuffBandAccent.position = cuffAccentPos;
            _cuffBandAccent.rotation = armRot;
            _cuffBandAccent.localScale = new Vector3(palmLen * 0.66f, palmLen * 0.032f, palmLen * 0.50f);

            // Jacket sleeve continues past the elbow anchor off-screen
            Vector3 sleeveStart = wristPos - armDir * (palmLen * 0.84f);
            Vector3 sleeveEnd = elbowPos - armDir * 0.16f;
            Vector3 sleeveSpan = sleeveStart - sleeveEnd;
            float sleeveLen = Mathf.Max(sleeveSpan.magnitude, palmLen * 1.4f);

            _sleeveTransform.position = (sleeveStart + sleeveEnd) * 0.5f;
            _sleeveTransform.rotation = armRot;
            _sleeveTransform.localScale = new Vector3(palmLen * 0.96f, sleeveLen, palmLen * 0.78f);

            // Dorsal sleeve seam rune strip
            Vector3 seamStart = sleeveStart - armDir * (palmLen * 0.14f) + armDorsal * (palmLen * 0.28f);
            Vector3 seamEnd = sleeveEnd + armDir * 0.08f + armDorsal * (palmLen * 0.36f);
            PlaceRuneStrip(_sleeveSeamStrip, seamStart, seamEnd, armDorsal, palmLen * 0.038f, palmLen * 0.020f);
        }

        private static void PlaceRuneStrip(
            Transform tf,
            Vector3 a,
            Vector3 b,
            Vector3 normalHint,
            float width,
            float thickness)
        {
            Vector3 diff = b - a;
            float len = diff.magnitude;
            if (len < 1e-5f) return;

            Vector3 dir = diff / len;
            Vector3 fwd = ProjectOntoPlane(normalHint, dir, Vector3.forward);
            tf.position = (a + b) * 0.5f;
            tf.rotation = Quaternion.LookRotation(fwd, dir);
            tf.localScale = new Vector3(width, len, thickness);
        }

        private static Vector3 ProjectOntoPlane(Vector3 vec, Vector3 planeNormal, Vector3 fallback)
        {
            Vector3 proj = vec - planeNormal * Vector3.Dot(vec, planeNormal);
            if (proj.sqrMagnitude > 1e-6f) return proj.normalized;

            Vector3 fb = fallback - planeNormal * Vector3.Dot(fallback, planeNormal);
            if (fb.sqrMagnitude > 1e-6f) return fb.normalized;

            Vector3 alt = Mathf.Abs(planeNormal.y) < 0.9f ? Vector3.up : Vector3.right;
            return Vector3.Cross(planeNormal, alt).normalized;
        }

        private static Material CreateOpaqueUrpLitMaterial(
            Color baseColor,
            float smoothness,
            float metallic,
            Color? emission = null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Sprites/Default");

            var mat = new Material(shader) { color = baseColor };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 0f);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 1f);
            mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Geometry;

            if (emission.HasValue && mat.HasProperty(EmissionColorId))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor(EmissionColorId, emission.Value);
            }

            return mat;
        }

        private static Mesh CreatePalmMesh(bool isRightHand, out Vector3[] vertices)
        {
            var mesh = new Mesh { name = "ProceduralPalmMesh" };
            mesh.MarkDynamic();

            vertices = new Vector3[20];
            // 0..5: outer rim, 6..11: dorsal rim, 12..17: palmar rim, 18: dorsal center, 19: palmar center
            var tris = new List<int>(108);

            void AddTri(int a, int b, int c)
            {
                if (isRightHand)
                {
                    tris.Add(a);
                    tris.Add(b);
                    tris.Add(c);
                }
                else
                {
                    tris.Add(a);
                    tris.Add(c);
                    tris.Add(b);
                }
            }

            for (int i = 0; i < 6; i++)
            {
                int next = (i + 1) % 6;

                // Dorsal fan
                AddTri(18, 6 + i, 6 + next);
                // Dorsal bevel
                AddTri(6 + i, i, next);
                AddTri(6 + i, next, 6 + next);
                // Palmar bevel
                AddTri(i, 12 + i, 12 + next);
                AddTri(i, 12 + next, next);
                // Palmar fan
                AddTri(19, 12 + next, 12 + i);
            }

            mesh.vertices = vertices;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateTaperedCapsuleMesh(float bottomRadius, float topRadius, int radialSegments, int capRings)
        {
            var mesh = new Mesh { name = "TaperedCapsuleMesh" };
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var tris = new List<int>();

            float capScale = 0.14f;
            int ringStride = radialSegments + 1;

            void AddRing(float y, float r, float nyScale)
            {
                for (int s = 0; s <= radialSegments; s++)
                {
                    float angle = (s / (float)radialSegments) * Mathf.PI * 2f;
                    float ca = Mathf.Cos(angle);
                    float sa = Mathf.Sin(angle);
                    verts.Add(new Vector3(ca * r, y, sa * r));
                    Vector3 n = new Vector3(ca, nyScale, sa).normalized;
                    norms.Add(n);
                }
            }

            // Bottom hemisphere (pole -> equator at -0.5)
            for (int r = 0; r <= capRings; r++)
            {
                float phi = Mathf.Lerp(-Mathf.PI * 0.5f, 0f, r / (float)capRings);
                float ringR = Mathf.Cos(phi) * bottomRadius;
                float y = -0.5f + Mathf.Sin(phi) * (bottomRadius * capScale);
                AddRing(y, ringR, Mathf.Sin(phi));
            }

            // Top hemisphere (equator at +0.5 -> pole)
            for (int r = 0; r <= capRings; r++)
            {
                float phi = Mathf.Lerp(0f, Mathf.PI * 0.5f, r / (float)capRings);
                float ringR = Mathf.Cos(phi) * topRadius;
                float y = 0.5f + Mathf.Sin(phi) * (topRadius * capScale);
                AddRing(y, ringR, Mathf.Sin(phi));
            }

            int totalRings = (capRings + 1) * 2;
            for (int r = 0; r < totalRings - 1; r++)
            {
                int rowA = r * ringStride;
                int rowB = (r + 1) * ringStride;
                for (int s = 0; s < radialSegments; s++)
                {
                    int i0 = rowA + s;
                    int i1 = rowB + s;
                    int i2 = rowA + s + 1;
                    int i3 = rowB + s + 1;

                    tris.Add(i0);
                    tris.Add(i1);
                    tris.Add(i2);

                    tris.Add(i1);
                    tris.Add(i3);
                    tris.Add(i2);
                }
            }

            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateCylinderMesh(int radialSegments)
        {
            var mesh = new Mesh { name = "TrimBandMesh" };
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var tris = new List<int>();
            int ringStride = radialSegments + 1;

            for (int r = 0; r < 2; r++)
            {
                float y = r == 0 ? -0.5f : 0.5f;
                for (int s = 0; s <= radialSegments; s++)
                {
                    float angle = (s / (float)radialSegments) * Mathf.PI * 2f;
                    float ca = Mathf.Cos(angle);
                    float sa = Mathf.Sin(angle);
                    verts.Add(new Vector3(ca * 0.5f, y, sa * 0.5f));
                    norms.Add(new Vector3(ca, 0f, sa));
                }
            }

            for (int s = 0; s < radialSegments; s++)
            {
                int i0 = s;
                int i1 = ringStride + s;
                int i2 = s + 1;
                int i3 = ringStride + s + 1;

                tris.Add(i0);
                tris.Add(i1);
                tris.Add(i2);

                tris.Add(i1);
                tris.Add(i3);
                tris.Add(i2);
            }

            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateSphereMesh(int radialSegments, int latRings)
        {
            var mesh = new Mesh { name = "KnuckleSphereMesh" };
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var tris = new List<int>();
            int ringStride = radialSegments + 1;

            for (int r = 0; r <= latRings; r++)
            {
                float phi = Mathf.Lerp(-Mathf.PI * 0.5f, Mathf.PI * 0.5f, r / (float)latRings);
                float cosPhi = Mathf.Cos(phi);
                float sinPhi = Mathf.Sin(phi);
                for (int s = 0; s <= radialSegments; s++)
                {
                    float theta = (s / (float)radialSegments) * Mathf.PI * 2f;
                    Vector3 n = new Vector3(cosPhi * Mathf.Cos(theta), sinPhi, cosPhi * Mathf.Sin(theta));
                    verts.Add(n * 0.5f);
                    norms.Add(n);
                }
            }

            for (int r = 0; r < latRings; r++)
            {
                int rowA = r * ringStride;
                int rowB = (r + 1) * ringStride;
                for (int s = 0; s < radialSegments; s++)
                {
                    int i0 = rowA + s;
                    int i1 = rowB + s;
                    int i2 = rowA + s + 1;
                    int i3 = rowB + s + 1;

                    tris.Add(i0);
                    tris.Add(i1);
                    tris.Add(i2);

                    tris.Add(i1);
                    tris.Add(i3);
                    tris.Add(i2);
                }
            }

            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
