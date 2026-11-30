using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Role-based DR4B lift builder with an ADDITIVE two-stage movement model. The user drops model groups
// into three PURELY TRANSLATIONAL movement buckets — First Stage (up + forward), Second Stage (adds the
// opposing/crane reach on top), Scoring (rides the top) — plus two pivot slots and two arm slots. Only
// the ARMS rotate: first arms pivot at their fixed connection to the stationary channel; second arms
// pivot at the (rising) second sprocket. A hidden motor is the ONE real joint; everything else is a
// transform follower (stable). The imported model is never reparented; only the stack carriage moves.
//
// Usage: set up the robot + intake first, then Tools > RoboSim > Robot > Mechanisms > Build DR4B Lift.
public class Dr4bLiftBuilderWindow : EditorWindow
{
    private const string Title = "Build DR4B Lift";

    // Movement buckets (purely translational).
    [SerializeField] private List<GameObject> firstStageMove = new List<GameObject>();
    [SerializeField] private List<GameObject> secondStageMove = new List<GameObject>();
    [SerializeField] private List<GameObject> scoring = new List<GameObject>();
    // Pivots (2 each, left+right; share height = the pivot axis).
    [SerializeField] private List<GameObject> firstArmPivots = new List<GameObject>();   // fixed, on the stationary channel
    [SerializeField] private List<GameObject> secondArmPivots = new List<GameObject>();  // the second sprockets (rise with stage 1)
    // Arms (rotate; may also hold parts that follow the arms).
    [SerializeField] private List<GameObject> firstArms = new List<GameObject>();
    [SerializeField] private List<GameObject> secondArms = new List<GameObject>();

    // Tuning. Defaults are 654V's current TUNED, working values, so a rebuild reproduces the dialed-in lift.
    [SerializeField] private float stage1Rise = 3f;
    [SerializeField] private float stage1Forward = -0.1f;
    [SerializeField] private float stage2Rise = 3.3f;
    [SerializeField] private float stage2Forward = -1.5f;
    [SerializeField] private float firstStageAngle = -90f;
    [SerializeField] private float secondStageAngle = 90f;
    [SerializeField] private bool reverseDriver = false;
    [SerializeField] private bool autoLateralAxis = true;
    [SerializeField] private bool arms4Bar = true;
    [SerializeField] private float holdFriction = 8f;
    [SerializeField] private float liftRaiseSeconds = 2.0f;
    [SerializeField] private bool autoAssignButtons = true;
    [SerializeField] private string liftDisplayName = "DR4B Lift";

    [SerializeField] private Vector2 scroll;

