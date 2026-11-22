using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace TreesHateYouCamera
{
    public enum StereoMode { Off, HalfSBS }

    /// Half side-by-side stereo for URP.
    ///
    /// While on:
    ///  - the main camera (driven by Cinemachine as usual) renders the LEFT eye into a screen-sized
    ///    texture, and a copy of it renders the RIGHT eye into a second one. Each eye is a full,
    ///    normal URP render (post-processing, outlines...), moved sideways with an off-axis projection
    ///    so the player sits at screen depth;
    ///  - "Screen Space - Overlay" canvases (HUD, dialogue, menus, fades) are moved onto a UI camera
    ///    that draws them into a transparent screen-sized texture, so their layout doesn't change;
    ///  - a top-most overlay canvas shows each eye squeezed into its half, with the UI over both.
    internal static class Stereo
    {
        internal static ConfigEntry<StereoMode> mode;
        internal static ConfigEntry<float> depth, convergence;
        internal static ConfigEntry<bool> swapEyes;
        internal static ConfigEntry<Key> toggleKey;

        internal static bool On => mode != null && mode.Value == StereoMode.HalfSBS;
        internal static bool Active { get; private set; }

        private static Camera main;              // the camera we're splitting
        private static Camera rightCam, uiCam;
        private static RenderTexture eyeL, eyeR, uiTex;
        private static GameObject presenter;
        private static RawImage leftEyeImg, rightEyeImg, leftUiImg, rightUiImg;
        private static readonly List<Canvas> converted = new List<Canvas>();
        private static readonly Dictionary<Canvas, Camera> convertedFromCamera = new Dictionary<Canvas, Camera>();
        private static float rescanTimer;
        private static bool failed;

        internal static void Init(ConfigFile config)
        {
            mode = config.Bind("Stereo3D", "Mode", StereoMode.Off, "Off or HalfSBS (half side-by-side 3D).");
            depth = config.Bind("Stereo3D", "Depth", 0.035f, "Strength of the 3D: eye separation as a fraction of the convergence distance.");
            convergence = config.Bind("Stereo3D", "Convergence", 0f, "Distance that appears at screen depth. 0 = the distance to the player.");
            swapEyes = config.Bind("Stereo3D", "SwapEyes", false, "Swap left/right images (if depth looks inside-out).");
            toggleKey = config.Bind("Stereo3D", "ToggleKey", Key.F8, "Keyboard key that turns 3D on and off.");
            mode.SettingChanged += (_, __) => failed = false;
            Application.onBeforeRender += OnBeforeRender;
        }

        internal static void SetMode(StereoMode m)
        {
            mode.Value = m;
            Plugin.Instance?.MarkConfigSavedByUs();
        }

        internal static void Tick()
        {
            var kb = Keyboard.current;
            if (kb != null && toggleKey.Value != Key.None && kb[toggleKey.Value].wasPressedThisFrame)
            {
                SetMode(On ? StereoMode.Off : StereoMode.HalfSBS);
                Plugin.Instance?.ShowToast("3d: " + (On ? "on" : "off"));
            }

            if (!On || failed) { if (Active) Stop(); return; }

            Camera cam = Camera.main;
            if (cam == null || IsOurs(cam)) { if (Active) Stop(); return; }
            if (cam != main) { if (Active) Stop(); main = cam; }

            try
            {
                if (!Active) Start();
                rescanTimer -= Time.unscaledDeltaTime;
                if (rescanTimer <= 0f) { rescanTimer = 0.5f; ConvertCanvases(); }
                EnsureTextures();
            }
            catch (Exception e) { Fail(e); }
        }

        private static bool IsOurs(Camera c) => c == rightCam || c == uiCam;

        private static void Fail(Exception e)
        {
            Plugin.Log.LogError("3D failed, turning it off for this session (toggle 3D to retry): " + e);
            failed = true;
            Stop();
        }

        // ---------- Setup / teardown ----------

        private static void Start()
        {
            Plugin.Log.LogInfo("3D on (camera " + main.name + ")");
            var rgo = new GameObject("TreesHateYouCamera_RightEye");
            UnityEngine.Object.DontDestroyOnLoad(rgo);
            rightCam = rgo.AddComponent<Camera>();
            rightCam.enabled = true;
            rgo.AddComponent<UniversalAdditionalCameraData>();

            var ugo = new GameObject("TreesHateYouCamera_UICamera");
            UnityEngine.Object.DontDestroyOnLoad(ugo);
            ugo.transform.position = new Vector3(0f, -10000f, 0f);
            uiCam = ugo.AddComponent<Camera>();
            uiCam.clearFlags = CameraClearFlags.SolidColor;
            uiCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            // All layers: the game's canvases aren't all on "UI". The camera sits far below the world
            // with a short far plane, so only the canvases placed in front of it are drawn.
            uiCam.cullingMask = ~0;
            uiCam.orthographic = true;
            uiCam.nearClipPlane = 0.1f;
            uiCam.farClipPlane = 200f;
            uiCam.depth = 100f;
            uiCam.allowHDR = false;
            uiCam.allowMSAA = false;
            var uData = ugo.AddComponent<UniversalAdditionalCameraData>();
            uData.renderPostProcessing = false;
            uData.antialiasing = AntialiasingMode.None;
            uData.renderShadows = false;

            BuildPresenter();
            EnsureTextures();
            ConvertCanvases();
            Active = true;
            LogSetup();
        }

        private static void Stop()
        {
            Active = false;
            Plugin.Log.LogInfo("3D off");
            if (main != null)
            {
                main.targetTexture = null;
                main.ResetWorldToCameraMatrix();
                main.ResetProjectionMatrix();
            }
            RestoreCanvases();
            if (presenter != null) UnityEngine.Object.Destroy(presenter);
            if (rightCam != null) UnityEngine.Object.Destroy(rightCam.gameObject);
            if (uiCam != null) UnityEngine.Object.Destroy(uiCam.gameObject);
            presenter = null; rightCam = null; uiCam = null;
            Release(ref eyeL); Release(ref eyeR); Release(ref uiTex);
            main = null;
        }

        private static void Release(ref RenderTexture rt)
        {
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); rt = null; }
        }

        private static void EnsureTextures()
        {
            int w = Screen.width, h = Screen.height;
            if (w <= 0 || h <= 0) return;
            if (eyeL != null && eyeL.width == w && eyeL.height == h) return;
            Release(ref eyeL); Release(ref eyeR); Release(ref uiTex);
            eyeL = NewTexture("TreesHateYouCamera_EyeL", w, h, 24);
            eyeR = NewTexture("TreesHateYouCamera_EyeR", w, h, 24);
            uiTex = NewTexture("TreesHateYouCamera_UI", w, h, 24);
            leftEyeImg.texture = eyeL;
            rightEyeImg.texture = eyeR;
            leftUiImg.texture = uiTex;
            rightUiImg.texture = uiTex;
            uiCam.targetTexture = uiTex;
        }

        private static RenderTexture NewTexture(string name, int w, int h, int depthBits)
        {
            var rt = new RenderTexture(w, h, depthBits, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { name = name, filterMode = FilterMode.Bilinear };
            rt.Create();
            return rt;
        }

        private static void BuildPresenter()
        {
            presenter = new GameObject("TreesHateYouCamera_SBS");
            UnityEngine.Object.DontDestroyOnLoad(presenter);
            var canvas = presenter.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32767;
            leftEyeImg = AddHalf("LeftEye", 0f);
            leftUiImg = AddHalf("LeftUI", 0f);
            rightEyeImg = AddHalf("RightEye", 0.5f);
            rightUiImg = AddHalf("RightUI", 0.5f);
        }

        private static RawImage AddHalf(string name, float x)
        {
            var go = new GameObject(name);
            go.transform.SetParent(presenter.transform, false);
            var img = go.AddComponent<RawImage>();
            img.raycastTarget = false;
            var rt = img.rectTransform;
            rt.anchorMin = new Vector2(x, 0f);
            rt.anchorMax = new Vector2(x + 0.5f, 1f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return img;
        }

        private static void LogSetup()
        {
            try
            {
                Plugin.Log.LogInfo("3D: UI layer " + LayerMask.NameToLayer("UI") + ", ui camera mask " + uiCam.cullingMask + ", canvases moved: "
                    + string.Join(", ", converted.ConvertAll(c => c.name + (c.gameObject.activeInHierarchy ? "" : " (inactive)")).ToArray()));
                var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                var list = HarmonyLib.Traverse.Create(asset).Field("m_RendererDataList").GetValue() as ScriptableRendererData[];
                if (list != null)
                    foreach (var d in list)
                        if (d is UniversalRendererData u)
                            Plugin.Log.LogInfo("3D: renderer " + u.name + " opaque mask " + u.opaqueLayerMask.value + ", transparent mask " + u.transparentLayerMask.value);
            }
            catch (Exception e) { Plugin.Log.LogWarning("3D: setup log failed: " + e.Message); }
        }

        // ---------- Canvases ----------

        private static void ConvertCanvases()
        {
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (c == null || !c.isRootCanvas || presenter == null || c.gameObject == presenter) continue;
                if (converted.Contains(c)) continue;
                bool overlay = c.renderMode == RenderMode.ScreenSpaceOverlay;
                bool onMain = c.renderMode == RenderMode.ScreenSpaceCamera && (c.worldCamera == null || c.worldCamera == main);
                if (!overlay && !onMain) continue;
                if (onMain) convertedFromCamera[c] = c.worldCamera;
                c.renderMode = RenderMode.ScreenSpaceCamera;
                c.worldCamera = uiCam;
                c.planeDistance = 100f;
                converted.Add(c);
            }
            converted.RemoveAll(c => c == null);
        }

        private static void RestoreCanvases()
        {
            foreach (var c in converted)
            {
                if (c == null) continue;
                if (convertedFromCamera.TryGetValue(c, out Camera was)) c.worldCamera = was;
                else c.renderMode = RenderMode.ScreenSpaceOverlay;
            }
            converted.Clear();
            convertedFromCamera.Clear();
        }

        // ---------- Per-frame eyes ----------

        private static void OnBeforeRender()
        {
            if (!Active || main == null || rightCam == null) return;
            try
            {
                Camera cam = main;
                cam.ResetWorldToCameraMatrix();
                cam.ResetProjectionMatrix();
                Matrix4x4 view = cam.worldToCameraMatrix;

                float conv = convergence.Value;
                if (conv <= 0f)
                {
                    var pc = PlayerController.instance;
                    conv = pc != null ? Vector3.Dot(pc.transform.position + Vector3.up - cam.transform.position, cam.transform.forward) : 10f;
                }
                conv = Mathf.Max(1f, conv);
                float e = conv * depth.Value * 0.5f * (swapEyes.Value ? -1f : 1f);

                // Right eye: a copy of the main camera.
                rightCam.CopyFrom(cam);
                rightCam.targetTexture = eyeR;
                rightCam.depth = cam.depth - 1f;
                CopyUrpData(cam, rightCam);
                SetEye(rightCam, view, +e, conv);

                // Left eye: the main camera itself.
                cam.targetTexture = eyeL;
                SetEye(cam, view, -e, conv);
            }
            catch (Exception ex) { Fail(ex); }
        }

        private static void SetEye(Camera cam, Matrix4x4 view, float eyeOffset, float conv)
        {
            cam.ResetProjectionMatrix();
            cam.worldToCameraMatrix = Matrix4x4.Translate(new Vector3(-eyeOffset, 0f, 0f)) * view;
            if (!cam.orthographic)
            {
                // Off-axis shift so points at the convergence distance line up in both eyes.
                Matrix4x4 p = cam.projectionMatrix;
                p.m02 = -p.m00 * eyeOffset / conv;
                cam.projectionMatrix = p;
            }
        }

        private static UniversalAdditionalCameraData srcData, dstData;

        private static void CopyUrpData(Camera from, Camera to)
        {
            if (srcData == null || srcData.gameObject != from.gameObject) srcData = from.GetComponent<UniversalAdditionalCameraData>();
            if (dstData == null || dstData.gameObject != to.gameObject) dstData = to.GetComponent<UniversalAdditionalCameraData>();
            if (srcData == null || dstData == null) return;
            dstData.renderPostProcessing = srcData.renderPostProcessing;
            dstData.antialiasing = srcData.antialiasing;
            dstData.antialiasingQuality = srcData.antialiasingQuality;
            dstData.volumeLayerMask = srcData.volumeLayerMask;
            dstData.volumeTrigger = srcData.volumeTrigger != null ? srcData.volumeTrigger : from.transform;
            dstData.renderShadows = srcData.renderShadows;
            dstData.requiresColorOption = srcData.requiresColorOption;
            dstData.requiresDepthOption = srcData.requiresDepthOption;
            dstData.stopNaN = srcData.stopNaN;
            dstData.dithering = srcData.dithering;
        }
    }
}
