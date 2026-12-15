using CareerMode.Core;
using SFS.UI.ModGUI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CareerMode.Ui
{
    /// <summary>
    /// ModGUI's Builder.SceneToAttach.CurrentScene uses the *active* scene, which may still be the previous one when
    /// the scene-loaded event fires. This attaches to the named scene's "--- UI ---" root explicitly.
    /// </summary>
    internal static class UiHost
    {
        public static GameObject CreateHolder(string sceneName, string holderName)
        {
            Scene scene = SceneManager.GetSceneByName(sceneName);
            if (scene.IsValid() && scene.isLoaded)
            {
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    if (root.name != "--- UI ---") continue;
                    GameObject holder = new GameObject(holderName);
                    holder.transform.SetParent(root.transform, false);
                    CareerLog.Info("UI holder '" + holderName + "' attached to " + sceneName + "/--- UI ---");
                    return holder;
                }
                CareerLog.Warn("Scene " + sceneName + " has no '--- UI ---' root; falling back to the active scene.");
            }
            else
            {
                CareerLog.Warn("Scene " + sceneName + " is not loaded; falling back to the active scene.");
            }
            GameObject fallback = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, holderName);
            CareerLog.Info("UI holder '" + holderName + "' fallback parent: " + (fallback.transform.parent != null ? fallback.transform.parent.name : "NONE (will be invisible)"));
            return fallback;
        }

        public static string Path(Transform t)
        {
            string p = "";
            while (t != null) { p = t.name + (p.Length > 0 ? "/" : "") + p; t = t.parent; }
            return p;
        }
    }
}
