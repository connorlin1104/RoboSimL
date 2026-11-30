using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;   // CompareFunction, for drawing the hold point through the CAD

// Role-assignment builder for a CLAW — the mechanism most designs in this game share. You drop your
// CAD parts into named buckets and it rigs the whole thing; nothing here needs hand-jointing.
//
// A claw has two independent pneumatic functions, each landing on its own button:
//
//   FLIP  — the whole assembly rotates (typically 180°) so a stack picked up upside down ends up the
//           right way up: pick a cup sitting on a pin, flip, and the pin is on the bottom.
//   CLAMP — the jaws close. Usually two mirrored halves; only the first gets a button, the rest track
//           it through a JointCoupler so one press closes the whole claw.
//
// WHY REAL JOINTS. The DR4B builder fakes its motion with transform followers because a four-bar is a
// closed kinematic loop and an ArticulationBody tree can't express one. A claw is not a loop — it's
// exactly a tree, so it gets real links with live colliders:
//
//   chassis
//   +-- FlipLink              revolute 0 -> flipAngle, PneumaticActuator (Toggle)
//       +-- ClampLink 1       revolute 0 -> closeAngle, PneumaticActuator (Toggle)
//       +-- ClampLink 2..n    revolute, JointCoupler(Position, ratio -1) -> mirrors half 1
//       +-- ClawMouth         trigger + ClawGrab, ClawHoldPoint
//       +-- clamp cylinder    cosmetic, PneumaticSlideFollower
//   flip cylinder             cosmetic, PneumaticSlideFollower (stays on the chassis)
//
// Nothing passes through the jaws, and because the clamp links are CHILDREN of the flip link, "the
// whole claw flips together" falls out of the articulation tree for free.
//
// THE CYLINDERS are cosmetic — they carry no joint. Both halves slide along their own centerline:
// the rod extends and the body recoils the other way, because most claws don't bolt the barrel down
// and letting it float keeps the assembly's center of mass put. The Recoil slider splits the travel
// (0 = barrel bolted, 0.5 = balanced, 1 = the barrel does all the moving).
//
// Usage: open the robot PREFAB (this tool reparents), fill the buckets, Build. If you leave a pivot
// slot empty the build creates a marker for you — drag it onto the edge of the plastic where the part
// should hinge, then Build again to bake it in.
public class ClawBuilderWindow : EditorWindow
{
    private const string Title = "Build Claw";

    private static readonly string[] CylinderSizeLabels =
        { "Large (75 mm)", "Regular (50 mm)", "Small (25 mm)", "Custom" };
    private static readonly float[] CylinderSizeStrokes = { 75f, 50f, 25f };

    [SerializeField] private string displayName = "Claw";

    [SerializeField] private bool showLevel;
    [SerializeField] private List<GameObject> levelParts = new List<GameObject>();
    [SerializeField] private GameObject armDriver;
    [SerializeField] private GameObject levelAxle;
    [SerializeField] private ClawRig.HingeAxis levelAxisPreset = ClawRig.HingeAxis.MatchArm;
    [SerializeField] private Vector3 levelCustomAxis = Vector3.right;
    [SerializeField] private float levelRatio = -1f;
    [SerializeField] private float levelSweepDeg = 180f;
    [SerializeField] private float levelStiffness = 20000f;
    [SerializeField] private float levelDamping = 500f;
    [SerializeField] private bool levelFlipPastMidpoint;
    [SerializeField] private float levelFlipDegrees = 180f;
    [SerializeField] private float levelFlipFraction = 0.5f;
    [SerializeField] private float levelFlipSeconds = 0.3f;
    [SerializeField] private List<GameObject> yawWristParts = new List<GameObject>();
    [SerializeField] private Transform yawWristPivot;

    [SerializeField] private List<GameObject> flippingParts = new List<GameObject>();
    [SerializeField] private float flipAngleDeg = 180f;
    [SerializeField] private Transform flipPivot;
    [SerializeField] private ClawRig.HingeAxis flipAxisPreset = ClawRig.HingeAxis.Auto;
    [SerializeField] private Vector3 flipCustomAxis = Vector3.right;
    [SerializeField] private float flipTravelSeconds = 0.35f;
    [SerializeField] private bool flipStartExtended;
    [SerializeField] private float flipStiffness = 20000f;
    [SerializeField] private float flipDamping = 500f;
    [SerializeField] private GameObject flipCylinderBody;
    [SerializeField] private GameObject flipCylinderRod;
    [SerializeField] private float flipStrokeMm = 75f;
    [SerializeField] private float flipRecoil = 0.5f;
    [SerializeField] private bool flipCylinderReverse;

    [SerializeField] private List<ClawRig.ClampSection> clampSections = new List<ClawRig.ClampSection>();
    [SerializeField] private ClawRig.JawRest clampModelled = ClawRig.JawRest.ModelledOpen;
    [SerializeField] private bool clampStartClosed;
    [SerializeField] private float clampTrimDeg;
    [SerializeField] private float clampStiffness = 20000f;
    [SerializeField] private float clampDamping = 500f;
    [SerializeField] private GameObject clampCylinderBody;
    [SerializeField] private GameObject clampCylinderRod;
    [SerializeField] private float clampStrokeMm = 50f;
    [SerializeField] private float clampRecoil = 0.5f;
    [SerializeField] private bool clampCylinderReverse;

    [SerializeField] private bool enableGrab = true;
    [SerializeField] private bool grabPassThrough = true;
    [SerializeField] private bool grabAutoUpright = true;
    [SerializeField] private Transform holdPoint;
    [SerializeField] private bool autoAssignButtons = true;

    [SerializeField] private bool showAdvanced;
    [SerializeField] private bool showPreview = true;
    private Vector2 scroll;

    // The preview draws into the Scene view for as long as this window is open. Which hinge axis a claw
    // needs isn't derivable from its CAD, so the tool's job is to SHOW you the one it's about to use
    // rather than to keep guessing better.
    void OnEnable() { SceneView.duringSceneGui += OnSceneGUI; }
    void OnDisable() { SceneView.duringSceneGui -= OnSceneGUI; }

    [MenuItem("Tools/RoboSim/Robot/Mechanisms/Build Claw", false, 22)]
    private static void Open()
    {
        ClawBuilderWindow window = GetWindow<ClawBuilderWindow>(true, Title, true);
        window.minSize = new Vector2(480f, 620f);
        window.Show();
    }

    void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.HelpBox(
            "Rigs a claw from your CAD parts and gives you two buttons: FLIP turns the whole claw over " +
            "(180° puts a stack the right way up), CLAMP closes the jaws.\n\n" +
            "Every part goes in exactly ONE bucket — a part listed twice is an error, because it can " +
            "only hinge once. A typical claw:\n" +
            "   Flipping parts  =  the mount the jaws hang off (or the group the claw sits in)\n" +
            "   Clamp half 1 / 2  =  the left jaw / the right jaw (tick Mirror on the second)\n" +
            "   Each cylinder  =  its own barrel and rod\n" +
            "The jaws end up as children of the flip link automatically, so they flip with it — you " +
            "don't list them in the flip bucket to make that happen.\n\n" +
            "Both halves are optional: leave the flip buckets empty for a claw that only clamps. Leave a " +
            "pivot empty and the build drops a marker to drag onto the plastic's edge; Build again to " +
            "bake it in.", MessageType.Info);

