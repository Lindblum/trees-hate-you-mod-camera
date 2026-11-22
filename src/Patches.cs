using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TreesHateYouCamera
{
    internal static class Patches
    {
        private static readonly AccessTools.FieldRef<PlayerController, bool> ladderingRef =
            AccessTools.FieldRefAccess<PlayerController, bool>("laddering");

        internal static bool IsLaddering(PlayerController pc) => ladderingRef(pc);

        // ---------- Camera-relative movement ----------
        // The game reads the Move action as a world-space direction (stick up = +Z), which matches its
        // fixed camera. In 3rd/1st person, turn it by the camera's heading. Ladders keep the raw input
        // (they use up/down for climbing).

        internal static Vector2 RemapMove(Vector2 v, PlayerController pc)
        {
            var p = Plugin.Instance;
            if (p == null || v.sqrMagnitude < 1e-6f || IsLaddering(pc)) return v;
            float? yaw = p.MoveYaw();
            if (!yaw.HasValue) return v;
            float r = yaw.Value * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            // Rotate (x, z) clockwise by yaw (Unity's yaw turns +Z toward +X).
            return new Vector2(v.x * c + v.y * s, -v.x * s + v.y * c);
        }

        [HarmonyPatch(typeof(PlayerController), "FixedUpdate")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> FixedUpdateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo remap = AccessTools.Method(typeof(Patches), nameof(RemapMove));
            int patched = 0;
            foreach (var ins in instructions)
            {
                yield return ins;
                if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && ins.operand is MethodInfo m
                    && m.Name == "ReadValue" && m.DeclaringType == typeof(InputAction) && m.ReturnType == typeof(Vector2))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, remap);
                    patched++;
                }
            }
            if (patched != 1) Plugin.Log.LogWarning("Movement patch: expected 1 Move read in PlayerController.FixedUpdate, found " + patched);
        }

        [HarmonyPatch(typeof(PlayerController), "FixedUpdate")]
        [HarmonyPostfix]
        private static void FixedUpdatePostfix(PlayerController __instance) => Plugin.Instance?.FaceView(__instance);

        // ---------- Blends into and out of our camera ----------

        private static CinemachineCore.GetBlendOverrideDelegate previousOverride;

        internal static void InstallBlendOverride()
        {
            previousOverride = CinemachineCore.GetBlendOverride;
            CinemachineCore.GetBlendOverride = BlendOverride;
        }

        private static CinemachineBlendDefinition BlendOverride(ICinemachineCamera from, ICinemachineCamera to, CinemachineBlendDefinition def, Object owner)
        {
            var p = Plugin.Instance;
            if (p != null && p.vcam != null && (ReferenceEquals(from, p.vcam) || ReferenceEquals(to, p.vcam)))
            {
                float t = p.blendTime.Value;
                return t > 0f
                    ? new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, t)
                    : new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f);
            }
            return previousOverride != null ? previousOverride(from, to, def, owner) : def;
        }
    }
}
