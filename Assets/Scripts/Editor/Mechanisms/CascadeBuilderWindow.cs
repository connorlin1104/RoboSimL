using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Role-assignment builder for a CASCADE (telescoping) lift — a stack of C-channel bars that slide out
// of each other. You drop each bar's parts into its own block and it rigs the whole lift.
//
// WHY REAL JOINTS, unlike the DR4B. A double-reverse-four-bar is a closed kinematic loop, which an
// ArticulationBody tree cannot express, so that builder fakes the motion with transform followers on
// collider-disabled parts. A cascade is the opposite: a plain serial chain, exactly what an
// articulation IS. So every bar becomes a real prismatic link nested inside the one below it, with
// live colliders — and the claw arm that rides the top rides for free, because it becomes a child in
// the physics tree. That last part is not a preference: a claw is made of real articulation links,
// and PhysX owns their transforms, so no transform follower could ever carry one.
//
//   chassis
//   +-- CascadeMotor          hidden revolute + MotorActuator — the ONE thing on the buttons
//   +-- CascadeStage1         prismatic, slides along ITS OWN C-channel
//       +-- CascadeStage2     prismatic
//           +-- CascadeStage3 prismatic
//               +-- ClawArm -> Claw   (reparented here; their own joints keep working)
//
// The hidden driver exists so one button pair drives the lift whatever the stage count or order is:
// a motor on bar 1 could never start bar 2, and with the bars sequenced top-first, bar 1 moves LAST.
// CascadeLift turns the driver's 0->1 progress into a position target for every bar.
//
// Usage: rig the drivetrain and the claw/arm FIRST, then open the robot PREFAB (this tool reparents)
// and run Tools > RoboSim > Robot > Mechanisms > Build Cascade Lift.
public class CascadeBuilderWindow : EditorWindow
{
    private const string Title = "Build Cascade Lift";

    [SerializeField] private string displayName = "Cascade";
    [SerializeField] private List<CascadeRig.Bar> bars = new List<CascadeRig.Bar>();
    [SerializeField] private List<GameObject> ridesAlong = new List<GameObject>();
    [SerializeField] private int attachToBarIndex = -1;
    [SerializeField] private bool oneAtATime;
    [SerializeField] private bool topFirst;
    [SerializeField] private float overlapHoles = 2f;
    [SerializeField] private float holePitch = CascadeSetup.DefaultHolePitch;
    [SerializeField] private bool reverseDirection;
    [SerializeField] private float raiseSeconds = 2f;
    [SerializeField] private float stageStiffness = 20000f;
    [SerializeField] private float stageDamping = 500f;
    [SerializeField] private float stageForceLimit = 5000f;
    [SerializeField] private bool autoAssignButtons = true;

    [SerializeField] private bool showAdvanced;
    [SerializeField] private bool showPreview = true;
    private Vector2 scroll;

    // The preview draws into the Scene view while the window is open. Which way a bar slides is the
    // one thing this tool has to GUESS (it reads the channel's long axis and points it up the robot),
    // so the guess is drawn before you commit to it rather than discovered in Play.
    void OnEnable() { SceneView.duringSceneGui += OnSceneGUI; }
    void OnDisable() { SceneView.duringSceneGui -= OnSceneGUI; }

    [MenuItem("Tools/RoboSim/Robot/Mechanisms/Build Cascade Lift", false, 21)]
    private static void Open()
    {
        CascadeBuilderWindow window = GetWindow<CascadeBuilderWindow>(true, Title, true);
        window.minSize = new Vector2(500f, 640f);
        window.Show();
    }

    void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.HelpBox(
            "Rigs a telescoping cascade and puts it on one button pair. Add a block per bar, bottom " +
            "first — bar 1 slides on the robot, bar 2 slides on bar 1, and so on.\n\n" +
            "   Parts on this bar  =  everything bolted to it: motors, sprockets, pulleys, string mounts\n" +
            "   C-channel(s)       =  that bar's channels (group both under one empty)\n" +
            "   Rides with the lift  =  the claw arm and its claw\n\n" +
            "The channel bucket is separate because the build reads the slide DIRECTION and the travel " +
            "off it — that's what lets a slightly angled cascade lean the way it really leans.\n\n" +
            "Leave the channel that's BOLTED TO THE ROBOT out entirely: every bar you list slides.\n" +
            "Build the drivetrain, the arm and the claw FIRST — this tool moves them onto the top bar.",
            MessageType.Info);