        showPreview = EditorGUILayout.ToggleLeft(new GUIContent(
            "Show hinges in the Scene view",
            "Draws the axis and the swing arc for every hinge below, live, before you build — and puts " +
            "a drag handle on each pivot. If a jaw sweeps the wrong way here, it will sweep the wrong " +
            "way after you build, so fix it now."), showPreview);
        if (showPreview)
            EditorGUILayout.HelpBox(
                "Look at the Scene view: each hinge draws a coloured line (the axis it turns about) and " +
                "a shaded wedge (where it swings to). Drag the handle to move a pivot. Change \"Which " +
                "way it turns\" until the wedge matches what the real claw does.", MessageType.None);

        RobotMechanisms registry = ResolveRegistry();
        DrawExistingClaws(registry);

        // This tool reparents parts into an articulation tree, which prefab instances can't record as
        // overrides — same requirement (and same wording) as Build Chain.
        if (PrefabStageUtility.GetCurrentPrefabStage() == null)
            EditorGUILayout.HelpBox(
                "You're not in Prefab Mode. This tool reparents parts, which a prefab instance can't " +
                "store as an override — open the robot prefab first (double-click it) or your work " +
                "won't survive.", MessageType.Warning);

        EditorGUILayout.Space();
        displayName = EditorGUILayout.TextField(new GUIContent("Claw name",
            "Shown on the Configure Controller screen, suffixed with Flip / Clamp."), displayName);

        // --- Rides a rotating arm (stays level) -------------------------------------------------
        DrawLevelSection();

        // --- Flip -------------------------------------------------------------------------------
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Flip (optional)", EditorStyles.boldLabel);
        MechanismBuildUtil.DrawGoList("1. Flipping parts",
            "What the claw hangs off — its mount plate, or the group the whole claw sits in. Anything " +
            "inside comes along for free, so do NOT also list the jaws here: they go in the clamp " +
            "halves below and get reparented under this link. Leave empty for a claw that only clamps.",
            flippingParts);