    [MenuItem("Tools/RoboSim/Robot/Mechanisms/Build DR4B Lift", false, 20)]
    private static void ShowWindow()
    {
        Dr4bLiftBuilderWindow w = GetWindow<Dr4bLiftBuilderWindow>(Title);
        w.minSize = new Vector2(480f, 700f);
        w.Show();
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.HelpBox(
            "Assign your DR4B, then Build. A hidden motor drives it; ONLY the arms rotate — everything in " +
            "the movement buckets purely translates.\n" +
            "• First Stage movement = everything that moves (up + forward): the moving C-channel, the driving " +
            "sprockets, brackets, etc.\n" +
            "• Second Stage movement = the subset that ALSO does the opposing/crane motion (added on top).\n" +
            "• Scoring = the scoring parts (ride the top; the stack rides here, orientation kept).\n" +
            "• First-arm pivots = the 2 fixed points where the first arms meet the stationary channel.\n" +
            "• Second-arm pivots = the 2 second sprockets (they rise; second arms pivot at their height).\n" +
            "Leave the stationary channel / screws / unrelated parts unassigned.\n\n" +
            "Set up the robot (Set Up Imported Robot) and its intake (Add Intake) first.",
            MessageType.Info);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Clean / reset", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("Select the robot (or any DR4B part) and click Clean to strip ALL old lift " +
            "wiring off it (old + current followers, couplers, the hidden motor + carriage, lift bodies/" +
            "mechanisms) and restore the parts to plain meshes. Wheels, intake, and your meshes are kept.", MessageType.None);
        if (GUILayout.Button("Clean DR4B lift off the robot"))
            DoClean();

        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Auto-fill roles by name (best guess)")) AutoFillByName();
            if (GUILayout.Button("Clear all slots", GUILayout.Width(110))) ClearAllSlots();
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Movement (purely translational)", EditorStyles.boldLabel);
        MechanismBuildUtil.DrawGoList("First Stage movement", "Everything that moves — translates up + forward. Includes the driving sprockets (they just ride).", firstStageMove);
        MechanismBuildUtil.DrawGoList("Second Stage movement", "The subset that ALSO does the opposing/crane motion (added on top of the first).", secondStageMove);
        MechanismBuildUtil.DrawGoList("Scoring mechanism", "The scoring parts — ride the top (first + second stage), orientation kept. The held stack rides here.", scoring);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Pivots (2 each — left + right, same height)", EditorStyles.boldLabel);
        MechanismBuildUtil.DrawGoList("First-arm pivots (fixed)", "The 2 points where the first arms connect to the stationary channel. Fixed — the first arms rotate about the nearest one.", firstArmPivots);
        MechanismBuildUtil.DrawGoList("Second-arm pivots (rise)", "The 2 second sprockets. They rise with the first stage; the second arms rotate about the nearest one's height.", secondArmPivots);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Arms (rotate; may include parts that follow them)", EditorStyles.boldLabel);
        MechanismBuildUtil.DrawGoList("First stage arms", "Scissor about the nearest first-arm pivot. Add anything that rotates with them.", firstArms);
        MechanismBuildUtil.DrawGoList("Second stage arms", "Counter-scissor about the nearest second sprocket. Add anything that rotates with them.", secondArms);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Tuning", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("First stage (everything moves)", EditorStyles.miniBoldLabel);
        firstStageAngle = EditorGUILayout.FloatField(new GUIContent("  Arm rotation (deg)", "How many DEGREES the first-stage arms rotate at full lift. Signed — flip the sign if they swing the wrong way."), firstStageAngle);
        stage1Rise = EditorGUILayout.FloatField(new GUIContent("  Rise up", "How far the first stage lifts at full lift (1 unit = 0.1 m)."), stage1Rise);
        stage1Forward = EditorGUILayout.FloatField(new GUIContent("  Forward", "Forward drift at full lift (toward the stationary channel). Signed."), stage1Forward);
        EditorGUILayout.LabelField("Second stage (subset + scoring, ADDED on top)", EditorStyles.miniBoldLabel);
        secondStageAngle = EditorGUILayout.FloatField(new GUIContent("  Arm rotation (deg)", "How many DEGREES the second-stage arms rotate at full lift. Signed — usually opposite the first (the 'reverse')."), secondStageAngle);
        stage2Rise = EditorGUILayout.FloatField(new GUIContent("  Rise up", "Extra up for the second stage at full lift."), stage2Rise);
        stage2Forward = EditorGUILayout.FloatField(new GUIContent("  Forward", "Extra forward reach for the second stage. Signed — negative pulls it back."), stage2Forward);
        reverseDriver = EditorGUILayout.Toggle(new GUIContent("Reverse driver", "Flip if the UP button lowers the lift."), reverseDriver);
        autoLateralAxis = EditorGUILayout.Toggle(new GUIContent("Auto hinge axis (from drivetrain)", "Derive the arm hinge axis from the left/right wheels."), autoLateralAxis);
        arms4Bar = EditorGUILayout.Toggle(new GUIContent("Arms are 4-bar (per-bar pivots)", "Each arm group is a parallelogram of parallel bars (an upper + a lower/support bar with different pins): rotate EACH bar about its own base so the support bars don't swing off their connection. Big head assemblies auto-stay rigid."), arms4Bar);
        holdFriction = EditorGUILayout.FloatField(new GUIContent("Hold friction", "Driver joint friction so the lift self-holds when released."), holdFriction);
        liftRaiseSeconds = EditorGUILayout.FloatField(new GUIContent("Lift raise time (s)", "Seconds to raise fully while holding the UP button. Lower = faster. Hold to lift; it stops at the top. Editable live afterward on the Dr4bLift component (no rebuild)."), liftRaiseSeconds);
        autoAssignButtons = EditorGUILayout.Toggle(new GUIContent("Auto-assign buttons", "Map the lift to the next free up/down pair (intake holds R1/R2, so lift -> L1/L2). Score is on the A button."), autoAssignButtons);
        liftDisplayName = EditorGUILayout.TextField(new GUIContent("Lift name (config label)", "What the Configure Controller screen shows for this lift. Set it to anything — it's independent of the hidden motor's object name, and persists on Build."), liftDisplayName);

