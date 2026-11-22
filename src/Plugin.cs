using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace TreesHateYouCamera
{
    public enum CameraMode { Auto, ThirdPerson, FirstPerson }

    [BepInPlugin(Guid, "Trees Hate You Camera Modes", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "local.treeshateyou.cameramodes";
        public const string Version = "1.0.0"; // keep in step with <Version> in the .csproj

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        // Config
        internal ConfigEntry<Key> cycleKey;
        internal ConfigEntry<float> yawSpeed, pitchSpeed, mouseSensitivity;
        internal ConfigEntry<bool> invertY;
        internal ConfigEntry<float> blendTime;
        internal ConfigEntry<bool> noDof;
        internal ConfigEntry<float> tpDistance, tpPivotHeight, tpFov, tpMinPitch, tpMaxPitch;
        internal ConfigEntry<float> fpEyeOffset, fpFov, fpMaxPitch, fpTransitionTime;
        internal ConfigEntry<bool> fpHidePlayer, fpFaceView;

        // State
        internal CameraMode mode = CameraMode.Auto;
        internal float yaw, pitch;
        internal bool ourCameraLive;

        private GameObject camObj;
        internal CinemachineCamera vcam;
        private PlayerController player;
        private float tpCurrentDistance;
        private int collisionMask;

        private readonly Dictionary<Renderer, ShadowCastingMode> hiddenRenderers = new Dictionary<Renderer, ShadowCastingMode>();
        private float hideRescanTimer;

        private string toast;
        private float toastUntil;
        private GUIStyle toastStyle;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            cycleKey = Config.Bind("Controls", "CycleKey", Key.F5, "Keyboard key that cycles camera modes (R3 on a gamepad always works).");
            yawSpeed = Config.Bind("Controls", "YawSpeed", 180f, "Horizontal look speed, degrees/second at full right stick.");
            pitchSpeed = Config.Bind("Controls", "PitchSpeed", 120f, "Vertical look speed, degrees/second at full right stick.");
            mouseSensitivity = Config.Bind("Controls", "MouseSensitivity", 0.15f, "Degrees per pixel when looking with the mouse (hold the right mouse button).");
            invertY = Config.Bind("Controls", "InvertY", false, "Invert vertical look.");
            noDof = Config.Bind("General", "DisableDepthOfField", true, "Turn off the game's depth-of-field blur while the mod camera is on (it's tuned for the far top-down camera).");
            blendTime = Config.Bind("General", "BlendTime", 1f, "Seconds to blend between the game's camera and the mod's (0 = instant).");

            tpDistance = Config.Bind("ThirdPerson", "Distance", 6f, "Camera distance from the player.");
            tpPivotHeight = Config.Bind("ThirdPerson", "PivotHeight", 1.6f, "Height above the player's feet that the camera orbits.");
            tpFov = Config.Bind("ThirdPerson", "FieldOfView", 55f, "Vertical field of view.");
            tpMinPitch = Config.Bind("ThirdPerson", "MinPitch", -30f, "Lowest pitch (negative = looking up).");
            tpMaxPitch = Config.Bind("ThirdPerson", "MaxPitch", 80f, "Highest pitch (positive = looking down).");

            fpEyeOffset = Config.Bind("FirstPerson", "EyeHeightOffset", 0f, "Added to the eye height (negative = lower).");
            fpFov = Config.Bind("FirstPerson", "FieldOfView", 70f, "Vertical field of view.");
            fpMaxPitch = Config.Bind("FirstPerson", "MaxPitch", 80f, "Max look up/down angle.");
            fpTransitionTime = Config.Bind("FirstPerson", "TransitionTime", 0.6f, "Seconds to move in from 3rd to 1st person (0 = instant).");
            fpHidePlayer = Config.Bind("FirstPerson", "HidePlayerModel", true, "Hide the player model (its shadow stays). Held axes stay visible.");
            fpFaceView = Config.Bind("FirstPerson", "FaceView", true, "The character always faces where you look, so chopping and interacting hit what you're looking at.");

            Stereo.Init(Config);

            var harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(Patches));
            harmony.PatchAll(typeof(MenuPatches));
            Patches.InstallBlendOverride();

            var runnerObj = new GameObject("TreesHateYouCamera_Runner") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(runnerObj);
            runnerObj.AddComponent<Runner>();
            Log.LogInfo("Trees Hate You Camera Modes loaded. R3 / " + cycleKey.Value + " cycles auto -> 3rd person -> 1st person.");
        }

        // ---------- Update loop ----------

        internal void Tick()
        {
            CheckConfigReload();
            Stereo.Tick();

            PlayerController p = PlayerController.instance;
            if (p != null && !p.isActiveAndEnabled) p = null; // e.g. turned into a tree
            if (p != player)
            {
                RestorePlayerRenderers();
                player = p;
                eyeOwner = null;
                if (player != null) BuildCollisionMask();
            }

            GameManager gm = GameManager.instance;
            if (player == null || gm == null || gm.cineCam == null)
            {
                SetOurCameraLive(false);
                return;
            }

            EnsureCamera();
            bool paused = gm.pauseMenu != null && gm.pauseMenu.showing;

            if (!paused && CyclePressed()) CycleMode();

            // Only take over when the game's own follow camera would be showing; any other camera
            // (item close-up, fishing, cutscenes) wins as it does in the unmodded game.
            bool gameCamOnTop = TopGameCamera() == gm.cineCam;
            SetOurCameraLive(mode != CameraMode.Auto && gameCamOnTop);
            UpdateNoDofVolume();

            if (ourCameraLive && !paused) ReadLook();
            ClampPitch();
            yaw = Mathf.Repeat(yaw, 360f);

            UpdateEyeHeight();
            float tp = TransitionProgress();
            if (vcam != null)
            {
                float fov = mode == CameraMode.FirstPerson ? Mathf.Lerp(transitionFromFov, fpFov.Value, tp) : tpFov.Value;
                vcam.Lens.FieldOfView = fov;
                vcam.Lens.NearClipPlane = mode == CameraMode.FirstPerson ? 0.05f : 0.1f;
            }

            bool shouldHide = ourCameraLive && mode == CameraMode.FirstPerson && fpHidePlayer.Value && tp >= 0.85f;
            if (shouldHide)
            {
                hideRescanTimer -= Time.unscaledDeltaTime;
                if (hideRescanTimer <= 0f) { hideRescanTimer = 0.5f; HidePlayerRenderers(); }
            }
            else if (hiddenRenderers.Count > 0) RestorePlayerRenderers();
        }

        private bool CyclePressed()
        {
            var kb = Keyboard.current;
            if (kb != null && cycleKey.Value != Key.None && kb[cycleKey.Value].wasPressedThisFrame) return true;
            foreach (var pad in Gamepad.all)
                if (pad.rightStickButton.wasPressedThisFrame)
                {
                    Log.LogInfo("R3 pressed on " + pad.displayName + " (" + pad.layout + ", id " + pad.deviceId + ")");
                    return true;
                }
            return false;
        }

        private void ReadLook()
        {
            Vector2 stick = Vector2.zero;
            foreach (var pad in Gamepad.all)
            {
                Vector2 v = pad.rightStick.ReadValue();
                if (v.sqrMagnitude > stick.sqrMagnitude) stick = v;
            }
            float dt = Time.deltaTime;
            float dyaw = stick.x * yawSpeed.Value * dt;
            float dpitch = (invertY.Value ? stick.y : -stick.y) * pitchSpeed.Value * dt;

            var mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 d = mouse.delta.ReadValue() * mouseSensitivity.Value;
                dyaw += d.x;
                dpitch += invertY.Value ? d.y : -d.y;
            }
            yaw += dyaw;
            pitch += dpitch;
        }

        /// The camera Cinemachine would show if ours weren't there: the first active vcam that isn't ours
        /// (the list is sorted by priority, then most recently activated).
        private CinemachineVirtualCameraBase TopGameCamera()
        {
            int n = CinemachineCore.VirtualCameraCount;
            for (int i = 0; i < n; i++)
            {
                var c = CinemachineCore.GetVirtualCamera(i);
                if (c == null || c == vcam) continue;
                return c;
            }
            return null;
        }

        private void CycleMode()
        {
            CameraMode prev = mode;
            mode = (CameraMode)(((int)mode + 1) % 3);

            if (prev == CameraMode.Auto)
            {
                // Start from where the game camera is looking, so there's no snap.
                Camera main = Camera.main;
                if (main != null)
                {
                    Vector3 e = main.transform.rotation.eulerAngles;
                    yaw = e.y;
                    pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, e.x), tpMinPitch.Value, tpMaxPitch.Value);
                }
                tpCurrentDistance = tpDistance.Value;
            }

            if (prev == CameraMode.ThirdPerson && mode == CameraMode.FirstPerson) BeginTransition();
            else { transitioning = false; transitionFromFov = fpFov.Value; }

            ShowToast("camera: " + ModeName(mode));
            Log.LogInfo("Camera mode -> " + mode);
        }

        private static string ModeName(CameraMode m)
        {
            switch (m)
            {
                case CameraMode.ThirdPerson: return "3rd person";
                case CameraMode.FirstPerson: return "1st person";
                default: return "auto";
            }
        }

        private void ClampPitch()
        {
            if (mode == CameraMode.FirstPerson) pitch = Mathf.Clamp(pitch, -fpMaxPitch.Value, fpMaxPitch.Value);
            else pitch = Mathf.Clamp(pitch, tpMinPitch.Value, tpMaxPitch.Value);
        }

        /// The yaw the left stick moves relative to, or null for the game's own world-relative movement.
        internal float? MoveYaw()
        {
            if (mode == CameraMode.Auto || player == null) return null;
            Camera main = Camera.main;
            return main != null ? main.transform.eulerAngles.y : yaw;
        }

        // ---------- Camera object ----------

        private void EnsureCamera()
        {
            if (camObj != null) return;
            camObj = new GameObject("TreesHateYouCamera_VCam");
            DontDestroyOnLoad(camObj);
            camObj.SetActive(false);
            vcam = camObj.AddComponent<CinemachineCamera>();
            vcam.Priority = 1000;
            var gm = GameManager.instance;
            if (gm != null && gm.cineCam != null) vcam.Lens = gm.cineCam.Lens;
            vcam.Lens.FarClipPlane = Mathf.Max(vcam.Lens.FarClipPlane, 1000f);
            camObj.AddComponent<ModeCameraExtension>();
        }

        private void SetOurCameraLive(bool live)
        {
            if (camObj == null) { ourCameraLive = false; return; }
            if (live == ourCameraLive && camObj.activeSelf == live) return;
            if (live && player != null)
            {
                vcam.Follow = player.transform;
                ComputePose(out Vector3 pos, out Quaternion rot);
                camObj.transform.SetPositionAndRotation(pos, rot);
            }
            camObj.SetActive(live);
            ourCameraLive = live;
        }

        private void BuildCollisionMask()
        {
            // Everything except the player's own layers (body, ragdoll, held things).
            int mask = Physics.DefaultRaycastLayers;
            Transform root = player.transform.parent != null ? player.transform.parent : player.transform;
            foreach (var c in root.GetComponentsInChildren<Collider>(true)) mask &= ~(1 << c.gameObject.layer);
            mask &= ~(1 << player.gameObject.layer);
            collisionMask = mask;
        }

        // ---------- Depth of field ----------
        // The game's post-processing focuses depth of field for its far, high camera, which blurs
        // everything near our camera. A top-priority global volume turns it off while ours is live.

        private UnityEngine.Rendering.Volume noDofVolume;

        private void UpdateNoDofVolume()
        {
            if (noDofVolume == null)
            {
                var go = new GameObject("TreesHateYouCamera_NoDOF");
                DontDestroyOnLoad(go);
                noDofVolume = go.AddComponent<UnityEngine.Rendering.Volume>();
                noDofVolume.isGlobal = true;
                noDofVolume.priority = 10000f;
                var profile = ScriptableObject.CreateInstance<UnityEngine.Rendering.VolumeProfile>();
                var dof = profile.Add<UnityEngine.Rendering.Universal.DepthOfField>(true);
                dof.mode.value = UnityEngine.Rendering.Universal.DepthOfFieldMode.Off;
                dof.mode.overrideState = true;
                noDofVolume.sharedProfile = profile;
                noDofVolume.weight = 0f;
            }
            Camera main = Camera.main;
            bool blending = main != null && GameManager.instance != null && GameManager.instance.cineBrain != null
                            && GameManager.instance.cineBrain.IsBlending && CinemachineCore.IsLiveInBlend(vcam);
            noDofVolume.weight = (ourCameraLive || blending) && noDof.Value ? 1f : 0f;
        }

        // ---------- Pose ----------

        private PlayerController eyeOwner;
        private Transform headBone;
        private float fpEyeHeight = -1f;

        private float Feet => player.col != null ? player.col.bounds.min.y : player.transform.position.y;

        private void UpdateEyeHeight()
        {
            if (player == null) return;
            if (eyeOwner != player)
            {
                eyeOwner = player;
                headBone = player.anim != null && player.anim.isHuman ? player.anim.GetBoneTransform(HumanBodyBones.Head) : null;
                fpEyeHeight = -1f;
            }
            float target = headBone != null ? headBone.position.y + 0.12f - Feet : 1.6f;
            if (fpEyeHeight < 0f) fpEyeHeight = target;
            else fpEyeHeight = Mathf.Lerp(fpEyeHeight, target, 1f - Mathf.Exp(-6f * Time.deltaTime));
        }

        // 3rd -> 1st person transition (one vcam, so Cinemachine can't blend it).
        private bool transitioning;
        private float transitionStart;
        private Vector3 transitionFromOffset;
        private Quaternion transitionFromRot;
        private float transitionFromFov = 70f;

        private float TransitionProgress()
        {
            if (!transitioning) return 1f;
            float t = (Time.unscaledTime - transitionStart) / Mathf.Max(0.01f, fpTransitionTime.Value);
            if (t >= 1f) { transitioning = false; return 1f; }
            return t * t * (3f - 2f * t);
        }

        private void BeginTransition()
        {
            Camera main = Camera.main;
            if (main == null || player == null || !ourCameraLive || fpTransitionTime.Value <= 0f) { transitioning = false; transitionFromFov = fpFov.Value; return; }
            transitionFromOffset = main.transform.position - player.transform.position;
            transitionFromRot = main.transform.rotation;
            transitionFromFov = main.fieldOfView;
            transitionStart = Time.unscaledTime;
            transitioning = true;
        }

        internal void ComputePose(out Vector3 pos, out Quaternion rot)
        {
            ComputeTargetPose(out pos, out rot);
            if (!transitioning || player == null) return;
            float t = TransitionProgress();
            pos = Vector3.Lerp(player.transform.position + transitionFromOffset, pos, t);
            rot = Quaternion.Slerp(transitionFromRot, rot, t);
        }

        private void ComputeTargetPose(out Vector3 pos, out Quaternion rot)
        {
            rot = Quaternion.Euler(pitch, yaw, 0f);
            if (player == null) { pos = camObj != null ? camObj.transform.position : Vector3.zero; return; }

            Vector3 basePos = player.transform.position;
            basePos.y = Feet;

            if (mode == CameraMode.FirstPerson)
            {
                Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                pos = basePos + Vector3.up * (fpEyeHeight + fpEyeOffset.Value) + fwd * 0.12f;
                return;
            }

            Vector3 pivot = basePos + Vector3.up * tpPivotHeight.Value;
            Vector3 back = rot * Vector3.back;
            float want = tpDistance.Value;
            const float radius = 0.25f;
            float allowed = want;
            if (Physics.SphereCast(pivot, radius, back, out RaycastHit hit, want, collisionMask, QueryTriggerInteraction.Ignore))
                allowed = Mathf.Max(0.4f, hit.distance - 0.05f);

            // Pull in at once when blocked; ease back out when clear.
            if (allowed < tpCurrentDistance || tpCurrentDistance <= 0f) tpCurrentDistance = allowed;
            else tpCurrentDistance = Mathf.MoveTowards(tpCurrentDistance, allowed, 6f * Time.deltaTime);

            pos = pivot + back * tpCurrentDistance;
        }

        /// 1st person with FaceView: the character turns to where you look (called after the game's movement).
        internal void FaceView(PlayerController pc)
        {
            if (!fpFaceView.Value || mode != CameraMode.FirstPerson || !ourCameraLive || pc != player) return;
            if (pc.blocked || pc.dead || Patches.IsLaddering(pc)) return;
            pc.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }

        // ---------- First-person model hiding ----------

        private void HidePlayerRenderers()
        {
            if (player == null) return;
            foreach (var r in player.GetComponentsInChildren<Renderer>(true))
            {
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
                if (hiddenRenderers.ContainsKey(r)) continue;
                if (player.axeHoldPos != null && r.transform.IsChildOf(player.axeHoldPos)) continue; // keep the held axe
                hiddenRenderers[r] = r.shadowCastingMode;
                r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
        }

        private void RestorePlayerRenderers()
        {
            foreach (var kv in hiddenRenderers)
                if (kv.Key != null) kv.Key.shadowCastingMode = kv.Value;
            hiddenRenderers.Clear();
            hideRescanTimer = 0f;
        }

        // ---------- Config reload ----------

        private float configCheckTimer;
        private DateTime configWriteTime;

        internal void MarkConfigSavedByUs()
        {
            try { configWriteTime = System.IO.File.GetLastWriteTimeUtc(Config.ConfigFilePath); } catch { }
        }

        private void CheckConfigReload()
        {
            configCheckTimer -= Time.unscaledDeltaTime;
            if (configCheckTimer > 0f) return;
            configCheckTimer = 1f;
            try
            {
                var t = System.IO.File.GetLastWriteTimeUtc(Config.ConfigFilePath);
                if (configWriteTime == default(DateTime)) { configWriteTime = t; return; }
                if (t == configWriteTime) return;
                configWriteTime = t;
                Config.Reload();
                ShowToast("camera settings reloaded");
                Log.LogInfo("Config reloaded.");
            }
            catch (Exception e) { Log.LogWarning("Config reload failed: " + e.Message); }
        }

        // ---------- Toast ----------

        internal void ShowToast(string text)
        {
            toast = text;
            toastUntil = Time.unscaledTime + 1.5f;
        }

        internal void DrawGUI()
        {
            if (toast == null || Time.unscaledTime > toastUntil) return;
            if (toastStyle == null) toastStyle = new GUIStyle(GUI.skin.label) { fontSize = 28, alignment = TextAnchor.UpperCenter };
            if (Stereo.Active)
            {
                Matrix4x4 saved = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(0.5f, 1f, 1f));
                DrawToast();
                GUI.matrix = Matrix4x4.TRS(new Vector3(Screen.width * 0.5f, 0f, 0f), Quaternion.identity, new Vector3(0.5f, 1f, 1f));
                DrawToast();
                GUI.matrix = saved;
            }
            else DrawToast();
        }

        private void DrawToast()
        {
            var rect = new Rect(0f, Screen.height * 0.06f, Screen.width, 50f);
            toastStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
            GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), toast, toastStyle);
            toastStyle.normal.textColor = Color.white;
            GUI.Label(rect, toast, toastStyle);
        }
    }

    internal class Runner : MonoBehaviour
    {
        private void Update()
        {
            try { Plugin.Instance?.Tick(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        private void OnGUI() => Plugin.Instance?.DrawGUI();
    }

    /// Drives our vcam's pose inside the Cinemachine pipeline, in step with the brain.
    public class ModeCameraExtension : CinemachineExtension
    {
        protected override void PostPipelineStageCallback(CinemachineVirtualCameraBase vcam, CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
        {
            if (stage != CinemachineCore.Stage.Body) return;
            var plugin = Plugin.Instance;
            if (plugin == null) return;
            plugin.ComputePose(out Vector3 pos, out Quaternion rot);
            state.RawPosition = pos;
            state.RawOrientation = rot;
        }
    }
}
