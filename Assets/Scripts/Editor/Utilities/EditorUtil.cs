using System.IO;
using UnityEditor;

// Small helpers several editor tools need, kept in one place.
internal static class EditorUtil
{
    // The value after `flag` on the command line (-executeMethod runs), or null.
    public static string Argument(string flag)
    {
        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == flag) return args[i + 1];
        return null;
    }

    // Whether a serialized object reference is wired (the property exists and is not null).
    public static bool IsRefSet(SerializedObject so, string propertyName)
    {
        SerializedProperty property = so.FindProperty(propertyName);
        return property != null && property.objectReferenceValue != null;
    }

    // Creates an "Assets/..." folder and any missing parents. Nothing happens if it exists.
    public static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
    }
}