        showPreview = EditorGUILayout.ToggleLeft(new GUIContent(
            "Show slide directions in the Scene view",
            "Draws each bar's slide direction and how far it goes. If an arrow points the wrong way " +
            "here, the bar will slide the wrong way after you build."), showPreview);

        RobotMechanisms registry = ResolveRegistry();
        DrawExistingRig(registry);

        // Reparenting into an articulation tree is not something a prefab instance can record as an
        // override — the same requirement (and wording) as Build Claw and Build Chain.
        if (PrefabStageUtility.GetCurrentPrefabStage() == null)
            EditorGUILayout.HelpBox(
                "You're not in Prefab Mode. This tool reparents parts, which a prefab instance can't " +
                "store as an override — open the robot prefab first (double-click it) or your work " +
                "won't survive.", MessageType.Warning);

        EditorGUILayout.Space();
        displayName = EditorGUILayout.TextField(new GUIContent("Lift name",
            "Shown on the Configure Controller screen."), displayName);

        DrawBars(registry);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Rides with the lift", EditorStyles.boldLabel);
        MechanismBuildUtil.DrawGoList("Carried parts",
            "The claw arm and its claw — anything that moves WITH the lift without being part of it. " +
            "They're reparented onto the top bar, so their own joints keep working while the lift " +
            "carries them. Don't list the bars themselves here.", ridesAlong);
        if (CountNonNull(ridesAlong) > 0 && bars.Count > 0)
        {
            var choices = new string[bars.Count + 1];
            choices[0] = "Top bar (normal)";
            for (int i = 0; i < bars.Count; i++) choices[i + 1] = $"Bar {i + 1}";
            int current = attachToBarIndex < 0 ? 0 : Mathf.Min(attachToBarIndex + 1, bars.Count);
            int picked = EditorGUILayout.Popup(new GUIContent("Mounted on",
                "Which bar the carried parts bolt to. The top one unless your arm mounts lower down."),
                current, choices);
            attachToBarIndex = picked == 0 ? -1 : picked - 1;
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Motion", EditorStyles.boldLabel);
        oneAtATime = EditorGUILayout.Popup(new GUIContent("Bars move",
            "How the stages share one press. Both are real builds — pick what your cascade does."),
            oneAtATime ? 1 : 0, new[] { "All at the same time", "One at a time" }) == 1;
        if (oneAtATime)
            topFirst = EditorGUILayout.Popup(new GUIContent("  Order",
                "Which end runs out first. Either is fine — it just must not be random."),
                topFirst ? 1 : 0, new[] { "Ascending (bottom bar first)", "Descending (top bar first)" }) == 1;

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Travel + feel", EditorStyles.boldLabel);
        overlapHoles = EditorGUILayout.FloatField(new GUIContent("Overlap (holes)",
            "How many holes of channel stay overlapped at full extension — a bar can't come all the " +
            "way out or it falls off. 2 is the usual build; 1 reaches a little higher."), overlapHoles);
        reverseDirection = EditorGUILayout.Toggle(new GUIContent("Slide the other way",
            "For CAD drawn already extended, or a cascade that reaches downward."), reverseDirection);
        raiseSeconds = EditorGUILayout.FloatField(new GUIContent("Raise time (s)",
            "Seconds to extend fully while holding the button. Editable live afterward on the " +
            "CascadeLift component — no rebuild."), raiseSeconds);
        autoAssignButtons = EditorGUILayout.Toggle(new GUIContent("Auto-assign buttons",
            "Map the lift to the next free button(s). Off keeps whatever it's mapped to now."),
            autoAssignButtons);

        showAdvanced = EditorGUILayout.Foldout(showAdvanced, "Advanced", true);
        if (showAdvanced)
        {
            holePitch = EditorGUILayout.FloatField(new GUIContent("Hole pitch (units)",
                "Distance between two holes. VEX C-channel is 0.5 in = 0.0127 m, and this project's " +
                "world is 10x (1 unit = 0.1 m), so 0.127."), holePitch);
            stageStiffness = EditorGUILayout.FloatField(new GUIContent("Stage stiffness",
                "Position spring holding each bar at its commanded height."), stageStiffness);
            stageDamping = EditorGUILayout.FloatField(new GUIContent("Stage damping",
                "Raise it if a bar rings at the end of its travel."), stageDamping);
            stageForceLimit = EditorGUILayout.FloatField(new GUIContent("Stage force limit",
                "The lift's stall force. Gravity here is 10x, so a claw on a 3-stage lift sags on a " +
                "small limit — raise this if the lift droops, lower it if it shoves the field around."),
                stageForceLimit);
        }

        EditorGUILayout.Space();
        if (GUILayout.Button("Build Cascade Lift", GUILayout.Height(32)))
        {
            try
            {
                string report = CascadeSetup.Build(BuildOptions(), useUndo: true);
                EditorUtility.DisplayDialog(Title, report, "OK");
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog(Title, "Couldn't build the cascade.\n\n" + e.Message, "OK");
                Debug.LogException(e);
            }
        }

        EditorGUILayout.EndScrollView();
    }