        EditorGUILayout.Space();
        if (GUILayout.Button("Build DR4B Lift", GUILayout.Height(32)))
        {
            try
            {
                string report = Dr4bLiftSetup.Build(BuildOptions(), useUndo: true);
                EditorUtility.DisplayDialog(Title, report, "OK");
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog(Title, e.Message, "OK");
                Debug.LogException(e);
            }
        }

        EditorGUILayout.EndScrollView();
    }

    private Dr4bLiftSetup.Options BuildOptions() => new Dr4bLiftSetup.Options
    {
        firstStageMove = firstStageMove,
        secondStageMove = secondStageMove,
        scoring = scoring,
        firstArmPivots = firstArmPivots,
        secondArmPivots = secondArmPivots,
        firstArms = firstArms,
        secondArms = secondArms,
        stage1Rise = stage1Rise,
        stage1Forward = stage1Forward,
        stage2Rise = stage2Rise,
        stage2Forward = stage2Forward,
        firstStageAngle = firstStageAngle,
        secondStageAngle = secondStageAngle,
        reverseDriver = reverseDriver,
        autoLateralAxis = autoLateralAxis,
        arms4Bar = arms4Bar,
        holdFriction = holdFriction,
        liftRaiseSeconds = liftRaiseSeconds,
        autoAssignButtons = autoAssignButtons,
        liftDisplayName = liftDisplayName,
    };

    private RobotMechanisms ResolveRegistry()
    {
        var candidates = new List<GameObject>();
        foreach (var list in new[] { firstStageMove, scoring, secondArmPivots, firstArms, secondArms, firstArmPivots })
            candidates.AddRange(list);
        return MechanismBuildUtil.RegistryFromAny(candidates);
    }

    // ---- Auto-fill roles by node name ------------------------------------------------------------
    private enum Slot { None, Skip, FirstStageMove, SecondStageMove, Scoring, FirstArmPivots, SecondArmPivots, FirstArms, SecondArms }

    private void ClearAllSlots()
    {
        firstStageMove.Clear(); secondStageMove.Clear(); scoring.Clear();
        firstArmPivots.Clear(); secondArmPivots.Clear(); firstArms.Clear(); secondArms.Clear();
        Repaint();
    }

    private void DoClean()
    {
        RobotMechanisms reg = ResolveRegistry();
        if (reg == null) { EditorUtility.DisplayDialog(Title, "Select the robot (or a DR4B part) in the Hierarchy first.", "OK"); return; }
        try
        {
            string r = Dr4bLiftSetup.Clean(reg, useUndo: true);
            ClearAllSlots();
            EditorUtility.DisplayDialog(Title, r, "OK");
        }
        catch (Exception e) { EditorUtility.DisplayDialog(Title, e.Message, "OK"); Debug.LogException(e); }
    }

    private void AutoFillByName()
    {
        RobotMechanisms reg = ResolveRegistry();
        if (reg == null) { EditorUtility.DisplayDialog(Title, "Select the robot (or a DR4B part) in the Hierarchy first.", "OK"); return; }
        ClearAllSlots();
        AutoFillRec(reg.transform, Slot.None);
        string r = "Auto-filled by name (VERIFY each slot, then Build):\n\n" +
            ReportLine("First Stage movement", firstStageMove) +
            ReportLine("Second Stage movement", secondStageMove) +
            ReportLine("Scoring", scoring) +
            ReportLine("First-arm pivots", firstArmPivots) +
            ReportLine("Second-arm pivots", secondArmPivots) +
            ReportLine("First stage arms", firstArms) +
            ReportLine("Second stage arms", secondArms) +
            "\nHeads up: the fixed 'First-arm pivots' (stationary connection points) usually can't be auto-detected " +
            "from names — if that slot is empty, add those 2 manually.";
        EditorUtility.DisplayDialog(Title, r, "OK");
        Repaint();
    }

    // Descend the hierarchy; assign the first named node in each branch to its slot (so a whole folder
    // is one entry). A folder that would be an arm/mover but CONTAINS a sprocket/pivot is split (descend
    // into its children instead). parentHint biases generic 'arm'/'sprocket' children inside a 2nd-stage folder.
    private void AutoFillRec(Transform t, Slot parentHint)
    {
        if (t == null) return;
        if (t.name == "LiftMotor" || t.name == "Dr4bCarriage" || t.name == "Dr4bBallast") return;

        Slot slot = Classify(t.name);
        if (parentHint == Slot.SecondArms)
        {
            if (slot == Slot.FirstArms) slot = Slot.SecondArms;
            if (slot == Slot.FirstStageMove && Norm(t.name).Contains("sprocket")) slot = Slot.SecondArmPivots;
        }
        if (slot == Slot.Skip) return;

        if (slot != Slot.None)
        {
            bool bucketOrArm = slot == Slot.FirstStageMove || slot == Slot.SecondStageMove || slot == Slot.Scoring
                               || slot == Slot.FirstArms || slot == Slot.SecondArms;
            if (bucketOrArm && HasDescendantToken(t, "sprocket", "pivot"))
            {
                Slot hint = (slot == Slot.SecondArms || slot == Slot.SecondStageMove) ? Slot.SecondArms : parentHint;
                foreach (Transform c in t) AutoFillRec(c, hint);
                return;
            }
            AddToSlot(slot, t.gameObject);
            return;   // whole node assigned; don't descend
        }
        foreach (Transform c in t) AutoFillRec(c, parentHint);
    }

    private static Slot Classify(string rawName)
    {
        string n = Norm(rawName);
        if (n.Contains("scoring") || n.Contains("tray")) return Slot.Scoring;
        if (n.Contains("sprocket"))
        {
            if (n.Contains("driv")) return Slot.FirstStageMove;
            if (n.Contains("second") || n.Contains("2")) return Slot.SecondArmPivots;
            return Slot.FirstStageMove;
        }
        if (n.Contains("pivot")) return Slot.FirstArmPivots;
        if (n.Contains("arm")) return n.Contains("second") ? Slot.SecondArms : Slot.FirstArms;
        if (n.Contains("secondstage")) return Slot.SecondArms;
        if (n.Contains("nonstationary") || n.Contains("movingc") || n.Contains("moveswith")) return Slot.FirstStageMove;
        if (n.Contains("firststage")) return Slot.FirstStageMove;
        if (n.Contains("stationarychannel") || n.Contains("screw") || n.Contains("bearing")
            || n.Contains("spacer") || n.Contains("washer") || n.Contains("elsestuff")) return Slot.Skip;
        return Slot.None;
    }

    private static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private bool HasDescendantToken(Transform t, params string[] tokens)
    {
        foreach (Transform d in t.GetComponentsInChildren<Transform>(true))
        {
            if (d == t) continue;
            string n = Norm(d.name);
            foreach (string tok in tokens) if (n.Contains(tok)) return true;
        }
        return false;
    }

    private void AddToSlot(Slot s, GameObject go)
    {
        switch (s)
        {
            case Slot.FirstStageMove: if (!firstStageMove.Contains(go)) firstStageMove.Add(go); break;
            case Slot.SecondStageMove: if (!secondStageMove.Contains(go)) secondStageMove.Add(go); break;
            case Slot.Scoring: if (!scoring.Contains(go)) scoring.Add(go); break;
            case Slot.FirstArmPivots: if (!firstArmPivots.Contains(go)) firstArmPivots.Add(go); break;
            case Slot.SecondArmPivots: if (!secondArmPivots.Contains(go)) secondArmPivots.Add(go); break;
            case Slot.FirstArms: if (!firstArms.Contains(go)) firstArms.Add(go); break;
            case Slot.SecondArms: if (!secondArms.Contains(go)) secondArms.Add(go); break;
        }
    }

    private static string ReportLine(string label, List<GameObject> list)
    {
        if (list.Count == 0) return label + ": (none)\n";
        return label + ": " + string.Join(", ", list.ConvertAll(g => g != null ? g.name : "?")) + "\n";
    }
}
