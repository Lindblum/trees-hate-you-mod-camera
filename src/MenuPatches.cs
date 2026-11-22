using System;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TreesHateYouCamera
{
    /// Adds a "3D" (half side-by-side) toggle to the bottom of Settings > Visuals, cloned from the game's
    /// own "Show Timer" row so it looks and navigates like the rest of the menu.
    internal static class MenuPatches
    {
        private static SettingsMenu builtFor;
        private static Toggle stereoToggle;

        private static void EnsureBuilt(SettingsMenu sm)
        {
            if (sm == null || (builtFor == sm && stereoToggle != null)) return;
            try
            {
                var tr = Traverse.Create(sm);
                var visuals = tr.Field("visualsSubmenu").GetValue<GameObject>();
                var timer = tr.Field("timerToggle").GetValue<Toggle>();
                if (visuals == null || timer == null) throw new Exception("settings menu layout not recognised");

                var go = UnityEngine.Object.Instantiate(timer.gameObject, visuals.transform);
                go.name = "Stereo3D";
                go.transform.SetAsLastSibling();
                foreach (var c in go.GetComponentsInChildren<Component>(true))
                    if (c != null && c.GetType().Name == "GameObjectLocalizer") UnityEngine.Object.DestroyImmediate(c);
                var label = go.GetComponentInChildren<TMP_Text>(true);
                if (label != null) label.text = "3D";

                stereoToggle = go.GetComponent<Toggle>();
                stereoToggle.onValueChanged = new Toggle.ToggleEvent();
                stereoToggle.SetIsOnWithoutNotify(Stereo.On);
                stereoToggle.onValueChanged.AddListener(v => Stereo.SetMode(v ? StereoMode.HalfSBS : StereoMode.Off));
                builtFor = sm;
                Plugin.Log.LogInfo("Added the 3D toggle to Settings > Visuals.");
            }
            catch (Exception e) { Plugin.Log.LogError("Couldn't add the 3D toggle to Settings: " + e); }
        }

        private static void Refresh()
        {
            if (stereoToggle != null) stereoToggle.SetIsOnWithoutNotify(Stereo.On);
        }

        [HarmonyPatch(typeof(PauseMenu), nameof(PauseMenu.ToSettingsMenu))]
        [HarmonyPrefix]
        private static void ToSettingsPrefix(PauseMenu __instance) { EnsureBuilt(__instance.settingsMenu); Refresh(); }

        [HarmonyPatch(typeof(PauseMenu), nameof(PauseMenu.SpecialSettingsOpen))]
        [HarmonyPrefix]
        private static void SpecialSettingsPrefix(PauseMenu __instance) { EnsureBuilt(__instance.settingsMenu); Refresh(); }

        [HarmonyPatch(typeof(SettingsMenu), nameof(SettingsMenu.ToVisualsSubmenu))]
        [HarmonyPostfix]
        private static void ToVisualsPostfix() => Refresh();
    }
}