    private CascadeSetup.Options BuildOptions() => new CascadeSetup.Options
    {
        displayName = displayName,
        bars = bars,
        ridesAlong = ridesAlong,
        attachToBarIndex = attachToBarIndex,
        oneAtATime = oneAtATime,
        topFirst = topFirst,
        overlapHoles = overlapHoles,
        holePitch = holePitch,
        reverseDirection = reverseDirection,
        raiseSeconds = raiseSeconds,
        stageStiffness = stageStiffness,
        stageDamping = stageDamping,
        stageForceLimit = stageForceLimit,
        autoAssignButtons = autoAssignButtons,
    };

    private void LoadRig(CascadeRig rig)
    {
        displayName = rig.displayName;
        bars = CloneBars(rig.bars);
        ridesAlong = new List<GameObject>(rig.ridesAlong ?? new List<GameObject>());
        attachToBarIndex = rig.attachToBarIndex;
        oneAtATime = rig.oneAtATime;
        topFirst = rig.topFirst;
        overlapHoles = rig.overlapHoles;
        holePitch = rig.holePitch > 1e-5f ? rig.holePitch : CascadeSetup.DefaultHolePitch;
        reverseDirection = rig.reverseDirection;
        raiseSeconds = rig.raiseSeconds;
        stageStiffness = rig.stageStiffness;
        stageDamping = rig.stageDamping;
        stageForceLimit = rig.stageForceLimit;
        autoAssignButtons = rig.autoAssignButtons;
    }

    // Deep copy, so editing the form doesn't quietly rewrite the built rig before Build is pressed.
    private static List<CascadeRig.Bar> CloneBars(List<CascadeRig.Bar> source)
    {
        var copy = new List<CascadeRig.Bar>();
        if (source == null) return copy;
        foreach (CascadeRig.Bar b in source)
        {
            if (b == null) continue;
            copy.Add(new CascadeRig.Bar
            {
                parts = new List<GameObject>(b.parts ?? new List<GameObject>()),
                channels = new List<GameObject>(b.channels ?? new List<GameObject>()),
                travelOverride = b.travelOverride,
                builtLink = b.builtLink,
                builtTravel = b.builtTravel,
            });
        }
        return copy;
    }

    // --- Sub-editors ------------------------------------------------------------------------------

    private void DrawBars(RobotMechanisms registry)
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Bars (bottom first)", EditorStyles.boldLabel);

        int removeAt = -1;
        for (int i = 0; i < bars.Count; i++)
        {
            CascadeRig.Bar bar = bars[i];
            if (bar == null) bars[i] = bar = new CascadeRig.Bar();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(i == 0
                        ? "Bar 1 — slides on the robot"
                        : $"Bar {i + 1} — slides on bar {i}", EditorStyles.boldLabel);
                    if (GUILayout.Button("X", GUILayout.Width(24))) removeAt = i;
                }

                MechanismBuildUtil.DrawGoList("Parts on this bar",
                    "Everything bolted to this bar EXCEPT its channels — motors, sprockets, pulleys, " +
                    "string mounts, brackets. It all welds into one moving link.", bar.parts);
                MechanismBuildUtil.DrawGoList("C-channel(s)",
                    "This bar's channel(s) — group both under one empty and drop it here. The build " +
                    "reads the slide direction and the maximum travel off the longest one.", bar.channels);

