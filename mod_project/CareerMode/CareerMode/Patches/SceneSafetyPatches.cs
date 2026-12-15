using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using CareerMode.Ui;
using HarmonyLib;
using SFS;
using SFS.Builds;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CareerMode.Patches
{
    /// <summary>
    /// Guards Build-to-Main-Menu ("Exit to Main Menu") and SceneLoader transitions so unhandled
    /// teardown or Home-load exceptions never leave SFS's "Loading...." overlay stuck forever.
    /// Uses runtime reflection and TargetMethods for full 1.6 / 1.7 signature compatibility.
    /// </summary>
    internal static class SceneSafetyPatches
    {
        private const BindingFlags AnyFlags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static bool exitingToHomeFromBuild;

        public static void CloseLoadingMenuSafe()
        {
            try
            {
                Type menuType = AccessTools.TypeByName("SFS.UI.Menu");
                if (menuType == null) return;

                object loadingObj =
                    menuType.GetField("loading", AnyFlags)?.GetValue(null) ??
                    menuType.GetProperty("loading", AnyFlags)?.GetValue(null, null);
                if (loadingObj == null) return;

                MethodInfo closeMethod = loadingObj.GetType().GetMethod("Close", AnyFlags, null, Type.EmptyTypes, null)
                                      ?? loadingObj.GetType().GetMethod("Hide", AnyFlags, null, Type.EmptyTypes, null);
                if (closeMethod != null)
                {
                    closeMethod.Invoke(loadingObj, null);
                }

                if (loadingObj is Component comp && comp.gameObject != null && comp.gameObject.activeSelf)
                {
                    comp.gameObject.SetActive(false);
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("CloseLoadingMenuSafe warning: " + e.Message);
            }
        }

        private static bool IsLoadingMenuOpen()
        {
            try
            {
                Type menuType = AccessTools.TypeByName("SFS.UI.Menu");
                if (menuType == null) return false;

                object loadingObj =
                    menuType.GetField("loading", AnyFlags)?.GetValue(null) ??
                    menuType.GetProperty("loading", AnyFlags)?.GetValue(null, null);
                if (loadingObj == null) return false;

                PropertyInfo isOpenProp = loadingObj.GetType().GetProperty("IsOpen", AnyFlags)
                                       ?? loadingObj.GetType().GetProperty("isOpen", AnyFlags);
                if (isOpenProp != null && isOpenProp.PropertyType == typeof(bool))
                {
                    object val = isOpenProp.GetValue(loadingObj, null);
                    if (val is bool b) return b;
                }

                if (loadingObj is Component comp && comp.gameObject != null)
                    return comp.gameObject.activeInHierarchy;
            }
            catch { }
            return false;
        }

        private static void CloseCareerModWindows()
        {
            try { VabUpgradeWindow.Close(); } catch { }
            try { ResearchWindow.Close(); } catch { }
            try { MissionsWindow.Close(); } catch { }
            try { ExperimentsWindow.Close(); } catch { }
            try { PendingScienceWindow.Close(); } catch { }
            try { PendingScienceWindow.ClosePodInspector(); } catch { }
        }

        private static void ForceHomeTransitionFallback()
        {
            try
            {
                if (Base.worldBase != null)
                {
                    MethodInfo exitWorld = AccessTools.Method(Base.worldBase.GetType(), "ExitWorld");
                    if (exitWorld != null && exitWorld.GetParameters().Length == 0)
                    {
                        try { exitWorld.Invoke(Base.worldBase, null); }
                        catch (Exception ex) { CareerLog.Warn("Fallback ExitWorld warning: " + ex.Message); }
                    }
                }

                if (Base.sceneLoader != null)
                {
                    MethodInfo loadHome = null;
                    foreach (MethodInfo m in Base.sceneLoader.GetType().GetMethods(AnyFlags))
                    {
                        if (m.Name == "LoadHomeScene")
                        {
                            loadHome = m;
                            break;
                        }
                    }

                    if (loadHome != null)
                    {
                        var ps = loadHome.GetParameters();
                        object[] args = new object[ps.Length];
                        for (int i = 0; i < ps.Length; i++)
                            args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                        loadHome.Invoke(Base.sceneLoader, args);
                        return;
                    }
                }

                CloseLoadingMenuSafe();
                SceneManager.LoadScene("Home_PC");
            }
            catch (Exception e)
            {
                CareerLog.Error("ForceHomeTransitionFallback failed: " + e);
                CloseLoadingMenuSafe();
            }
        }

        public static void OnHomeSceneLoadedGuard(Scene homeScene)
        {
            exitingToHomeFromBuild = false;
            try
            {
                GameObject guardGo = new GameObject("CareerMode_HomeLoadingGuard");
                if (homeScene.IsValid() && homeScene.isLoaded)
                    SceneManager.MoveGameObjectToScene(guardGo, homeScene);
                guardGo.AddComponent<HomeLoadingWatchdog>();
            }
            catch (Exception e)
            {
                CareerLog.Warn("OnHomeSceneLoadedGuard warning: " + e.Message);
            }
        }

        private class HomeLoadingWatchdog : MonoBehaviour
        {
            private void Start()
            {
                StartCoroutine(CheckStuckLoading());
            }

            private IEnumerator CheckStuckLoading()
            {
                // Wait briefly so normal SceneLoader fade-out finishes undisturbed
                float deadline = Time.unscaledTime + 1.2f;
                while (Time.unscaledTime < deadline)
                    yield return null;

                Scene active = SceneManager.GetActiveScene();
                if (active.IsValid() && active.name != null &&
                    active.name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    IsLoadingMenuOpen())
                {
                    CareerLog.Warn("Detected stuck Loading overlay after entering Home scene — closing overlay.");
                    CloseLoadingMenuSafe();
                }

                UnityEngine.Object.Destroy(gameObject);
            }
        }

        [HarmonyPatch]
        private static class GuardBuildExitMethods
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var seen = new HashSet<MethodBase>();
                var candidateTypes = new List<Type> { typeof(BuildManager) };
                Type buildMenus = AccessTools.TypeByName("SFS.Builds.BuildMenus");
                if (buildMenus != null) candidateTypes.Add(buildMenus);

                foreach (Type t in candidateTypes)
                {
                    foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
                    {
                        if (m == null || m.IsAbstract || m.IsGenericMethod) continue;
                        if (m.Name.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            m.Name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (seen.Add(m))
                                yield return m;
                        }
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(MethodBase __originalMethod)
            {
                CloseCareerModWindows();
                if (__originalMethod != null &&
                    (__originalMethod.Name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     __originalMethod.Name.Equals("Exit", StringComparison.OrdinalIgnoreCase)))
                {
                    exitingToHomeFromBuild = true;
                    CareerLog.Info("Build exit invoked: " + __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name);
                }
            }

            [HarmonyFinalizer]
            private static Exception Finalizer(MethodBase __originalMethod, Exception __exception)
            {
                if (__exception == null) return null;
                CareerLog.Error("Build exit method '" + (__originalMethod != null ? __originalMethod.Name : "?") + "' threw: " + __exception);

                if (exitingToHomeFromBuild ||
                    (__originalMethod != null && __originalMethod.Name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    exitingToHomeFromBuild = false;
                    ForceHomeTransitionFallback();
                }
                else
                {
                    CloseLoadingMenuSafe();
                }
                return null;
            }
        }

        [HarmonyPatch]
        private static class GuardExitWorld
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                Type wbm = AccessTools.TypeByName("SFS.WorldBase.WorldBaseManager");
                if (wbm == null) yield break;
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(wbm))
                {
                    if (m != null && m.Name == "ExitWorld")
                        yield return m;
                }
            }

            [HarmonyFinalizer]
            private static Exception Finalizer(Exception __exception)
            {
                if (__exception == null) return null;
                CareerLog.Error("WorldBaseManager.ExitWorld threw (recovered): " + __exception);
                return null;
            }
        }

        [HarmonyPatch]
        private static class GuardSceneLoaderHomeAndCoroutines
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                Type slType = AccessTools.TypeByName("SFS.SceneLoader");
                if (slType == null) yield break;

                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(slType))
                {
                    if (m != null && !m.IsAbstract && !m.IsGenericMethod &&
                        m.Name.IndexOf("LoadHome", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        yield return m;
                    }
                }

                foreach (Type nested in slType.GetNestedTypes(AnyFlags))
                {
                    if (typeof(IEnumerator).IsAssignableFrom(nested))
                    {
                        MethodInfo moveNext = nested.GetMethod("MoveNext", AnyFlags, null, Type.EmptyTypes, null);
                        if (moveNext != null)
                            yield return moveNext;
                    }
                }
            }

            [HarmonyFinalizer]
            private static Exception Finalizer(MethodBase __originalMethod, Exception __exception)
            {
                if (__exception == null) return null;
                CareerLog.Error("SceneLoader transition threw in " +
                    (__originalMethod != null ? __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name : "?") +
                    ": " + __exception);
                CloseLoadingMenuSafe();
                return null;
            }
        }
    }
}
