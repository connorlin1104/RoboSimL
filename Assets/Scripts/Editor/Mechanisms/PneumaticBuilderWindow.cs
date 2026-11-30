using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MechanismBuildUtil;

// Role-based pneumatics builder (the DR4B builder's sibling). Two modes:
//   • Linear — a cylinder: the ROD (+ anything welded to it) slides out of a stationary BARREL.
//     The rod becomes a prismatic ArticulationBody link driven by a PneumaticActuator between
//     0 and the stroke — a real physical joint, so the rod visibly extends AND can push things.
//     The drive force is uncapped, so the rod always reaches its endpoint (no air-pressure stall).
//   • Rotary — a piston-driven pivot (doinker/flipper/wing). The MOVING METAL becomes a revolute
//     link snapped between two angles. Optionally name the CYLINDER body too: it stays on the
//     chassis and cosmetically swivels about its own mount to stay aimed at the metal (two pivots —
//     one for the metal's hinge, one for the cylinder's mount) so it reads as the piston driving it.
//
// Rebuilds are IN PLACE: the window lists every pneumatic already on the robot (via the
// PneumaticRig record each build leaves on its link); Edit re-opens one into the form, Build
// replaces its joint/actuator/registration/binding for the same link, and Delete strips it —
// no manual clean step between edits, and multiple pneumatics coexist.
//
// Usage: set up the robot first (Set Up Imported Robot), then
// Tools > RoboSim > Robot > Mechanisms > Build Pneumatic. Save to the PREFAB afterward.
public class PneumaticBuilderWindow : EditorWindow
{
    private const string Title = "Build Pneumatic";

    private static readonly string[] ModeLabels =
    {
        "Linear piston (rod slides out of a barrel)",
        "Rotary piston (part swings between two angles)",
    };

    // The three real VEX cylinder bore/stroke classes, plus a free-form escape hatch.
    private enum CylinderSize { Large75, Regular50, Small25, Custom }
    private static readonly string[] CylinderSizeLabels =
    {
        "Large (75 mm)", "Regular (50 mm)", "Small (25 mm)", "Custom (mm)",
    };

    [SerializeField] private PneumaticRig.RigMode mode = PneumaticRig.RigMode.Linear;
    [SerializeField] private GameObject movingPart;   // Linear: the rod. Rotary: the rotating part.
    [SerializeField] private GameObject barrel;       // Linear only
    [SerializeField] private List<GameObject> alsoMove = new List<GameObject>();
    [SerializeField] private CylinderSize cylinderSize = CylinderSize.Large75;
    [SerializeField] private float strokeMm = 75f;
    [SerializeField] private float retractedDeg = 0f;
    [SerializeField] private float extendedDeg = 90f;
    [SerializeField] private PneumaticRig.RigAxis axisPreset = PneumaticRig.RigAxis.Auto;
    [SerializeField] private Vector3 customAxis = Vector3.right;
    [SerializeField] private Vector3 anchor = Vector3.zero;
    [SerializeField] private Transform pivotMarker;
    [SerializeField] private GameObject pneumaticBody;   // Rotary: optional cosmetic cylinder body
    [SerializeField] private GameObject cylinderRod;     // Rotary: optional cosmetic cylinder rod
    [SerializeField] private Transform pneumaticPivot;   // Rotary: optional cylinder mount
    [SerializeField] private bool flipRod;               // Rotary: flip the cosmetic rod's slide direction
    [SerializeField] private bool reverse;
    [SerializeField] private bool startExtended;
    [SerializeField] private bool autoAssignButton = true;
    [SerializeField] private string displayName = "Pneumatic";
    [SerializeField] private Vector2 scroll;