                DrawMeasuredTravel(bar, i, registry);
                bar.travelOverride = EditorGUILayout.FloatField(new GUIContent("Travel override",
                    "Force how far this bar slides, in world units (1 unit = 0.1 m). 0 = work it out " +
                    "from the channel."), bar.travelOverride);
            }
        }
        if (removeAt >= 0) bars.RemoveAt(removeAt);
        if (GUILayout.Button("Add bar", GUILayout.Width(120))) bars.Add(new CascadeRig.Bar());
    }

    // What the build WILL do with this bar, shown before committing: how long its channel measured,
    // roughly how many holes that is, and the travel that falls out after the overlap is taken off.
    private void DrawMeasuredTravel(CascadeRig.Bar bar, int index, RobotMechanisms registry)
    {
        Transform frame = registry != null ? registry.transform : null;
        bool measured = CascadeSetup.TryBarAxis(bar, frame, out _, out float length);
        float previous = index > 0 ? CascadeSetup.ChannelLength(bars[index - 1]) : 0f;
        float travel = CascadeSetup.ResolveTravel(bar, length, previous, overlapHoles, holePitch);

        if (!measured && bar.travelOverride <= 1e-4f)
        {
            EditorGUILayout.HelpBox("No C-channel to measure — add one, or set a travel override.",
                MessageType.Warning);
            return;
        }
        string holes = length > 1e-4f && holePitch > 1e-5f
            ? $" (~{Mathf.RoundToInt(length / holePitch)} holes)" : "";
        string source = bar.travelOverride > 1e-4f ? "override" : "measured";
        EditorGUILayout.LabelField(measured
            ? $"channel {length:F2} u{holes}  ->  travel {travel:F2} u ({source})"
            : $"travel {travel:F2} u ({source}) — direction defaults to straight up",
            EditorStyles.miniLabel);
    }

    // The cascade already on this robot, so it can be re-opened or deleted without hunting the
    // hierarchy — same in-place management as the claw, pneumatic and chain builders.
    private void DrawExistingRig(RobotMechanisms registry)
    {
        if (registry == null) return;
        CascadeRig rig = registry.GetComponentInChildren<CascadeRig>(true);
        if (rig == null) return;

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Existing cascade", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField($"{rig.displayName}  ({rig.bars.Count} bars)");
            if (GUILayout.Button("Edit", GUILayout.Width(50))) { LoadRig(rig); GUIUtility.ExitGUI(); }
            if (GUILayout.Button("Delete", GUILayout.Width(60)))
            {
                try
                {
                    string report = CascadeSetup.Strip(registry, rig, useUndo: true);
                    EditorUtility.DisplayDialog(Title, report, "OK");
                }
                catch (Exception e)
                {
                    EditorUtility.DisplayDialog(Title, "Couldn't delete the cascade.\n\n" + e.Message, "OK");
                    Debug.LogException(e);
                }
                GUIUtility.ExitGUI();   // the rig just went away under this layout
            }
        }
    }

    // --- Scene preview ----------------------------------------------------------------------------

    private void OnSceneGUI(SceneView view)
    {
        if (!showPreview) return;
        RobotMechanisms registry = ResolveRegistry();
        Transform frame = registry != null ? registry.transform : null;

        for (int i = 0; i < bars.Count; i++)
        {
            CascadeRig.Bar bar = bars[i];
            if (bar == null) continue;
            if (!CascadeSetup.TryBarCenter(bar, out Vector3 center)) continue;

            bool measured = CascadeSetup.TryBarAxis(bar, frame, out Vector3 axis, out float length);
            if (!measured) axis = frame != null ? frame.up : Vector3.up;
            if (reverseDirection) axis = -axis;
            float previous = i > 0 ? CascadeSetup.ChannelLength(bars[i - 1]) : 0f;
            float travel = CascadeSetup.ResolveTravel(bar, length, previous, overlapHoles, holePitch);
            if (travel <= 1e-4f) continue;

            Vector3 tip = center + axis * travel;
            Handles.color = measured ? new Color(0.3f, 0.9f, 1f) : new Color(1f, 0.7f, 0.2f);
            Handles.DrawLine(center, tip, 3f);
            Handles.SphereHandleCap(0, center, Quaternion.identity,
                HandleUtility.GetHandleSize(center) * 0.08f, EventType.Repaint);
            Handles.ConeHandleCap(0, tip, Quaternion.LookRotation(axis),
                HandleUtility.GetHandleSize(tip) * 0.18f, EventType.Repaint);
            Handles.Label(tip, $"Bar {i + 1}: {travel:F2} u" + (measured ? "" : " (no channel — guessing up)"));
        }
    }

    // --- Small helpers ----------------------------------------------------------------------------

    private RobotMechanisms ResolveRegistry()
    {
        var candidates = new List<GameObject>();
        foreach (CascadeRig.Bar bar in bars)
        {
            if (bar == null) continue;
            if (bar.parts != null) candidates.AddRange(bar.parts);
            if (bar.channels != null) candidates.AddRange(bar.channels);
        }
        if (ridesAlong != null) candidates.AddRange(ridesAlong);
        return MechanismBuildUtil.RegistryFromAny(candidates);
    }

    private static int CountNonNull(List<GameObject> list)
    {
        if (list == null) return 0;
        int n = 0;
        foreach (GameObject go in list) if (go != null) n++;
        return n;
    }
}
