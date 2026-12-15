using System;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace CareerMode.Patches
{
    /// <summary>
    /// Runtime-only Career-mode anti-cheat compatibility guard (zero compile-time references).
    /// Disables BuildSettings, PartEditor, and PartText ONLY inside Career worlds so BP editing,
    /// arbitrary part resizing/editing, and part clipping/infinite build toggles cannot bypass
    /// Career progression. Sandbox and Challenge worlds remain 100% unaffected.
    /// </summary>
    public static class AntiCheatModPatches
    {
        private const BindingFlags AnyFlags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static readonly HashSet<string> LifecycleSafeMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            "Awake",
            "OnDestroy",
            "OnDisable",
            "OnApplicationQuit",
            "OnSceneUnloaded",
            "OnBuildSceneUnloaded",
            "OnWorldSceneUnloaded",
            "OnHubSceneUnloaded",
            "OnHomeSceneLoaded"
        };

        private static Harmony modBlockerHarmony;
        private static bool guardsInstalled;
        private static readonly List<string> detectedModNames = new List<string>();
        private static bool notifiedThisWorldSession;

        private static bool IsCareerWorld()
        {
            return CareerSafe.IsCareerActive();
        }

        public static void ResetWorldSessionNotification()
        {
            notifiedThisWorldSession = false;
        }

        public static void EnsureExternalGuardsInstalled()
        {
            if (guardsInstalled) return;
            guardsInstalled = true;

            try
            {
                modBlockerHarmony = new Harmony("CareerMode.AntiCheatGuards");
                var voidPrefix = new HarmonyMethod(typeof(AntiCheatModPatches), nameof(BlockVoidInCareer));
                var boolBypass = new HarmonyMethod(typeof(AntiCheatModPatches), nameof(BypassBoolPrefixInCareer));

                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string asmName = "";
                    try { asmName = asm.GetName().Name ?? ""; }
                    catch { continue; }

                    if (asmName.Equals("BuildSettings", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!detectedModNames.Contains("BuildSettings")) detectedModNames.Add("BuildSettings");
                        PatchAssemblyTypes(asm, voidPrefix, boolBypass, new[]
                        {
                            "BuildSettings.GUI",
                            "BuildSettings.BS_Keybindings",
                            "BuildSettings.PartModifiers",
                            "BuildSettings.SetValues",
                            "BuildSettings.SkinUnlocker",
                            "BuildSettings.StopAdaptation",
                            "BuildSettings.FixCucumber",
                            "BuildSettings.AdaptTakenParts",
                            "BuildSettings.AdaptPartPicker",
                            "BuildSettings.KillMagnet",
                            "BuildSettings.CustomRotation",
                        },
                        new[] { "BuildSettings.Main", "BuildSettings.GUI", "BuildSettings.BS_Keybindings", "BuildSettings.PartModifiers", "BuildSettings.SetValues" });
                    }
                    else if (asmName.Equals("PartEditor", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!detectedModNames.Contains("PartEditor")) detectedModNames.Add("PartEditor");
                        PatchAssemblyTypes(asm, voidPrefix, boolBypass, new[]
                        {
                            "PartEditor.GUI",
                            "PartEditor.ConfigGUI",
                        },
                        new[] { "PartEditor.Main", "PartEditor.GUI", "PartEditor.ConfigGUI" });
                    }
                    else if (asmName.Equals("PartText", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!detectedModNames.Contains("PartText")) detectedModNames.Add("PartText");
                        PatchAssemblyTypes(asm, voidPrefix, boolBypass, new[]
                        {
                            "PartText.UI",
                            "DisableDoubleClickSelect",
                            "WindowFocus",
                            "FixFlippingAndMirroring",
                            "PartText.DisableDoubleClickSelect",
                            "PartText.WindowFocus",
                            "PartText.FixFlippingAndMirroring",
                        },
                        new[] { "PartText.Entrypoint", "PartText.UI" });
                    }
                }

                if (detectedModNames.Count > 0)
                    CareerLog.Info("Career anti-cheat guards armed for external mod(s): " + string.Join(", ", detectedModNames.ToArray()));
            }
            catch (Exception e)
            {
                CareerLog.Warn("AntiCheatModPatches init warning: " + e.Message);
            }
        }

        private static void PatchAssemblyTypes(
            Assembly asm,
            HarmonyMethod voidPrefix,
            HarmonyMethod boolBypass,
            string[] exactTypeNames,
            string[] ownerPrefixesForNestedCallbacks)
        {
            var typeSet = new HashSet<string>(exactTypeNames, StringComparer.Ordinal);
            Type[] allTypes;
            try { allTypes = asm.GetTypes(); }
            catch (ReflectionTypeLoadException rtle) { allTypes = rtle.Types; }
            catch { return; }
            if (allTypes == null) return;

            foreach (Type t in allTypes)
            {
                if (t == null) continue;
                string full = t.FullName ?? t.Name;

                bool isExactTarget = typeSet.Contains(full) || typeSet.Contains(t.Name);
                bool isNestedCallback = false;
                if (!isExactTarget && full.IndexOf('+') >= 0 && full.IndexOf("<>", StringComparison.Ordinal) >= 0)
                {
                    foreach (string owner in ownerPrefixesForNestedCallbacks)
                    {
                        if (full.StartsWith(owner + "+", StringComparison.Ordinal))
                        {
                            isNestedCallback = true;
                            break;
                        }
                    }
                }

                if (!isExactTarget && !isNestedCallback) continue;

                foreach (MethodInfo m in t.GetMethods(AnyFlags))
                {
                    if (m == null || m.IsAbstract || m.IsGenericMethod || m.IsSpecialName) continue;
                    // Never block async state machines or Unity/Scene teardown, save, or exit methods
                    if (m.Name == "MoveNext" || m.Name == "SetStateMachine" ||
                        LifecycleSafeMethods.Contains(m.Name) || IsTeardownOrLifecycleName(m.Name))
                        continue;

                    try
                    {
                        if (m.ReturnType == typeof(void))
                        {
                            if (isNestedCallback && !m.Name.Contains("OnBuild") && !m.Name.Contains("Load") &&
                                !m.Name.Contains("ShowGUI") && !m.Name.Contains("RegenerateWindow") &&
                                !m.Name.Contains("Apply") && !m.Name.Contains("Invert") &&
                                !m.Name.Contains("Move") && !m.Name.Contains("Resize") && !m.Name.Contains("Setup"))
                                continue;

                            modBlockerHarmony.Patch(m, prefix: voidPrefix);
                        }
                        else if (m.ReturnType == typeof(bool) && m.Name == "Prefix")
                        {
                            modBlockerHarmony.Patch(m, prefix: boolBypass);
                        }
                    }
                    catch (Exception ex)
                    {
                        CareerLog.Warn("Skipped guard patch on " + full + "." + m.Name + ": " + ex.Message);
                    }
                }
            }
        }

        private static bool IsTeardownOrLifecycleName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("Unload", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Cleanup", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("CleanUp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Dispose", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("MainMenu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Clear", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool BlockVoidInCareer()
        {
            return !IsCareerWorld();
        }

        private static bool BypassBoolPrefixInCareer(ref bool __result)
        {
            if (!IsCareerWorld()) return true;
            __result = true;
            return false;
        }

        /// <summary>
        /// Shows the external mod disable toast ONCE per Career world load (Hub or World entry),
        /// never repeatedly when entering the Build scene.
        /// </summary>
        public static void NotifyDisabledModsOnceOnWorldLoad()
        {
            if (!IsCareerWorld() || notifiedThisWorldSession) return;
            EnsureExternalGuardsInstalled();
            DisableSandboxCheatsInCareer();
            notifiedThisWorldSession = true;

            if (detectedModNames.Count > 0 && MsgDrawer.main != null)
            {
                string list = string.Join(", ", detectedModNames.ToArray());
                MsgDrawer.main.Log("Career Mode: Disabled " + list + " (BP editing & clipping unsupported).");
            }
        }

        /// <summary>
        /// Silently enforces fair-play rules whenever entering or inside the Career Build scene.
        /// </summary>
        public static void EnforceBuildRestrictions(bool notify)
        {
            if (!IsCareerWorld()) return;

            DisableSandboxCheatsInCareer();
            bool hidAnyUi = HideDisallowedModWindowsInBuild();

            if (notify && !notifiedThisWorldSession && (hidAnyUi || detectedModNames.Count > 0) && MsgDrawer.main != null)
            {
                notifiedThisWorldSession = true;
                string list = detectedModNames.Count > 0
                    ? string.Join(", ", detectedModNames.ToArray())
                    : "PartEditor / PartText / BuildSettings";
                MsgDrawer.main.Log("Career Mode: Disabled " + list + " (BP editing & clipping unsupported).");
            }
        }

        private static void DisableSandboxCheatsInCareer()
        {
            try
            {
                Type sbType = AccessTools.TypeByName("SFS.WorldBase.SandboxSettings");
                if (sbType != null)
                {
                    object sbMain = AccessTools.Field(sbType, "main")?.GetValue(null);
                    if (sbMain != null)
                    {
                        object settings = AccessTools.Field(sbType, "settings")?.GetValue(sbMain);
                        if (settings != null)
                        {
                            TrySetBoolMember(settings, "partClipping", false);
                            TrySetBoolMember(settings, "infiniteBuildArea", false);
                        }
                    }
                }

                if (Base.worldBase != null && Base.worldBase.settings != null && Base.worldBase.settings.cheats != null)
                {
                    object cheats = Base.worldBase.settings.cheats;
                    TrySetBoolMember(cheats, "partClipping", false);
                    TrySetBoolMember(cheats, "infiniteBuildArea", false);
                    TrySetBoolMember(cheats, "infiniteFuel", false);
                    TrySetBoolMember(cheats, "noGravity", false);
                    TrySetBoolMember(cheats, "noAtmosphericDrag", false);
                    TrySetBoolMember(cheats, "unbreakableParts", false);
                    TrySetBoolMember(cheats, "noHeatDamage", false);
                    TrySetBoolMember(cheats, "noBurnMarks", false);
                }
            }
            catch { }
        }

        private static void TrySetBoolMember(object target, string memberName, bool value)
        {
            if (target == null) return;
            try
            {
                Type t = target.GetType();
                FieldInfo f = AccessTools.Field(t, memberName);
                if (f != null && f.FieldType == typeof(bool))
                {
                    f.SetValue(target, value);
                    return;
                }
                PropertyInfo p = AccessTools.Property(t, memberName);
                if (p != null && p.CanWrite && p.PropertyType == typeof(bool))
                    p.SetValue(target, value, null);
            }
            catch { }
        }

        private static bool HideDisallowedModWindowsInBuild()
        {
            bool hidAny = false;
            try
            {
                Scene buildScene = SceneManager.GetSceneByName("Build_PC");
                if (!buildScene.IsValid() || !buildScene.isLoaded) return false;

                foreach (GameObject root in buildScene.GetRootGameObjects())
                {
                    if (root == null) continue;
                    foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (child == null || child.gameObject == null) continue;
                        string n = child.gameObject.name ?? "";
                        if (n.StartsWith("CareerMode", StringComparison.OrdinalIgnoreCase)) continue;

                        if (IsDisallowedHolderOrWindowName(n))
                        {
                            if (child.gameObject.activeSelf)
                            {
                                child.gameObject.SetActive(false);
                                hidAny = true;
                                CareerLog.Info("Disabled external mod UI object in Career Build: " + n);
                            }
                            continue;
                        }

                        if (n.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            foreach (Text txt in child.GetComponentsInChildren<Text>(true))
                            {
                                if (txt == null || string.IsNullOrEmpty(txt.text)) continue;
                                string t = txt.text.Trim();
                                if (t == "Build Settings" || t == "Part Editor" || t == "Part Text")
                                {
                                    if (child.gameObject.activeSelf)
                                    {
                                        child.gameObject.SetActive(false);
                                        hidAny = true;
                                        CareerLog.Info("Disabled external mod window titled '" + t + "' in Career Build.");
                                    }
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("HideDisallowedModWindowsInBuild warning: " + e.Message);
            }
            return hidAny;
        }

        private static bool IsDisallowedHolderOrWindowName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name == "PartEditor Holder" ||
                   name == "PartEditor.MainWindow" ||
                   name == "Part Text GUI Holder" ||
                   name == "BuildSettings" ||
                   name == "Build Settings" ||
                   name == "Part Editor" ||
                   name == "Part Text";
        }
    }
}