    [MenuItem("Tools/RoboSim/Robot/Mechanisms/Build Pneumatic", false, 23)]
    private static void ShowWindow()
    {
        PneumaticBuilderWindow w = GetWindow<PneumaticBuilderWindow>(Title);
        w.minSize = new Vector2(460f, 560f);
        w.Show();
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.HelpBox(
            "Build a pneumatic on a set-up robot.\n\n" +
            "LINEAR: drag the ROD (extends) and its stationary BARREL in; the rod becomes a real sliding " +
            "joint that pushes things. It always reaches its endpoint (uncapped force).\n\n" +
            "ROTARY (doinker/flipper): the MOVING METAL is the real joint — it swings about its Metal pivot " +
            "between the two angles you set. Optionally add the CYLINDER BODY + ROD and a Pneumatic pivot: " +
            "they cosmetically follow, so the piston looks like it's driving the metal. The two pivots define " +
            "the motion; the angles are your manual knob to make it look right.\n\n" +
            "Rebuilding UPDATES the same pneumatic in place — use the list below to edit or delete existing " +
            "ones. No clean step needed. Apply to the PREFAB afterward.", MessageType.Info);

        RobotMechanisms registry = ResolveRegistry();
        DrawExistingRigs(registry);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Pneumatic", EditorStyles.boldLabel);
        mode = (PneumaticRig.RigMode)EditorGUILayout.Popup(new GUIContent("Mode",
            "Linear = a cylinder whose rod slides out. Rotary = a piston-driven pivot that snaps " +
            "between two angles."), (int)mode, ModeLabels);

        bool linear = mode == PneumaticRig.RigMode.Linear;
        movingPart = (GameObject)EditorGUILayout.ObjectField(new GUIContent(
            linear ? "1. Rod (extends)" : "1. Moving metal part (swings)",
            linear ? "The ONE part that slides out (plus anything in 'Moves with it'). Not the barrel."
                   : "Your MetalPart — the metal that swings about the Metal pivot. This is the ONE real " +
                     "moving joint; the cylinder body/rod just follow it. Add extra co-moving parts under 'Moves with it'."),
            movingPart, typeof(GameObject), true);
        if (linear)
            barrel = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Barrel (stationary)",
                "The cylinder body the rod slides out of. Stays welded to the chassis; also gives the " +
                "Auto axis its direction (barrel center → rod center)."), barrel, typeof(GameObject), true);

        if (GUILayout.Button("Auto-fill from names (best guess)", GUILayout.Width(220))) AutoFillByName(registry);

        EditorGUILayout.LabelField(new GUIContent("Moves with it",
            "Extra parts welded into the moving link (a clamp bolted to the rod, the doinker's hook). " +
            "Leave the barrel/motor housing out."), EditorStyles.miniBoldLabel);
        for (int i = 0; i < alsoMove.Count; i++)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                alsoMove[i] = (GameObject)EditorGUILayout.ObjectField(alsoMove[i], typeof(GameObject), true);
                if (GUILayout.Button("X", GUILayout.Width(24))) { alsoMove.RemoveAt(i); i--; }
            }
        }
        if (GUILayout.Button("Add Part", GUILayout.Width(100))) alsoMove.Add(null);

        EditorGUILayout.Space();
        if (linear)
        {
            DrawCylinderSize("Cylinder size (stroke)",
                "How far the rod slides out. Pick the real cylinder class on this model — VEX cylinders come " +
                "in Large (75 mm), Regular (50 mm) and Small (25 mm); Custom for anything else.");
        }
        else
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Swing angles (your manual knob)", EditorStyles.boldLabel);
            retractedDeg = EditorGUILayout.FloatField(new GUIContent("Retracted angle (deg)",
                "The metal's angle at REST (piston in). Usually 0."), retractedDeg);
            extendedDeg = EditorGUILayout.FloatField(new GUIContent("Extended angle (deg)",
                "The metal's angle when FIRED (piston out). Tune this so the swing matches the real doinker — " +
                "the cylinder body/rod follow automatically, so this one number sets the whole look."), extendedDeg);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Pivot points (define the motion)", EditorStyles.boldLabel);
            pivotMarker = (Transform)EditorGUILayout.ObjectField(new GUIContent("2. Metal pivot point",
                "Your MetalPivotPoint — a child empty/spacer sitting exactly on the hinge the metal swings " +
                "about (same idea as the DR4B pivot spacer). This is the joint's pivot."),
                pivotMarker, typeof(Transform), true);
            pneumaticPivot = (Transform)EditorGUILayout.ObjectField(new GUIContent("3. Pneumatic pivot",
                "Your Pneumatic Pivot — the empty where the cylinder is PINNED to the chassis. The cylinder " +
                "body swivels about this point and the rod slides through it as the metal moves."),
                pneumaticPivot, typeof(Transform), true);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(new GUIContent("Cylinder parts (cosmetic — they follow the metal)",
                "The body swivels about the Pneumatic pivot to stay aimed at the metal; the rod swivels with it " +
                "AND slides out to reach the metal (the visible stroke). Neither gets a joint — they're posed " +
                "each frame off the two pivots. Leave both empty to just swing the metal with no cylinder motion."),
                EditorStyles.boldLabel);
            pneumaticBody = (GameObject)EditorGUILayout.ObjectField(new GUIContent("4. Cylinder body",
                "Your CylinderBody — the barrel. Stays pinned at the Pneumatic pivot and only swivels."),
                pneumaticBody, typeof(GameObject), true);
            cylinderRod = (GameObject)EditorGUILayout.ObjectField(new GUIContent("5. Cylinder rod",
                "Your CylinderRod — the part that extends. Swivels with the body and slides out along the " +
                "cylinder axis as the metal swings."),
                cylinderRod, typeof(GameObject), true);
            if (cylinderRod != null)
            {
                DrawCylinderSize("Cylinder size (rod travel)",
                    "How far the rod slides out at full swing. Pick the real cylinder class on this model — " +
                    "VEX cylinders are Large (75 mm), Regular (50 mm) or Small (25 mm); Custom for anything else. " +
                    "The rod extends 0 → this over the retracted→extended swing.");
                flipRod = EditorGUILayout.Toggle(new GUIContent("Flip rod direction",
                    "If the rod slides IN when the metal fires (extended looks retracted) and OUT when it rests, " +
                    "tick this to invert the rod's slide. Depends on how the cylinder CAD is modeled — cosmetic only."),
                    flipRod);
            }
        }

        axisPreset = (PneumaticRig.RigAxis)EditorGUILayout.EnumPopup(new GUIContent(
            linear ? "Slide axis (link-local)" : "Hinge axis (link-local)",
            linear
                ? "Auto prefers the barrel→rod direction when a barrel is set. X/Y/Z/Custom set it by hand."
                : "Auto uses the drivetrain's left↔right (lateral) axis — the same hinge axis the DR4B arms " +
                  "use, so a doinker swings up/over instead of sideways. X/Y/Z/Custom set it by hand."),
            axisPreset);
        if (axisPreset == PneumaticRig.RigAxis.Custom)
            customAxis = EditorGUILayout.Vector3Field("Custom axis", customAxis);
        if (axisPreset != PneumaticRig.RigAxis.Auto && (linear || pivotMarker == null))
            anchor = EditorGUILayout.Vector3Field(new GUIContent("Anchor (link-local)",
                "Pivot/slide origin in the link's local space. 0 = the link origin (the usual case)."), anchor);

        reverse = EditorGUILayout.Toggle(new GUIContent("Reverse direction",
            "Flip if it starts at the wrong end (swaps the two endpoints)."), reverse);
        startExtended = EditorGUILayout.Toggle(new GUIContent("Start extended",
            "Begin the match with the piston extended instead of retracted."), startExtended);
        autoAssignButton = EditorGUILayout.Toggle(new GUIContent("Auto-assign button",
            "Map this pneumatic to the next free controller button as a toggle."), autoAssignButton);
        displayName = EditorGUILayout.TextField(new GUIContent("Name (config label)",
            "What the Configure Controller screen shows for this pneumatic."), displayName);

        EditorGUILayout.Space();
        if (GUILayout.Button("Build / Update Pneumatic", GUILayout.Height(32)))
        {
            try
            {
                string report = PneumaticSetup.Build(BuildOptions(), useUndo: true);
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

    // The already-built pneumatics on this robot, each editable/deletable in place.
    private void DrawExistingRigs(RobotMechanisms registry)
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Existing pneumatics on this robot", EditorStyles.boldLabel);
        if (registry == null)
        {
            EditorGUILayout.HelpBox("Select the robot (or drag one of its parts into a slot) to list " +
                                    "and edit its pneumatics.", MessageType.None);
            return;
        }

        PneumaticRig[] rigs = registry.GetComponentsInChildren<PneumaticRig>(true);
        if (rigs.Length == 0)
        {
            EditorGUILayout.LabelField("(none yet)", EditorStyles.miniLabel);
            return;
        }

        foreach (PneumaticRig rig in rigs)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"• {rig.displayName}  ({rig.mode}, on '{rig.name}')");
                if (GUILayout.Button("Edit", GUILayout.Width(50))) LoadRig(rig);
                if (GUILayout.Button("Delete", GUILayout.Width(60)))
                {
                    if (EditorUtility.DisplayDialog(Title,
                        $"Delete the pneumatic '{rig.displayName}' on '{rig.name}'? The part becomes a " +
                        "plain welded mesh again (its geometry is kept).", "Delete", "Cancel"))
                    {
                        string report = PneumaticSetup.Strip(registry, rig, useUndo: true);
                        EditorUtility.DisplayDialog(Title, report, "OK");
                        GUIUtility.ExitGUI(); // the rigs array just changed under this loop
                    }
                }
            }
        }
        if (GUILayout.Button("New Pneumatic (clear form)", GUILayout.Width(200))) ClearForm();
    }

    private void LoadRig(PneumaticRig rig)
    {
        mode = rig.mode;
        movingPart = rig.gameObject;
        barrel = rig.barrel;
        alsoMove = new List<GameObject>(rig.alsoMove ?? new List<GameObject>());
        strokeMm = rig.strokeMm;
        cylinderSize = SizeFromStroke(rig.strokeMm);
        retractedDeg = rig.retractedDeg;
        extendedDeg = rig.extendedDeg;
        axisPreset = rig.axisPreset;
        customAxis = rig.customAxis;
        anchor = rig.anchor;
        pivotMarker = rig.pivotMarker;
        pneumaticBody = rig.pneumaticBody;
        cylinderRod = rig.cylinderRod;
        pneumaticPivot = rig.pneumaticPivot;
        flipRod = rig.flipRod;
        reverse = rig.reverse;
        startExtended = rig.startExtended;
        autoAssignButton = rig.autoAssignButton;
        displayName = rig.displayName;
        Repaint();
    }

    private void ClearForm()
    {
        mode = PneumaticRig.RigMode.Linear;
        movingPart = null; barrel = null; pivotMarker = null;
        pneumaticBody = null; cylinderRod = null; pneumaticPivot = null; flipRod = false;
        alsoMove.Clear();
        strokeMm = 75f; cylinderSize = CylinderSize.Large75; retractedDeg = 0f; extendedDeg = 90f;
        axisPreset = PneumaticRig.RigAxis.Auto; customAxis = Vector3.right; anchor = Vector3.zero;
        reverse = false; startExtended = false; autoAssignButton = true;
        displayName = "Pneumatic";
        Repaint();
    }

    // Cylinder-size picker: the preset classes lock the stroke; Custom exposes a free-form mm field.
    // Shared by both modes — Linear uses it as the joint stroke, Rotary as the cosmetic rod travel.
    private void DrawCylinderSize(string label, string tip)
    {
        cylinderSize = (CylinderSize)EditorGUILayout.Popup(new GUIContent(label, tip), (int)cylinderSize, CylinderSizeLabels);
        switch (cylinderSize)
        {
            case CylinderSize.Large75:   strokeMm = 75f; break;
            case CylinderSize.Regular50: strokeMm = 50f; break;
            case CylinderSize.Small25:   strokeMm = 25f; break;
            case CylinderSize.Custom:
                strokeMm = EditorGUILayout.FloatField(new GUIContent("Custom stroke (mm)",
                    "How far the rod extends, in millimeters."), strokeMm);
                break;
        }
        EditorGUILayout.LabelField(" ", $"= {strokeMm / PneumaticSetup.MmPerUnit:0.###} world units ({strokeMm / 1000f:0.###} m)");
        if (strokeMm > 1000f)
            EditorGUILayout.HelpBox("Over 1 m — a real cylinder is a few cm. A big number here launches the " +
                "part across the field (the old 654V bug). Millimeters, not units.", MessageType.Warning);
    }

    private static CylinderSize SizeFromStroke(float mm)
        => Mathf.Approximately(mm, 75f) ? CylinderSize.Large75
         : Mathf.Approximately(mm, 50f) ? CylinderSize.Regular50
         : Mathf.Approximately(mm, 25f) ? CylinderSize.Small25
         : CylinderSize.Custom;

    // Fill empty rod/barrel slots from name tokens under the robot — a best guess to verify.
    private void AutoFillByName(RobotMechanisms registry)
    {
        if (registry == null)
        {
            EditorUtility.DisplayDialog(Title, "Select the robot (or a part of it) in the Hierarchy first.", "OK");
            return;
        }
        string[] rodTokens = { "rod", "piston", "ram", "plunger" };
        string[] barrelTokens = { "cylinder", "barrel", "solenoid", "pneumatic", "tube" };
        foreach (Transform t in registry.GetComponentsInChildren<Transform>(true))
        {
            if (t.GetComponent<ArticulationBody>() != null) continue;                 // already rigged
            if (t.GetComponentsInChildren<Renderer>(true).Length == 0) continue;      // nothing to move
            string n = Normalize(t.name);
            if (movingPart == null && Matches(n, rodTokens)) { movingPart = t.gameObject; continue; }
            if (barrel == null && Matches(n, barrelTokens)) barrel = t.gameObject;
        }
        Repaint();
    }

    private static bool Matches(string normalized, string[] tokens)
    {
        foreach (string token in tokens) if (normalized.Contains(token)) return true;
        return false;
    }

    private static string Normalize(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private RobotMechanisms ResolveRegistry()
        => MechanismBuildUtil.RegistryFromAny(new[] { movingPart, barrel });

    private PneumaticSetup.Options BuildOptions() => new PneumaticSetup.Options
    {
        link = movingPart,
        mode = mode,
        barrel = barrel,
        alsoMove = alsoMove,
        strokeMm = strokeMm,
        retractedDeg = retractedDeg,
        extendedDeg = extendedDeg,
        axisPreset = axisPreset,
        customAxis = customAxis,
        anchor = anchor,
        pivotMarker = pivotMarker,
        pneumaticBody = pneumaticBody,
        cylinderRod = cylinderRod,
        pneumaticPivot = pneumaticPivot,
        flipRod = flipRod,
        reverse = reverse,
        startExtended = startExtended,
        autoAssignButton = autoAssignButton,
        displayName = displayName,
    };
}