        if (CountNonNull(flippingParts) > 0)
        {
            flipAngleDeg = EditorGUILayout.FloatField(new GUIContent("Flip angle (deg)",
                "How far the claw turns when the cylinder fires. 180 puts a stack upside down."), flipAngleDeg);
            flipTravelSeconds = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Flip time (s)",
                "How long the turn takes. A pneumatic snaps, and half a turn that snaps is over before " +
                "the eye catches it — on a claw that's roughly symmetric about its pivot that reads as " +
                "nothing having happened. 0 restores the instant snap."), flipTravelSeconds));
            flipPivot = (Transform)EditorGUILayout.ObjectField(new GUIContent("Flip pivot",
                "The POINT the claw turns about — usually the shaft it hangs from. Empty = the build " +
                "creates a ClawFlipPivot marker to drag. Which WAY it turns is the setting below."),
                flipPivot, typeof(Transform), true);
            DrawAxis(ref flipAxisPreset, ref flipCustomAxis, isFlip: true);

            EditorGUILayout.LabelField(new GUIContent("2. Flip cylinder (cosmetic — no joint)",
                "The rod slides out and the body recoils the other way. Neither gets a joint; they're " +
                "posed off the flip joint's progress."), EditorStyles.miniBoldLabel);
            DrawCylinder(ref flipCylinderBody, ref flipCylinderRod, ref flipStrokeMm,
                ref flipRecoil, ref flipCylinderReverse);
        }

        // --- Clamp ------------------------------------------------------------------------------
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Clamp (optional)", EditorStyles.boldLabel);
        DrawClampSections();

        WarnIfPivotsCoincide();

        if (clampSections.Count > 0)
        {
            clampModelled = (ClawRig.JawRest)EditorGUILayout.EnumPopup(new GUIContent(
                "CAD draws the jaws",
                "How the claw sits in your model, BEFORE anything moves. A joint rests where the " +
                "modeller left it and travels away from that pose, so this decides which end of the " +
                "swing counts as shut — and therefore when the claw grabs."), clampModelled);
            EditorGUILayout.LabelField(" ", clampModelled == ClawRig.JawRest.ModelledClosed
                ? "firing the piston OPENS the jaws; it grabs as they shut again"
                : "firing the piston CLOSES the jaws; it grabs as they shut",
                EditorStyles.miniLabel);

            bool shut = clampModelled == ClawRig.JawRest.ModelledClosed;
            clampTrimDeg = EditorGUILayout.FloatField(new GUIContent(
                shut ? "Closed trim (deg)" : "Resting trim (deg)",
                "Nudges where the jaws SIT before the piston fires, on the same axis and in the same " +
                "sense as the swing angle. Leave at 0 to rest exactly where the CAD drew them; " +
                "-10 carries them 10° further round, which is how you tighten a model whose closed " +
                "pose is a little too wide."), clampTrimDeg);
            if (Mathf.Abs(clampTrimDeg) > 1e-3f)
            {
                // "Tighter" means the trim runs OPPOSITE to the swing. Which of open/shut that lands
                // on depends on the modelled pose: the swing opens a claw drawn shut, and closes one
                // drawn open, so the same opposing trim reads the other way round.
                float swing = clampSections.Count > 0 && clampSections[0] != null
                    ? clampSections[0].closeAngleDeg : 1f;
                bool opposesSwing = clampTrimDeg * swing < 0f;
                bool tighter = shut ? opposesSwing : !opposesSwing;
                EditorGUILayout.LabelField(" ",
                    $"jaws rest {Mathf.Abs(clampTrimDeg):0.#}° {(tighter ? "TIGHTER" : "wider")} than the CAD",
                    EditorStyles.miniLabel);
            }

            EditorGUILayout.LabelField(new GUIContent("Clamp cylinder (cosmetic — no joint)",
                "One cylinder drives every half."), EditorStyles.miniBoldLabel);
            DrawCylinder(ref clampCylinderBody, ref clampCylinderRod, ref clampStrokeMm,
                ref clampRecoil, ref clampCylinderReverse);

            EditorGUILayout.Space();
            enableGrab = EditorGUILayout.Toggle(new GUIContent("Grab pieces when closed",
                "Hold whatever is between the jaws while the claw is shut, so it survives a drive and a " +
                "flip. Off = the jaws are solid but can't retain anything (pieces are minimum-friction, " +
                "so squeezing alone never grips)."), enableGrab);
            if (enableGrab)
            {
                // The hold point is an empty with no mesh, so there is nothing in the Scene view to
                // click and nothing to pick it out in a hierarchy of hundreds of CAD parts. Selecting
                // it from here hands it to Unity's own move tool, which beats competing with the pivot
                // markers' drag handles for the same few pixels.
                using (new EditorGUILayout.HorizontalScope())
                {
                    holdPoint = (Transform)EditorGUILayout.ObjectField(new GUIContent("Hold point",
                        "WHERE a grabbed piece is carried. Empty = the build creates a ClawHoldPoint " +
                        "in the middle of the jaws. Only its POSITION matters — which way pieces " +
                        "stand is measured off the robot, not off this marker's own rotation."),
                        holdPoint, typeof(Transform), true);

                    RobotMechanisms reg = ResolveRegistry();
                    Transform existingHold = holdPoint != null ? holdPoint
                        : (reg != null ? FindHoldPoint(reg) : null);
                    using (new EditorGUI.DisabledScope(existingHold == null))
                    {
                        if (GUILayout.Button(new GUIContent("Select",
                                "Select the hold point so the normal move tool (W) can drag it, and " +
                                "frame the Scene view on it."), GUILayout.Width(56f)))
                        {
                            Selection.activeTransform = existingHold;
                            EditorGUIUtility.PingObject(existingHold);
                            if (SceneView.lastActiveSceneView != null)
                                SceneView.lastActiveSceneView.FrameSelected();
                        }
                    }
                }
                grabAutoUpright = EditorGUILayout.Toggle(new GUIContent("Stand pieces up",
                    "Stand each grabbed piece along the ROBOT's up, measuring the piece's long axis " +
                    "per piece. Without this a pin lying on its side is carried lying on its side, so " +
                    "the same grab looks right on an upright piece and sideways on a match-loaded one. " +
                    "The claw's flip still turns a held stack over."),
                    grabAutoUpright);
                grabPassThrough = EditorGUILayout.Toggle(new GUIContent("Held piece passes through",
                    "A grabbed piece stops colliding with anything until it's dropped, and eases into " +
                    "the hold point rather than freezing where it was caught. Keeps a piece snatched " +
                    "at a bad angle — half through a jaw, or mid-topple on the floor — from wedging " +
                    "itself and throwing the robot. Off = it only ignores the claw and stays solid to " +
                    "the field."), grabPassThrough);
            }
        }

        // --- Options ----------------------------------------------------------------------------
        EditorGUILayout.Space();
        autoAssignButtons = EditorGUILayout.Toggle(new GUIContent("Assign buttons automatically",
            "Give Flip and Clamp a free button each. Off = leave the current mapping alone and set it " +
            "yourself in Configure Controller."), autoAssignButtons);

        showAdvanced = EditorGUILayout.Foldout(showAdvanced, "Advanced", true);
        if (showAdvanced)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                flipStartExtended = EditorGUILayout.Toggle(new GUIContent("Start flipped",
                    "Begin the match with the claw already turned over."), flipStartExtended);
                clampStartClosed = EditorGUILayout.Toggle(new GUIContent("Start clamped",
                    "Begin the match with the jaws shut — whichever end of the travel that is for the " +
                    "way your CAD is drawn."), clampStartClosed);
                EditorGUILayout.LabelField(new GUIContent("Joint feel",
                    "Pneumatics snap hard. Lower the stiffness or raise the damping if a 180° flip slams."),
                    EditorStyles.miniBoldLabel);
                flipStiffness = EditorGUILayout.FloatField("Flip stiffness", flipStiffness);
                flipDamping = EditorGUILayout.FloatField("Flip damping", flipDamping);
                clampStiffness = EditorGUILayout.FloatField("Clamp stiffness", clampStiffness);
                clampDamping = EditorGUILayout.FloatField("Clamp damping", clampDamping);
            }
        }

        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Auto-fill roles by name (best guess)")) AutoFill(registry);
            if (GUILayout.Button(new GUIContent("Re-seed markers",
                    "Throw away the pivots, the mouth trigger and the hold point, and let the next " +
                    "build place them again. A marker you've dragged is deliberately kept across " +
                    "rebuilds — which also means a claw built earlier keeps wherever its markers " +
                    "were first put."),
                    GUILayout.Width(120)))
            {
                int removed = ClawSetup.ResetPivotMarkers(registry, useUndo: true);
                flipPivot = null;
                foreach (ClawRig.ClampSection s in clampSections)
                    if (s != null) s.pivot = null;
                SceneView.RepaintAll();
                EditorUtility.DisplayDialog(Title, removed == 0
                    ? "No generated markers to clear."
                    : $"Cleared {removed} marker(s), including the mouth and hold point. Build the " +
                      "claw to place them again.", "OK");
                GUIUtility.ExitGUI();   // destroyed markers + a modal dialog mid-OnGUI — bail cleanly
            }
            if (GUILayout.Button("Clear form", GUILayout.Width(90))) ClearForm();
        }

        EditorGUILayout.Space();
        if (GUILayout.Button("Build / Update Claw", GUILayout.Height(32)))
        {
            try
            {
                string report = ClawSetup.Build(BuildOptions(), true);
                EditorUtility.DisplayDialog(Title, report, "OK");
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog(Title, "Couldn't build the claw.\n\n" + e.Message, "OK");
                Debug.LogException(e);
            }
            // Build reparents/creates/destroys parts and pops a modal dialog mid-OnGUI, which leaves IMGUI's
            // layout groups unbalanced ("EndLayoutGroup must be called first" / GUIClip spam). Bail out of
            // this GUI pass cleanly — same as the Delete path in Build Pneumatic. Outside the try so the
            // ExitGUIException it throws isn't swallowed.
            GUIUtility.ExitGUI();
        }

        EditorGUILayout.EndScrollView();

        // Any edit above can change what the hinges look like, so keep the Scene view in step.
        if (GUI.changed && showPreview) SceneView.RepaintAll();
    }

    // Two jaws that hinge about the same point don't close on a piece, they scissor through each other.
    // It's the failure the auto-seeded pivots actually produce — both markers land on the point of their
    // jaw nearest the claw's centre, which for jaws that meet at the front is very nearly one point — so
    // it's worth saying out loud rather than leaving to be discovered in Play.
    private void WarnIfPivotsCoincide()
    {
        RobotMechanisms registry = ResolveRegistry();
        if (registry == null || clampSections.Count < 2) return;

        GameObject flipRoot = ClawSetup.FirstNonNull(flippingParts);
        GameObject towardRef = flipRoot != null ? flipRoot : registry.gameObject;

        var spots = new List<(Vector3 pos, float size, int index)>();
        for (int i = 0; i < clampSections.Count; i++)
        {
            ClawRig.ClampSection s = clampSections[i];
            GameObject link = s == null ? null : ClawSetup.FirstNonNull(s.parts);
            if (link == null) continue;
            if (!ClawSetup.TryPreviewHinge(link, s.pivot, ClawSetup.PreviewClampPivotPrefix + (i + 1),
                    ClawSetup.ClampPivotSeed(link, towardRef), s.axisPreset, s.customAxis, false,
                    out Vector3 p, out _, out _))
                continue;
            float size = MechanismBuildUtil.TryBounds(link, out Bounds b) ? b.size.magnitude : 1f;
            spots.Add((p, size, i + 1));
        }

        for (int a = 0; a < spots.Count; a++)
            for (int b = a + 1; b < spots.Count; b++)
            {
                float gap = Vector3.Distance(spots[a].pos, spots[b].pos);
                float tooClose = 0.1f * Mathf.Max(spots[a].size, spots[b].size);
                if (gap > tooClose) continue;
                EditorGUILayout.HelpBox(
                    $"Half {spots[a].index} and half {spots[b].index} hinge about almost the same point " +
                    $"({gap:0.##} units apart). Two jaws need their own pins, one on each side, or they'll " +
                    "sweep through each other instead of closing on a piece. Drag each pivot onto its " +
                    "own hinge — the Scene view shows both.", MessageType.Warning);
                return;
            }
    }

    // --- Scene-view preview ------------------------------------------------------------------------

    // Draws, for every hinge the form describes: the axis it will turn about, the arc it will sweep,
    // and a ghost of where the parts end up — plus a drag handle on each pivot. Nothing here mutates
    // anything except a pivot you deliberately drag.
    private void OnSceneGUI(SceneView view)
    {
        if (!showPreview) return;
        RobotMechanisms registry = ResolveRegistry();
        if (registry == null) return;

        // Drawn FIRST so its drag handle wins ties: the hold point is seeded at the middle of the jaws
        // and the flip pivot at the middle of the assembly, which on a compact claw is nearly the same
        // few pixels — and a handle you can't reliably grab reads as a handle that isn't there.
        DrawHoldPoint(registry);
        DrawLevelHinge(registry);

        GameObject flipRoot = ClawSetup.FirstNonNull(flippingParts);
        if (flipRoot != null)
            DrawHinge(flipRoot, flipPivot, ClawSetup.PreviewFlipPivotName,
                ClawSetup.FlipPivotSeed(flippingParts, clampSections, clampCylinderBody, clampCylinderRod),
                flipAxisPreset, flipCustomAxis, true, flipAngleDeg, "Flip",
                new Color(0.35f, 0.7f, 1f));

        GameObject towardRef = flipRoot != null ? flipRoot : registry.gameObject;
        for (int i = 0; i < clampSections.Count; i++)
        {
            ClawRig.ClampSection s = clampSections[i];
            GameObject link = s == null ? null : ClawSetup.FirstNonNull(s.parts);
            if (link == null) continue;
            float signed = (s.mirror ? -1f : 1f) * s.closeAngleDeg;
            DrawHinge(link, s.pivot, ClawSetup.PreviewClampPivotPrefix + (i + 1),
                ClawSetup.ClampPivotSeed(link, towardRef),
                s.axisPreset, s.customAxis, false, signed, $"Half {i + 1}",
                i == 0 ? new Color(0.4f, 1f, 0.5f) : new Color(1f, 0.8f, 0.3f));
        }
    }

    // The hold point is a bare empty, so it can't be clicked in the Scene view and is easy to miss in
    // the hierarchy — yet it's the one marker whose PLACEMENT the player feels directly, since it's
    // where a grabbed piece ends up. So the tool draws it and hands over a drag handle, the same deal
    // as the pivots.
    //
    // The arrow is which way pieces STAND, and it deliberately does not read the marker's own up: that
    // is inherited from the claw's CAD and points wherever the modeller left it, which is what carried
    // every grabbed pin lying on its side. ClawGrab is asked for the answer rather than the formula
    // being written out twice.
    private void DrawHoldPoint(RobotMechanisms registry)
    {
        if (!enableGrab) return;
        Transform hold = holdPoint != null ? holdPoint : FindHoldPoint(registry);
        if (hold == null) return;

        float handle = HandleUtility.GetHandleSize(hold.position);
        Handles.color = new Color(0.2f, 1f, 0.5f);
        // Drawn through the CAD: the hold point sits between the jaws, so depth-tested it spends most
        // of its life buried inside the plastic it's meant to be positioned against.
        CompareFunction wasZTest = Handles.zTest;
        Handles.zTest = CompareFunction.Always;
        Handles.SphereHandleCap(0, hold.position, Quaternion.identity, handle * 0.22f, EventType.Repaint);

        // Before the first build there is no ClawGrab to ask, so fall back to the same robot up it
        // would measure — what the arrow promises is what the next build will do.
        ClawGrab grab = registry.GetComponentInChildren<ClawGrab>(true);
        Vector3 up = grab != null ? grab.UprightWorldDir() : registry.transform.up;
        if (grabAutoUpright && up.sqrMagnitude > 1e-6f)
        {
            Handles.ArrowHandleCap(0, hold.position, Quaternion.LookRotation(up), handle, EventType.Repaint);
            Handles.Label(hold.position + up * handle * 1.1f, "Hold point (pieces stand along this)");
        }
        else
        {
            Handles.Label(hold.position + Vector3.up * handle * 0.4f,
                "Hold point (pieces keep the angle they were caught at)");
        }

        EditorGUI.BeginChangeCheck();
        Vector3 moved = Handles.PositionHandle(hold.position, hold.rotation);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(hold, "Move claw hold point");
            hold.position = moved;
        }
        Handles.zTest = wasZTest;
    }

    private static Transform FindHoldPoint(RobotMechanisms registry)
    {
        ClawGrab grab = registry.GetComponentInChildren<ClawGrab>(true);
        if (grab != null && grab.holdPoint != null) return grab.holdPoint;
        foreach (Transform t in registry.GetComponentsInChildren<Transform>(true))
            if (t.name == ClawSetup.PreviewHoldName) return t;
        return null;
    }

    // Draws the level-keeper the way the flip/clamp hinges are drawn, but as a PAIR of opposed arcs about
    // one shared line: the arm carries the claw one way, the mount counter-rotates the other, and the two
    // cancel so the claw stays level. The whole point of this preview is that you can look at it and see
    // whether the mount is turning about the arm's line and the right way round before committing.
    private void DrawLevelHinge(RobotMechanisms registry)
    {
        GameObject levelLink = ClawSetup.FirstNonNull(levelParts);
        if (levelLink == null) return;
        ArticulationBody arm = ClawSetup.ResolveArmDriver(armDriver);

        if (!ClawSetup.TryPreviewLevelHinge(levelLink, null, levelAxisPreset, levelCustomAxis, arm,
                levelAxle, ClawSetup.FirstNonNull(flippingParts), clampSections,
                out Vector3 pivot, out Vector3 axis, out Transform pivotTf))
            return;

        float handle = HandleUtility.GetHandleSize(pivot);
        var armColor = new Color(1f, 0.55f, 0.15f);    // the arm's carry (the tumble to correct)
        var keepColor = new Color(0.6f, 0.5f, 1f);     // the mount's counter-rotation
        float reach = handle * 3f;

        // The shared spin line the mount turns about.
        Handles.color = keepColor;
        Handles.DrawAAPolyLine(4f, pivot - axis * reach, pivot + axis * reach);
        Handles.SphereHandleCap(0, pivot, Quaternion.identity, handle * 0.16f, EventType.Repaint);

        // A reference lever perpendicular to the axis, so a representative wedge of each rotation reads.
        Vector3 lever = Vector3.ProjectOnPlane(registry.transform.up, axis);
        if (lever.sqrMagnitude < 1e-5f) lever = Vector3.ProjectOnPlane(registry.transform.forward, axis);
        if (lever.sqrMagnitude > 1e-5f)
        {
            lever = lever.normalized * reach * 0.85f;
            float show = Mathf.Clamp(Mathf.Abs(levelSweepDeg), 5f, 90f);  // a wedge, not a full turn
            float ratio = levelRatio < -1e-3f ? levelRatio : -1f;

            // The arm would carry the claw THIS way — the tumble the mount exists to undo.
            Handles.color = new Color(armColor.r, armColor.g, armColor.b, 0.13f);
            Handles.DrawSolidArc(pivot, axis, lever, show, lever.magnitude);
            Handles.color = armColor;
            Handles.DrawAAPolyLine(2f, pivot + lever, pivot + Quaternion.AngleAxis(show, axis) * lever);
            Handles.Label(pivot + Quaternion.AngleAxis(show, axis) * lever, "arm carries the claw →");

            // ...and the mount counter-rotates the OTHER way, so the claw's net orientation holds.
            Handles.color = new Color(keepColor.r, keepColor.g, keepColor.b, 0.16f);
            Handles.DrawSolidArc(pivot, axis, lever, show * ratio, lever.magnitude);
            Handles.color = keepColor;
            Handles.DrawDottedLine(pivot, pivot + Quaternion.AngleAxis(show * ratio, axis) * lever, 4f);
            Handles.Label(pivot + lever * 1.12f, "mount counter-rotates ← (claw stays level)");
        }

        // The arm's own axis through its pivot, dotted, so it's plain the two share one line.
        if (arm != null)
        {
            Vector3 armPivot = arm.transform.TransformPoint(arm.anchorPosition);
            Handles.color = armColor;
            Handles.DrawDottedLine(armPivot - axis * reach, armPivot + axis * reach, 3f);
            Handles.Label(armPivot + axis * reach, $"arm '{arm.name}' spins about this");
        }

        // Drag the mount pivot straight from the Scene view; Build bakes wherever you leave it.
        if (pivotTf != null)
        {
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(pivotTf.position, Quaternion.identity);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(pivotTf, "Move claw mount pivot");
                pivotTf.position = moved;
            }
        }
    }

    private void DrawHinge(GameObject link, Transform assigned, string markerName, Vector3 seedPoint,
        ClawRig.HingeAxis preset, Vector3 custom, bool isFlip, float angleDeg, string label, Color color)
    {
        if (!ClawSetup.TryPreviewHinge(link, assigned, markerName, seedPoint, preset, custom, isFlip,
                out Vector3 pivot, out Vector3 axis, out Transform pivotTf))
            return;

        float handle = HandleUtility.GetHandleSize(pivot);
        Vector3 center = MechanismBuildUtil.BoundsCenterOrOrigin(link);

        // The lever arm is what actually swings: the part's centre measured perpendicular to the axis.
        // Drawing the arc on that radius is what makes "closes inward" vs "pitches up" obvious at a
        // glance, which is the whole point of this preview.
        Vector3 arm = Vector3.ProjectOnPlane(center - pivot, axis);
        float reach = Mathf.Max(arm.magnitude, handle * 2f);

        Handles.color = color;
        Handles.DrawAAPolyLine(4f, pivot - axis * reach, pivot + axis * reach);
        Handles.SphereHandleCap(0, pivot, Quaternion.identity, handle * 0.18f, EventType.Repaint);

        if (arm.sqrMagnitude > 1e-8f)
        {
            Handles.color = new Color(color.r, color.g, color.b, 0.18f);
            Handles.DrawSolidArc(pivot, axis, arm.normalized, angleDeg, arm.magnitude);

            Handles.color = color;
            Vector3 swung = pivot + Quaternion.AngleAxis(angleDeg, axis) * arm;
            Handles.DrawAAPolyLine(2f, pivot, pivot + arm);
            Handles.DrawDottedLine(pivot, swung, 4f);
            Handles.SphereHandleCap(0, swung, Quaternion.identity, handle * 0.14f, EventType.Repaint);
            Handles.Label(swung + Vector3.up * handle * 0.3f, $"{label} → {angleDeg:0}°");
        }
        else if (isFlip)
        {
            // A flip hinges through the middle of what it turns, so there IS no lever arm — that's
            // correct, not a mistake to warn about. Show the plane it sweeps instead.
            Handles.DrawWireDisc(pivot, axis, reach);
            Handles.Label(pivot + axis * reach, $"{label} → {angleDeg:0}° about this line, turning in place");
        }
        else
        {
            Handles.Label(pivot + axis * reach, $"{label} (pivot is at the part's centre — drag it out)");
        }

        // Drag the real marker straight from the Scene view; Build bakes wherever you leave it.
        if (pivotTf != null)
        {
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(pivotTf.position, Quaternion.identity);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(pivotTf, "Move claw pivot");
                pivotTf.position = moved;
            }
        }
    }

    // --- Sub-editors -----------------------------------------------------------------------------

    // The axis picker never names the PART's own X/Y/Z, because a joint axis lives in the link's local
    // frame and imported CAD frames are arbitrary — "Y" is only "up" by luck. It offers two frames you
    // can actually reason about: the robot's own directions, and the scene's coloured gizmo arrows.
    private void DrawAxis(ref ClawRig.HingeAxis preset, ref Vector3 custom, bool isFlip)
    {
        preset = (ClawRig.HingeAxis)EditorGUILayout.EnumPopup(new GUIContent("Which way it turns",
            isFlip
                ? "The line the claw turns about when it flips over."
                : "The line this jaw swings about."), preset);

        if (preset == ClawRig.HingeAxis.Auto)
            EditorGUILayout.LabelField(" ", isFlip
                ? "= rolls over (robot front/back pins) — a guess; check the preview"
                : "= closes inward (robot up/down pins)", EditorStyles.miniLabel);
        if (preset == ClawRig.HingeAxis.Custom)
            custom = EditorGUILayout.Vector3Field("Custom axis", custom);

        // The escape hatch, spelled out: watch the preview turn the wrong way, note which coloured
        // arrow it SHOULD have used, pick that. No reasoning about local frames required.
        EditorGUILayout.LabelField(" ", "wrong way? pick the Scene X/Y/Z that matches the gizmo arrow",
            EditorStyles.miniLabel);
    }

    // Optional: a claw hung off a rotating arm needs a link that counter-rotates the arm, or it tumbles
    // with it (a 180 swing lands it upside down). Folded away by default — most claws bolt straight to
    // the chassis and never see an arm.
    private void DrawLevelSection()
    {
        EditorGUILayout.Space();
        showLevel = EditorGUILayout.Foldout(showLevel,
            "Rides a rotating arm (stays level) — optional", true);
        if (!showLevel) return;

        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUILayout.HelpBox(
                "For a claw on a turret/arm that swings it front-to-back. A rotating joint turns its " +
                "whole subtree, so without help the claw arrives upside down and facing the wrong way. " +
                "This inserts a MOUNT between the arm and the claw that counter-rotates the arm 1:1, so " +
                "the claw rides the arc but keeps one orientation.\n\n" +
                "Build the arm FIRST (Build Chain — spin it about its axis), then point 'Rotating arm' " +
                "at it here. The flip and jaws get reparented under the mount for you.", MessageType.Info);

            armDriver = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Rotating arm",
                "The part you spun up with Build Chain — the swinging arm. The mount reads its axis and " +
                "slaves to its motion, so build the arm before this."), armDriver, typeof(GameObject), true);

            ArticulationBody arm = ClawSetup.ResolveArmDriver(armDriver);
            if (armDriver != null)
            {
                if (arm == null)
                    EditorGUILayout.HelpBox("That part isn't a joint yet — spin it up with Build Chain " +
                        "first, then come back.", MessageType.Warning);
                else if (arm.jointType != ArticulationJointType.RevoluteJoint)
                    EditorGUILayout.HelpBox($"'{arm.name}' is a {arm.jointType}, not a rotating joint. " +
                        "The mount can only counter-rotate a joint that turns.", MessageType.Warning);
                else if (arm.twistLock == ArticulationDofLock.FreeMotion)
                    EditorGUILayout.HelpBox($"'{arm.name}' is a FREE-SPINNING joint, so the claw only " +
                        "stays level within the sweep range below. For a bounded front-to-back swing, a " +
                        "bounded revolute arm keeps it level everywhere.", MessageType.None);
            }

            MechanismBuildUtil.DrawGoList("Mount (stays level)",
                "The bracket the claw bolts to at the end of the arm. It travels with the arm but " +
                "counter-rotates so the claw doesn't turn. Don't list the flip/jaws — they get " +
                "reparented under this for you.", levelParts);

            if (CountNonNull(levelParts) > 0 || armDriver != null)
            {
                levelAxle = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Pivot axle",
                    "The SHAFT the claw pivots on at the end of the arm. Its centre becomes the rotation " +
                    "point (so the claw turns THERE and stays at the arm's end, not on a huge arc about the " +
                    "robot's middle), AND — welded to the arm — it rides the arm's end through the swing. " +
                    "Drop the axle/standoff part here; empty falls back to the claw's own centre."),
                    levelAxle, typeof(GameObject), true);
                if (levelAxle != null && !ChainBuilder.TryAxleWorldAxis(levelAxle, out _, out _))
                    EditorGUILayout.HelpBox("That part has no mesh to read a shaft from — drop in the " +
                        "actual axle/standoff part.", MessageType.Warning);

                DrawLevelAxis();
                levelSweepDeg = EditorGUILayout.FloatField(new GUIContent("Sweep range (deg)",
                    "How far each way the mount may counter-rotate. Must cover the arm's whole swing, or " +
                    "the claw stops staying level past that point. 180 suits a front-to-back arm."),
                    levelSweepDeg);
                levelRatio = EditorGUILayout.Slider(new GUIContent("Counter ratio",
                    "Mount turn : arm turn. -1 keeps the claw dead level (equal and opposite). Between " +
                    "-1 and 0 lets it lean part way with the arm. 0 = no leveling (use with the flip " +
                    "below for a claw that just flips at the top and otherwise rides the arm)."),
                    levelRatio, -1f, 0f);

                levelFlipPastMidpoint = EditorGUILayout.Toggle(new GUIContent("Flip past the midpoint",
                    "For a claw that must turn to the other side on the back half of the swing: once the " +
                    "arm passes the midpoint, it rolls a quick 180 about the AXLE (the same shaft it levels " +
                    "on) on top of the leveling. Off = the claw keeps one orientation the whole arc."),
                    levelFlipPastMidpoint);
                if (levelFlipPastMidpoint)
                    using (new EditorGUI.IndentLevelScope())
                    {
                        levelFlipFraction = EditorGUILayout.Slider(new GUIContent("Fires at",
                            "How far through the swing the flip triggers, from the arm's rest to its far " +
                            "end. 0.5 = the exact midpoint (the top of a front-to-back arc)."),
                            levelFlipFraction, 0.1f, 0.9f);
                        levelFlipDegrees = EditorGUILayout.FloatField(new GUIContent("Flip angle (deg)",
                            "How far it turns the claw. 180 faces it the opposite way."), levelFlipDegrees);
                        levelFlipSeconds = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent(
                            "Flip time (s)", "How long the flip takes once it fires. 0 = an instant snap."),
                            levelFlipSeconds));

                        EditorGUILayout.Space(2);
                        MechanismBuildUtil.DrawGoList("Turn on a separate link (optional)",
                            "OPTIONAL. By default the 180 rolls the whole claw about the axle. Drop a part " +
                            "here to carry that turn on its OWN link instead (a wrist/bracket between the " +
                            "mount and the claw) — same roll about the axle, just on a distinct body. Leave " +
                            "EMPTY and the mount does the turn. One part is enough.", yawWristParts);
                        if (CountNonNull(yawWristParts) > 0)
                            yawWristPivot = (Transform)EditorGUILayout.ObjectField(new GUIContent(
                                "Turn pivot",
                                "The point the turn pivots about. Empty = it uses the Pivot axle (or the " +
                                "claw's centre if none)."),
                                yawWristPivot, typeof(Transform), true);
                    }
                // The separate turn link lives inside the block above, so with the flip off it's out of
                // reach — say what became of one left over from an earlier build rather than leaving the
                // user to wonder (it used to be a hard build error with no way to clear it).
                else if (CountNonNull(yawWristParts) > 0)
                    EditorGUILayout.HelpBox(
                        $"'{ClawSetup.FirstNonNull(yawWristParts).name}' is still listed as the flip's " +
                        "separate turn link. With the flip off it has nothing to turn, so building " +
                        "releases it back to plain geometry and the claw holds one orientation the " +
                        "whole arc.", MessageType.Info);
            }
        }
    }

    // The mount's axis picker: defaults to matching the arm, which is what makes the counter-rotation
    // cancel exactly. The scene axes are the escape hatch, same as the flip/clamp pickers.
    private void DrawLevelAxis()
    {
        levelAxisPreset = (ClawRig.HingeAxis)EditorGUILayout.EnumPopup(new GUIContent(
            "Counter-rotation axis",
            "The line the mount turns about. 'Match the arm' reads it straight off the arm so the two " +
            "cancel — leave it there unless the preview draws the wrong line."), levelAxisPreset);
        if (levelAxisPreset == ClawRig.HingeAxis.Auto || levelAxisPreset == ClawRig.HingeAxis.MatchArm)
            EditorGUILayout.LabelField(" ", "= turns about the SAME line as the arm (recommended)",
                EditorStyles.miniLabel);
        else if (levelAxisPreset == ClawRig.HingeAxis.FromAxle)
            EditorGUILayout.LabelField(" ", "= turns about the Pivot axle's shaft — cancels the arm only " +
                "if that axle is mounted parallel to it", EditorStyles.miniLabel);
        else
            EditorGUILayout.LabelField(" ", "overriding the arm's axis — the counter-rotation only " +
                "cancels if this is parallel to it", EditorStyles.miniLabel);
        if (levelAxisPreset == ClawRig.HingeAxis.Custom)
            levelCustomAxis = EditorGUILayout.Vector3Field("Custom axis", levelCustomAxis);
    }

    // Cylinder role slots + the three real VEX bore/stroke classes, matching Build Pneumatic's picker.
    private void DrawCylinder(ref GameObject body, ref GameObject rod, ref float strokeMm,
        ref float recoil, ref bool reverse)
    {
        body = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Cylinder body",
            "The barrel. It recoils backwards as the rod extends."), body, typeof(GameObject), true);
        rod = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Cylinder rod",
            "The part that extends."), rod, typeof(GameObject), true);
        if (body == null && rod == null) return;

        int index = SizeIndexFromStroke(strokeMm);
        int picked = EditorGUILayout.Popup(new GUIContent("Cylinder size (stroke)",
            "How far the rod travels — the real VEX classes, or a free-form value."), index, CylinderSizeLabels);
        if (picked < CylinderSizeStrokes.Length) strokeMm = CylinderSizeStrokes[picked];
        else strokeMm = EditorGUILayout.FloatField(new GUIContent("Custom stroke (mm)",
            "How far the rod extends, in millimetres."), strokeMm);
        EditorGUILayout.LabelField(" ", $"= {strokeMm / PneumaticSetup.MmPerUnit:0.###} world units");

        recoil = EditorGUILayout.Slider(new GUIContent("Body recoil",
            "How much of the travel the BODY takes instead of the rod. 0 = barrel bolted down, " +
            "0.5 = balanced (the cylinder's midpoint holds still), 1 = the barrel does all the moving."),
            recoil, 0f, 1f);
        reverse = EditorGUILayout.Toggle(new GUIContent("Reverse slide",
            "Tick if the cylinder retracts when it should extend."), reverse);
    }

    private void DrawClampSections()
    {
        int removeAt = -1;
        for (int i = 0; i < clampSections.Count; i++)
        {
            ClawRig.ClampSection section = clampSections[i];
            if (section == null) { clampSections[i] = section = new ClawRig.ClampSection(); }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(i == 0
                        ? "Half 1 — driven (the piston turns this one)"
                        : $"Half {i + 1} — follows half 1", EditorStyles.boldLabel);
                    if (GUILayout.Button("X", GUILayout.Width(24))) removeAt = i;
                }

                MechanismBuildUtil.DrawGoList("Clamping parts",
                    "The parts of this jaw half. The first is the driven link; the rest are welded into it.",
                    section.parts);
                bool fromShut = clampModelled == ClawRig.JawRest.ModelledClosed;
                section.closeAngleDeg = EditorGUILayout.FloatField(new GUIContent(
                    fromShut ? "Open angle (deg)" : "Close angle (deg)",
                    fromShut
                        ? "How far this half swings OPEN when the cylinder fires — your CAD already has " +
                          "it shut, so the travel is the opening stroke."
                        : "How far this half swings shut when the cylinder fires."), section.closeAngleDeg);
                section.pivot = (Transform)EditorGUILayout.ObjectField(new GUIContent("Pivot point",
                    "The POINT this half hinges about — drag it onto the edge of the plastic. Empty = " +
                    "the build creates a marker for you. Which WAY it turns is the setting below."),
                    section.pivot, typeof(Transform), true);
                DrawAxis(ref section.axisPreset, ref section.customAxis, isFlip: false);
                section.mirror = EditorGUILayout.Toggle(new GUIContent(
                    i == 0 ? "Swing the other way" : "Mirror half 1",
                    i == 0 ? "Flip which way this half swings."
                           : "Close opposite to half 1 — what makes two jaws meet instead of both " +
                             "sweeping the same way."), section.mirror);
            }
        }
        if (removeAt >= 0) clampSections.RemoveAt(removeAt);
        if (GUILayout.Button("Add clamp half", GUILayout.Width(140)))
            clampSections.Add(new ClawRig.ClampSection());
    }

    // Every claw already built on this robot, so one can be re-opened or deleted without hunting the
    // hierarchy — same in-place management as the pneumatic and chain builders.
    private void DrawExistingClaws(RobotMechanisms registry)
    {
        if (registry == null) return;
        ClawRig[] rigs = registry.GetComponentsInChildren<ClawRig>(true);
        if (rigs.Length == 0) return;

        EditorGUILayout.Space();
        EditorGUILayout.LabelField($"Existing Claws ({rigs.Length})", EditorStyles.boldLabel);
        foreach (ClawRig rig in rigs)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"{rig.displayName}  ({rig.name})");
                if (GUILayout.Button("Edit", GUILayout.Width(50))) { LoadRig(rig); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("Delete", GUILayout.Width(60)))
                {
                    try
                    {
                        string report = ClawSetup.Strip(registry, rig, true);
                        EditorUtility.DisplayDialog(Title, report, "OK");
                    }
                    catch (Exception e)
                    {
                        EditorUtility.DisplayDialog(Title, "Couldn't delete the claw.\n\n" + e.Message, "OK");
                        Debug.LogException(e);
                    }
                    GUIUtility.ExitGUI(); // the rig array just mutated under this loop
                }
            }
        }
    }

    // --- Form <-> data ---------------------------------------------------------------------------

    private ClawSetup.Options BuildOptions() => new ClawSetup.Options
    {
        displayName = displayName,
        flippingParts = flippingParts,
        flipAngleDeg = flipAngleDeg,
        flipPivot = flipPivot,
        flipAxisPreset = flipAxisPreset,
        flipCustomAxis = flipCustomAxis,
        flipTravelSeconds = flipTravelSeconds,
        flipStartExtended = flipStartExtended,
        flipStiffness = flipStiffness,
        flipDamping = flipDamping,
        flipCylinderBody = flipCylinderBody,
        flipCylinderRod = flipCylinderRod,
        flipStrokeMm = flipStrokeMm,
        flipRecoil = flipRecoil,
        flipCylinderReverse = flipCylinderReverse,
        clampSections = clampSections,
        clampModelled = clampModelled,
        clampStartClosed = clampStartClosed,
        clampTrimDeg = clampTrimDeg,
        clampStiffness = clampStiffness,
        clampDamping = clampDamping,
        clampCylinderBody = clampCylinderBody,
        clampCylinderRod = clampCylinderRod,
        clampStrokeMm = clampStrokeMm,
        clampRecoil = clampRecoil,
        clampCylinderReverse = clampCylinderReverse,
        enableGrab = enableGrab,
        grabPassThrough = grabPassThrough,
        grabAutoUpright = grabAutoUpright,
        holdPoint = holdPoint,
        autoAssignButtons = autoAssignButtons,
        levelParts = levelParts,
        armDriver = armDriver,
        levelAxle = levelAxle,
        levelPivot = null,   // the manual Mount-pivot bucket was removed; the axle seeds the pivot now
        levelAxisPreset = levelAxisPreset,
        levelCustomAxis = levelCustomAxis,
        levelRatio = levelRatio,
        levelSweepDeg = levelSweepDeg,
        levelStiffness = levelStiffness,
        levelDamping = levelDamping,
        levelFlipPastMidpoint = levelFlipPastMidpoint,
        levelFlipDegrees = levelFlipDegrees,
        levelFlipFraction = levelFlipFraction,
        levelFlipSeconds = levelFlipSeconds,
        yawWristParts = yawWristParts,
        yawWristPivot = yawWristPivot,
    };

    private void LoadRig(ClawRig rig)
    {
        displayName = rig.displayName;
        flippingParts = new List<GameObject>(rig.flippingParts);
        flipAngleDeg = rig.flipAngleDeg;
        flipPivot = rig.flipPivot;
        flipAxisPreset = rig.flipAxisPreset;
        flipCustomAxis = rig.flipCustomAxis;
        flipTravelSeconds = rig.flipTravelSeconds;
        flipStartExtended = rig.flipStartExtended;
        flipStiffness = rig.flipStiffness;
        flipDamping = rig.flipDamping;
        flipCylinderBody = rig.flipCylinderBody;
        flipCylinderRod = rig.flipCylinderRod;
        flipStrokeMm = rig.flipStrokeMm;
        flipRecoil = rig.flipRecoil;
        flipCylinderReverse = rig.flipCylinderReverse;
        clampSections = ClawSetup.CloneSections(rig.clampSections);
        clampModelled = rig.clampModelled;
        clampStartClosed = rig.clampStartClosed;
        clampTrimDeg = rig.clampTrimDeg;
        clampStiffness = rig.clampStiffness;
        clampDamping = rig.clampDamping;
        clampCylinderBody = rig.clampCylinderBody;
        clampCylinderRod = rig.clampCylinderRod;
        clampStrokeMm = rig.clampStrokeMm;
        clampRecoil = rig.clampRecoil;
        clampCylinderReverse = rig.clampCylinderReverse;
        enableGrab = rig.enableGrab;
        grabPassThrough = rig.grabPassThrough;
        grabAutoUpright = rig.grabAutoUpright;
        holdPoint = rig.holdPoint;
        levelParts = new List<GameObject>(rig.levelParts ?? new List<GameObject>());
        armDriver = rig.armDriver;
        levelAxle = rig.levelAxle;
        levelAxisPreset = rig.levelAxisPreset;
        levelCustomAxis = rig.levelCustomAxis;
        levelRatio = rig.levelRatio;
        levelSweepDeg = rig.levelSweepDeg;
        levelStiffness = rig.levelStiffness;
        levelDamping = rig.levelDamping;
        levelFlipPastMidpoint = rig.levelFlipPastMidpoint;
        levelFlipDegrees = rig.levelFlipDegrees;
        levelFlipFraction = rig.levelFlipFraction;
        levelFlipSeconds = rig.levelFlipSeconds;
        yawWristParts = new List<GameObject>(rig.yawWristParts ?? new List<GameObject>());
        yawWristPivot = rig.yawWristPivot;
        showLevel = armDriver != null || CountNonNull(levelParts) > 0;   // reveal it if this claw uses it
        autoAssignButtons = rig.autoAssignButtons;
    }

    private void ClearForm()
    {
        displayName = "Claw";
        flippingParts = new List<GameObject>();
        flipAngleDeg = 180f; flipPivot = null;
        flipAxisPreset = ClawRig.HingeAxis.Auto; flipCustomAxis = Vector3.right;
        flipTravelSeconds = 0.35f;
        flipStartExtended = false; flipStiffness = 20000f; flipDamping = 500f;
        flipCylinderBody = null; flipCylinderRod = null;
        flipStrokeMm = 75f; flipRecoil = 0.5f; flipCylinderReverse = false;
        clampSections = new List<ClawRig.ClampSection>();
        clampModelled = ClawRig.JawRest.ModelledOpen; clampStartClosed = false; clampTrimDeg = 0f;
        clampStiffness = 20000f; clampDamping = 500f;
        clampCylinderBody = null; clampCylinderRod = null;
        clampStrokeMm = 50f; clampRecoil = 0.5f; clampCylinderReverse = false;
        enableGrab = true; grabPassThrough = true; grabAutoUpright = true;
        holdPoint = null; autoAssignButtons = true;
        showLevel = false;
        levelParts = new List<GameObject>(); armDriver = null; levelAxle = null;
        levelAxisPreset = ClawRig.HingeAxis.MatchArm; levelCustomAxis = Vector3.right;
        levelRatio = -1f; levelSweepDeg = 180f; levelStiffness = 20000f; levelDamping = 500f;
        levelFlipPastMidpoint = false; levelFlipDegrees = 180f; levelFlipFraction = 0.5f; levelFlipSeconds = 0.3f;
        yawWristParts = new List<GameObject>(); yawWristPivot = null;
    }

    // Best-guess role assignment from part names, so a well-named CAD import is one click from built.
    // Deliberately conservative: it only fills EMPTY buckets, never overwrites a choice already made.
    private void AutoFill(RobotMechanisms registry)
    {
        if (registry == null)
        {
            EditorUtility.DisplayDialog(Title, "Select the robot (or any part of it) first.", "OK");
            return;
        }

        var flip = new List<GameObject>();
        var clamp = new List<GameObject>();
        GameObject flipBody = null, flipRod = null, clampBody = null, clampRod = null;

        foreach (Transform t in registry.GetComponentsInChildren<Transform>(true))
        {
            string n = t.name.ToLowerInvariant();
            bool isFlip = n.Contains("flip");
            bool isClamp = n.Contains("clamp") || n.Contains("claw") || n.Contains("jaw");
            bool isCylinder = n.Contains("cylinder") || n.Contains("piston") || n.Contains("pneumatic");
            bool isRod = n.Contains("rod");
            bool isBody = n.Contains("body") || n.Contains("barrel");

            if (isCylinder && isFlip && isRod) flipRod = flipRod ?? t.gameObject;
            else if (isCylinder && isFlip && isBody) flipBody = flipBody ?? t.gameObject;
            else if (isCylinder && isClamp && isRod) clampRod = clampRod ?? t.gameObject;
            else if (isCylinder && isClamp && isBody) clampBody = clampBody ?? t.gameObject;
            else if (isCylinder) continue;             // an unlabelled cylinder — too ambiguous to place
            else if (isFlip) flip.Add(t.gameObject);
            else if (isClamp) clamp.Add(t.gameObject);
        }

        if (CountNonNull(flippingParts) == 0 && flip.Count > 0) flippingParts = TopMostOnly(flip);
        if (clampSections.Count == 0 && clamp.Count > 0)
            foreach (GameObject go in TopMostOnly(clamp))
                clampSections.Add(new ClawRig.ClampSection
                {
                    parts = new List<GameObject> { go },
                    mirror = clampSections.Count > 0,   // the second half closes against the first
                });
        flipCylinderBody = flipCylinderBody != null ? flipCylinderBody : flipBody;
        flipCylinderRod = flipCylinderRod != null ? flipCylinderRod : flipRod;
        clampCylinderBody = clampCylinderBody != null ? clampCylinderBody : clampBody;
        clampCylinderRod = clampCylinderRod != null ? clampCylinderRod : clampRod;

        EditorUtility.DisplayDialog(Title,
            $"Guessed from part names:\n\n" +
            $"• Flipping parts: {CountNonNull(flippingParts)}\n" +
            $"• Clamp halves: {clampSections.Count}\n" +
            $"• Flip cylinder: {(flipCylinderRod != null ? "found" : "not found")}\n" +
            $"• Clamp cylinder: {(clampCylinderRod != null ? "found" : "not found")}\n\n" +
            "Check every slot before building — names are only a hint.", "OK");
    }

    // Drop any entry that's already inside another entry, so a group and its children don't both get
    // listed (which would try to rig the same geometry twice).
    private static List<GameObject> TopMostOnly(List<GameObject> parts)
    {
        var result = new List<GameObject>();
        foreach (GameObject go in parts)
        {
            bool nested = false;
            foreach (GameObject other in parts)
                if (other != go && go.transform.IsChildOf(other.transform)) { nested = true; break; }
            if (!nested) result.Add(go);
        }
        return result;
    }

    private RobotMechanisms ResolveRegistry()
    {
        var candidates = new List<GameObject>(flippingParts);
        foreach (ClawRig.ClampSection s in clampSections)
            if (s?.parts != null) candidates.AddRange(s.parts);
        candidates.AddRange(levelParts);
        candidates.Add(armDriver);
        return MechanismBuildUtil.RegistryFromAny(candidates);
    }

    private static int CountNonNull(List<GameObject> list)
    {
        int n = 0;
        if (list != null) foreach (GameObject go in list) if (go != null) n++;
        return n;
    }

    private static int SizeIndexFromStroke(float mm)
    {
        for (int i = 0; i < CylinderSizeStrokes.Length; i++)
            if (Mathf.Approximately(mm, CylinderSizeStrokes[i])) return i;
        return CylinderSizeLabels.Length - 1; // Custom
    }
}
