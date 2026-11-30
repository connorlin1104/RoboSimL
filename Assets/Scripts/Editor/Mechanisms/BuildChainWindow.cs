using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Rigs a chain — a run of sprockets that turn together because a chain links them in real life.
// Chain isn't in CAD (it's impractical to model), so this is where you state which parts spin
// together and on what shaft.
//
// You give it a list of STATIONS. A station is one spinning assembly: the group holding everything
// that turns at that spot (sprocket, flex wheels, collars, spacers) plus the axle it turns on. The
// first station is powered by a motor; the rest are chained to it and match its speed. Every station
// spins the SAME direction, which is what a chain does.
//
// The axle is what makes this accurate: its longest dimension is the spin axis, taken as a real
// oriented direction rather than snapped to the nearest world X/Y/Z, so a diagonally-mounted shaft
// works. Leave it empty and the axis is guessed from the spinning group's own shape instead.
//
// Usage: Tools > RoboSim > Robot > Mechanisms > Build Chain, IN PREFAB MODE (this reparents parts
// into their station's link, which prefab overrides can't carry). Build the chain FIRST; if it's an
// intake, run Add Intake (Pull-Force) on the powered station afterwards to add the mouth and hold
// point. Existing chains are listed at the bottom and can be removed there.
public class BuildChainWindow : EditorWindow
{
    private const string Title = "Build Chain";

    [SerializeField] private List<ChainBuilder.Station> stations = new List<ChainBuilder.Station>();
    [SerializeField] private string mechanismName = string.Empty;
    [SerializeField] private bool reverseDirection;
    [SerializeField] private bool autoAssignButton = true;
    [SerializeField] private bool showExtras;
    [SerializeField] private Vector2 scroll;

    [MenuItem("Tools/RoboSim/Robot/Mechanisms/Build Chain", false, 24)]
    private static void ShowWindow()
    {
        BuildChainWindow window = GetWindow<BuildChainWindow>(Title);
        window.minSize = new Vector2(500f, 480f);
        window.Show();
    }

    private void OnEnable()
    {
        if (stations.Count == 0)
        {
            stations.Add(new ChainBuilder.Station { spins = Selection.activeGameObject });
            stations.Add(new ChainBuilder.Station());
        }
        SceneView.duringSceneGui += OnSceneGui;
    }

    private void OnDisable() => SceneView.duringSceneGui -= OnSceneGui;

    // Draws each station's derived spin axis through its axle, so a wrong axle pick is visible in
    // the Scene view before anything is built.
    private void OnSceneGui(SceneView view)
    {
        if (!ChainBuilder.TryResolveAxes(stations, out List<ChainBuilder.Resolved> resolved, out _)) return;
        for (int i = 0; i < resolved.Count; i++)
        {
            ChainBuilder.Resolved r = resolved[i];
            float len = Mathf.Max(HandleUtility.GetHandleSize(r.worldCenter) * 1.5f, 1f);
            Handles.color = i == 0 ? Color.green : Color.cyan;
            Handles.DrawLine(r.worldCenter - r.worldAxis * len, r.worldCenter + r.worldAxis * len, 3f);
            Handles.Label(r.worldCenter + r.worldAxis * len, i == 0 ? "powered" : $"chained {i}");
        }
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.HelpBox(
            "Chain isn't in CAD, so state here which parts spin together.\n" +
            "• Spins — the group holding everything that turns at one spot (sprocket, flex wheels, " +
            "collars). Everything under it becomes one spinning link.\n" +
            "• Axle — the shaft it turns on. Its long direction is the spin axis. Optional: left " +
            "empty, the axis is guessed from the group's shape.\n" +
            "Station 1 is driven by the motor; the rest are chained to it and spin the same way.",
            MessageType.Info);

        EditorGUILayout.HelpBox(
            "Run this in PREFAB MODE. It reparents parts into their station's link, and Unity can't " +
            "carry a reparent as a prefab override — edits made on a scene instance won't reach the " +
            "prefab the field actually spawns.",
            PrefabStageUtility.GetCurrentPrefabStage() != null ? MessageType.None : MessageType.Warning);

        mechanismName = EditorGUILayout.TextField(new GUIContent("Mechanism name",
            "What this shows as in Configure Controller. Also RENAMES station 1's object, because " +
            "the mechanism's id comes from that name and CAD parts are full of duplicate 'Body1' " +
            "names that would collide. Leave empty to keep the current name."), mechanismName);
        reverseDirection = EditorGUILayout.Toggle(new GUIContent("Reverse direction",
            "Flip which way the chain runs for a 'forward' press. Applies to the whole chain — the " +
            "followers copy the powered station's measured speed, sign included."), reverseDirection);
        autoAssignButton = EditorGUILayout.Toggle(new GUIContent("Assign buttons",
            "Claim free buttons for this mechanism, following its control style (motors default to " +
            "a hold forward/reverse pair)."), autoAssignButton);

        EditorGUILayout.Space();
        DrawStations();

        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Add Station", GUILayout.Width(120)))
                stations.Add(new ChainBuilder.Station());
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField($"{Selection.gameObjects.Length} selected", EditorStyles.miniLabel,
                GUILayout.Width(80));
        }

