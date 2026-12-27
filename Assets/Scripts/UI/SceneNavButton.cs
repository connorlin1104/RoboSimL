using UnityEngine;
using UnityEngine.SceneManagement;

// Tiny scene-navigation helper for UI buttons. Loading a scene needs a scene-name argument,
// which a Button's persistent onClick can't pass to SceneManager directly — so this component
// carries the name and exposes a parameterless Load() to wire into onClick.
//
// Usage: add to a Button, set Scene Name (must be in Build Settings), wire onClick to Load().
//
// In the Editor a scene the build leaves out can still be loaded: LiteScene, the checks' field, is out of the
// build (Connor 12-26), and its Reset button reloads it. LoadScene by name finds only the build's scenes, so
// there it is loaded by its path instead. A build never gets here: nothing in it names a scene it lacks.
public class SceneNavButton : MonoBehaviour
{
    public string sceneName;

    public void Load()
    {
        PerfLog.Report(PerfLog.LoadRequested, sceneName);
#if UNITY_EDITOR
        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            string path = EditorScenePath(sceneName);
            if (path != null)
            {
                UnityEditor.SceneManagement.EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
                return;
            }
        }
#endif
        SceneManager.LoadScene(sceneName);
    }

#if UNITY_EDITOR
    // The project's scene asset named `name`, or null.
    private static string EditorScenePath(string name)
    {
        foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:Scene " + name))
        {
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
            if (System.IO.Path.GetFileNameWithoutExtension(path) == name) return path;
        }
        return null;
    }
#endif
}