        EditorGUILayout.Space();
        if (GUILayout.Button("Build Chain", GUILayout.Height(30))) BuildNow();

        DrawExistingChains();
        EditorGUILayout.EndScrollView();
    }

    private void DrawStations()
    {
        ChainBuilder.TryResolveAxes(stations, out List<ChainBuilder.Resolved> resolved, out string axisProblem);

        int filled = 0;
        for (int i = 0; i < stations.Count; i++)
        {
            ChainBuilder.Station s = stations[i];
            if (s == null) { stations[i] = s = new ChainBuilder.Station(); }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(i == 0 ? $"{i + 1} — Powered (the motor turns this)"
                        : $"{i + 1} — Chained to station 1", EditorStyles.miniBoldLabel);
                    if (GUILayout.Button(new GUIContent("Use Selection",
                        "Fill from the Hierarchy: the active object spins, and anything selected with " +
                        "'axle' or 'shaft' in its name becomes the axle."), GUILayout.Width(100)))
                    {
                        FillFromSelection(s);
                    }
                    using (new EditorGUI.DisabledScope(stations.Count <= 1))
                    {
                        if (GUILayout.Button("X", GUILayout.Width(24)))
                        {
                            stations.RemoveAt(i);
                            return; // list changed; redraw next pass
                        }
                    }
                }

                s.spins = (GameObject)EditorGUILayout.ObjectField("Spins", s.spins, typeof(GameObject), true);
                s.axle = (GameObject)EditorGUILayout.ObjectField("Axle", s.axle, typeof(GameObject), true);
                if (i > 0)
                    s.ratio = EditorGUILayout.FloatField(new GUIContent("Ratio",
                        "This station's speed relative to the powered one. 1 = same. Set it from the " +
                        "sprocket teeth (a 12T driven by a 24T runs at 2). Negative reverses it."), s.ratio);

                if (s.spins == null) continue;
                filled++;

                if (resolved != null && i < resolved.Count)
                {
                    ChainBuilder.Resolved r = resolved[i];
                    EditorGUILayout.LabelField(
                        $"Axis {r.worldAxis.x:0.00}, {r.worldAxis.y:0.00}, {r.worldAxis.z:0.00}" +
                        (r.fromAxle ? "  (from the axle)" : "  (guessed from shape — no axle set)"),
                        EditorStyles.miniLabel);
                    if (i > 0 && r.alignment < ChainBuilder.MinAlignment)
                        EditorGUILayout.HelpBox(
                            "This station's axis is nearly perpendicular to the powered one's. Chained " +
                            "sprockets turn on parallel shafts, so this is probably the wrong axle.",
                            MessageType.Warning);
                }

                if (ChainBuilder.LooksLikeMotorHousing(s.spins))
                    EditorGUILayout.HelpBox(
                        "This group looks like it contains a motor. The motor housing is bolted to the " +
                        "frame and must NOT spin — only the axle coming out of it does. Point 'Spins' at " +
                        "the axle group instead.", MessageType.Warning);

                showExtras = EditorGUILayout.Foldout(showExtras, "Also spins with it (loose parts)");
                if (showExtras) DrawExtras(s);
            }
        }

        if (filled < 2)
            EditorGUILayout.HelpBox("A chain needs at least two stations — the powered one and " +
                "something chained to it.", MessageType.Warning);
        if (!string.IsNullOrEmpty(axisProblem))
            EditorGUILayout.HelpBox(axisProblem, MessageType.Error);
    }

    private static void DrawExtras(ChainBuilder.Station s)
    {
        if (s.alsoSpins == null) s.alsoSpins = new List<GameObject>();
        EditorGUI.indentLevel++;
        for (int j = 0; j < s.alsoSpins.Count; j++)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                s.alsoSpins[j] = (GameObject)EditorGUILayout.ObjectField(s.alsoSpins[j], typeof(GameObject), true);
                if (GUILayout.Button("X", GUILayout.Width(24))) { s.alsoSpins.RemoveAt(j); j--; }
            }
        }
        if (GUILayout.Button("Add Part", GUILayout.Width(100))) s.alsoSpins.Add(null);
        EditorGUI.indentLevel--;
    }

    // Active object spins; a selected object whose name reads like a shaft becomes the axle, and
    // anything else selected joins the spinning group.
    private static void FillFromSelection(ChainBuilder.Station s)
    {
        GameObject[] sel = Selection.gameObjects;
        if (sel == null || sel.Length == 0) return;

        GameObject active = Selection.activeGameObject != null ? Selection.activeGameObject : sel[0];
        s.spins = active;
        s.axle = null;
        if (s.alsoSpins == null) s.alsoSpins = new List<GameObject>();
        s.alsoSpins.Clear();

        foreach (GameObject go in sel)
        {
            if (go == null || go == active) continue;
            if (s.axle == null && ChainBuilder.LooksLikeAxle(go)) s.axle = go;
            else s.alsoSpins.Add(go);
        }
    }

    private void BuildNow()
    {
        try
        {
            string report = ChainBuilder.Apply(stations, new ChainBuilder.Options
            {
                mechanismName = mechanismName,
                reverseDirection = reverseDirection,
                autoAssignButton = autoAssignButton,
            }, useUndo: true);
            EditorUtility.DisplayDialog(Title, report, "OK");
        }
        catch (Exception e)
        {
            EditorUtility.DisplayDialog(Title, e.Message, "OK");
            Debug.LogException(e);
        }
    }

    // Every chain on the robot, so what's already coupled can be reviewed and undone.
    private void DrawExistingChains()
    {
        EditorGUILayout.Space();
        GameObject root = null;
        foreach (ChainBuilder.Station s in stations)
        {
            if (s == null || s.spins == null) continue;
            RobotMechanisms reg = s.spins.GetComponentInParent<RobotMechanisms>();
            if (reg != null) { root = reg.gameObject; break; }
        }

        JointCoupler[] couplers = root != null
            ? root.GetComponentsInChildren<JointCoupler>(true)
            : Array.Empty<JointCoupler>();
        EditorGUILayout.LabelField($"Existing Chains ({couplers.Length})", EditorStyles.boldLabel);
        if (couplers.Length == 0)
        {
            EditorGUILayout.LabelField("None on this robot yet.", EditorStyles.miniLabel);
            return;
        }
        foreach (JointCoupler c in couplers)
        {
            if (c == null) continue;
            using (new EditorGUILayout.HorizontalScope())
            {
                string driverName = c.driver != null ? c.driver.name : "(none)";
                string followerName = c.follower != null ? c.follower.name : c.name;
                EditorGUILayout.LabelField($"{driverName} → {followerName}  (x{c.ratio:0.##})");
                if (GUILayout.Button("Remove", GUILayout.Width(70)))
                {
                    GameObject host = c.gameObject;
                    Undo.DestroyObjectImmediate(c); // follower stays a joint, just no longer chained
                    if (host != null && host.scene.IsValid()) EditorSceneManager.MarkSceneDirty(host.scene);
                    return; // list changed; stop iterating the now-stale array
                }
            }
        }
    }
}
