using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Rendering;

// Role-assignment builder for the pull-force intake, shaped like the other mechanism builders
// (Claw / Cascade / DR4B / Pneumatic): a window with the fields and persistent help, a live
// Scene-view preview with drag AND rotate handles on the hold point and slots, prefab-mode
// support, re-open-to-edit, and a Remove path. It replaces a bare menu item whose entire
// documentation was one 17-line modal dialog.
//
// What it builds:
//   • IntakeMouth     — a trigger box (the grab zone) carrying the IntakePull behavior,
//   • IntakeHoldPoint — slot 0, where a captured piece seats,
//   • IntakeSlot1..n  — the rest of the stack.
//
// WHERE they go: alongside the roller link, under whatever the roller is mounted on. They must not
// be children of the roller ITSELF — that spins, and would whirl them around — but they used to be
// dumped on the robot ROOT instead, which put five loose empties at the top of a 1200-node hierarchy
// next to the chassis. One step up from the roller is as close as they can get while still being
// still, it keeps the CAD's own structure readable, and it means an intake mounted on a lift stage
// has its hold points ride the lift for free.
// Rotating a hold/slot marker rotates how the piece in that slot SITS — tilt the marker and the
// piece tilts, twist it and the piece twists (IntakePull seats pieces in the anchor's frame).
//
// The intake joint/motor must already exist (Add or Fix Mechanism Joint / Auto-Detect); this only
// adds the grabbing behavior, riding the button the roller already uses.
//
// ONE ROBOT, SEVERAL INTAKES. A bot that intakes at the floor and SCORES from an arm or a chain wants
// two of these: one grabbing intake, one carrier that reverses to drop what it holds (Reverse Drops In
// Place). So the tool is keyed on the MOTOR, not on the robot: each motor gets its own IntakePull, and
// intake 2 numbers its whole marker set (Intake2Mouth, Intake2HoldPoint, Intake2Slot1, ...) so the two
// can never fight over the same five names. Markers are resolved through the component's own
// references, never by name alone — a name search from the robot root is exactly how a second build
// would have stolen (and a second Remove deleted) the first intake's markers. The two are then linked by
// the HANDOFF (Take From Other Intakes): the scoring intake's mouth goes over where the floor intake
// holds its stack, and holding its button takes the piece across. It has to be explicit, because a
// carried piece has its colliders off and trips no trigger — see IntakePull's header.
public class IntakeBuilderWindow : EditorWindow
{
    [MenuItem("Tools/RoboSim/Robot/Mechanisms/Build Intake", false, 25)]
    private static void Open() => GetWindow<IntakeBuilderWindow>("Build Intake");

    private MotorActuator motor;
    private int maxHeld = 3;
    private float slotSpacing = 1.5f;
    private bool reverseDropsInPlace;
    private bool takeFromOtherIntakes = true;
    private bool rotateHandles;
    private Vector2 scroll;

    // The intake being edited, resolved fresh each layout pass — the window never caches scene
    // objects across builds, so undo/redo and external edits can't leave it stale.
    private IntakePull Existing => IntakeSetup.FindExisting(motor);

    private void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGUI;
        if (motor == null && Selection.activeGameObject != null)
            motor = IntakeSetup.ResolveMotor(Selection.activeGameObject);
        AdoptExisting();
    }

    private void OnDisable() => SceneView.duringSceneGui -= OnSceneGUI;

    // Re-opening the window on a robot that already has an intake shows that intake's numbers
    // instead of defaults, so "edit" and "create" are the same flow.
    private void AdoptExisting()
    {
        IntakePull pull = Existing;
        if (pull == null) return;
        maxHeld = Mathf.Max(1, pull.maxHeld);
        slotSpacing = pull.slotSpacing;
        reverseDropsInPlace = pull.reverseDropsInPlace;
        takeFromOtherIntakes = pull.takeFromOtherIntakes;
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.HelpBox(
            "Adds a pull-force intake to an existing mechanism (a link with a MotorActuator). Hold " +
            "the mechanism's button to grab pieces at the mouth; they glide to the hold point and " +
            "stack; reverse gets rid of them — thrown out of the mouth, or simply DROPPED where they " +
            "sit if you tick Reverse Drops In Place.\n\n" +
            "After building, position everything in the Scene view: shrink the yellow IntakeMouth " +
            "box onto the opening, drag the hold point and slots where the stack should sit — and " +
            "ROTATE them to set how each piece sits (tilt the marker, the piece tilts with it).\n\n" +
            "One robot can have several: build one on the intake roller and another on the scoring " +
            "mechanism. Each is keyed to its own motor, so each rides its own button — and the second " +
            "can take pieces straight out of the first, as long as its mouth covers where the first one " +
            "holds its stack.",
            MessageType.Info);

        // Switching motors re-reads that motor's intake, so the fields below can never describe one
        // intake while Build writes them onto another.
        EditorGUI.BeginChangeCheck();
        motor = (MotorActuator)EditorGUILayout.ObjectField(
            new GUIContent("Intake Motor", "The roller link's MotorActuator — the thing that " +
                "already spins when you hold its button. If it has no motor yet, rig the joint " +
                "with Add or Fix Mechanism Joint or Auto-Detect Mechanisms first."),
            motor, typeof(MotorActuator), true);
        if (EditorGUI.EndChangeCheck()) AdoptExisting();

        if (motor == null && Selection.activeGameObject != null)
        {
            MotorActuator fromSelection = IntakeSetup.ResolveMotor(Selection.activeGameObject);
            if (fromSelection != null && GUILayout.Button($"Use '{fromSelection.name}' from the selection"))
            {
                motor = fromSelection;
                AdoptExisting();
            }
        }

        IntakePull existing = Existing;
        int others = IntakeSetup.AllOnRobot(motor).Length - (existing != null ? 1 : 0);
        if (existing != null)
            EditorGUILayout.HelpBox(
                $"This motor already has an intake ('{existing.name}'). Build updates it in place — " +
                "markers you have already positioned stay where you put them." +
                (others > 0 ? $" The robot's {others} other intake(s) are left alone." : ""),
                MessageType.None);
        else if (motor != null && others > 0)
            EditorGUILayout.HelpBox(
                $"This robot already has {others} intake(s), on other mechanisms. Build adds ANOTHER " +
                "one for this motor, with its own numbered markers (Intake2Mouth, Intake2HoldPoint, " +
                "...) — that is how a bot gets a grabbing intake AND a separate scoring mechanism. " +
                "The existing intakes are not touched.", MessageType.Info);

        maxHeld = EditorGUILayout.IntSlider(
            new GUIContent("Max Held", "How many pieces the intake holds before it's full. One " +
                "hold/slot marker per piece."),
            maxHeld, 1, 6);
        slotSpacing = EditorGUILayout.FloatField(
            new GUIContent("Slot Spacing", "Default gap between stacked pieces in WORLD units " +
                "(world is 10x scale; a cup is ~1.6). Only seeds NEW slot markers — dragged ones " +
                "keep their place."),
            slotSpacing);
        reverseDropsInPlace = EditorGUILayout.Toggle(
            new GUIContent("Reverse Drops In Place",
                "ON: reverse just LETS GO — each held piece turns back into a physical object exactly " +
                "where it sits and gravity does the rest, the way a real scoring mechanism dumps " +
                "(reverse, and the cup/pin falls out). Nothing is launched, nothing loose is shoved. " +
                "This is what you want for a basket or claw carried on an arm or a chain.\n\n" +
                "OFF: pieces are thrown out through the mouth — right for a roller intake that has to " +
                "spit them clear of itself."),
            reverseDropsInPlace);
        takeFromOtherIntakes = EditorGUILayout.Toggle(
            new GUIContent("Take From Other Intakes",
                "ON (default): this intake can take a piece straight out of ANOTHER intake on the " +
                "robot. Hold this one's button with its mouth over where the other one carries its " +
                "stack and the piece is handed across — that is how the floor intake loads the " +
                "scoring mechanism. It has to be explicit: a carried piece is kinematic with its " +
                "colliders off, so it trips no trigger and this intake is otherwise blind to it.\n\n" +
                "OFF: this intake only picks up loose pieces off the field."),
            takeFromOtherIntakes);

        rotateHandles = GUILayout.Toggle(rotateHandles,
            new GUIContent(rotateHandles ? "Scene handles: ROTATE" : "Scene handles: MOVE",
                "What the Scene-view handles on the hold point and slots do. Rotating a marker " +
                "sets how the piece in that slot sits."),
            "Button");

        // The one mistake this tool used to let happen silently: dragging markers on the SCENE
        // instance and wondering why Play looked the same — the field scene spawns the PREFAB.
        if (existing != null && PrefabStageUtility.GetCurrentPrefabStage() == null &&
            PrefabUtility.IsPartOfPrefabInstance(existing.gameObject))
            EditorGUILayout.HelpBox(
                "You are editing a scene INSTANCE. The field scene spawns the robot PREFAB, so " +
                "after positioning the mouth/hold/slots, apply the changes to the prefab " +
                "(Overrides > Apply All) — or edit in Prefab Mode instead.", MessageType.Warning);

        using (new EditorGUI.DisabledScope(motor == null))
        {
            if (GUILayout.Button(existing != null ? "Rebuild Intake"
                    : others > 0 ? "Build a Second Intake" : "Build Intake", GUILayout.Height(28)))
            {
                IntakePull pull = IntakeSetup.Build(motor, maxHeld, slotSpacing, reverseDropsInPlace,
                    takeFromOtherIntakes, useUndo: true);
                Selection.activeGameObject = pull.gameObject;
                SceneView.RepaintAll();
            }
        }

        using (new EditorGUI.DisabledScope(existing == null))
        {
            if (GUILayout.Button("Remove Intake") && EditorUtility.DisplayDialog("Remove Intake",
                    $"Delete '{(existing != null ? existing.name : "IntakeMouth")}' (with its " +
                    "IntakePull), its hold point and its slot markers? The mechanism itself is " +
                    "untouched, and so is any other intake on this robot.",
                    "Remove", "Cancel"))
            {
                IntakeSetup.Remove(Existing, useUndo: true);
                SceneView.RepaintAll();
            }
        }

        EditorGUILayout.EndScrollView();
    }

    // --- Scene-view preview ----------------------------------------------------------------------

    // Same deal as the claw builder's hold point: bare empties can't be clicked in the Scene view
    // and spend their lives buried inside the CAD, so the window draws them through the plastic
    // (zTest Always) and hands over handles. The arrow on each marker is the direction the piece
    // in that slot STANDS — rotating the marker moves the arrow AND the piece.
    private void OnSceneGUI(SceneView view)
    {
        IntakePull pull = Existing;
        if (pull == null) return;

        CompareFunction wasZTest = Handles.zTest;
        Handles.zTest = CompareFunction.Always;

        // The mouth trigger, in its own (scaled) local space.
        if (pull.GetComponent<Collider>() is BoxCollider box)
        {
            using (new Handles.DrawingScope(new Color(1f, 0.85f, 0.15f, 0.9f),
                       box.transform.localToWorldMatrix))
                Handles.DrawWireCube(box.center, box.size);
            Handles.color = Color.white;
            Handles.Label(box.transform.TransformPoint(box.center), "IntakeMouth (grab zone)");
        }

        Transform hold = pull.holdPoint;
        if (hold != null)
        {
            Handles.color = new Color(0.15f, 0.95f, 1f);
            Handles.DrawDottedLine(pull.transform.position, hold.position, 4f);
        }

        Transform[] anchors = pull.slotAnchors;
        int slots = Mathf.Max(1, pull.maxHeld);
        for (int i = 0; i < slots; i++)
        {
            Transform anchor = anchors != null && i < anchors.Length ? anchors[i] : null;
            if (anchor == null) continue;

            float handle = HandleUtility.GetHandleSize(anchor.position);
            Handles.color = i == 0 ? new Color(0.15f, 0.95f, 1f) : new Color(0.15f, 0.95f, 1f, 0.6f);
            Handles.SphereHandleCap(0, anchor.position, Quaternion.identity,
                handle * (i == 0 ? 0.25f : 0.16f), EventType.Repaint);

            // Which way a piece in this slot stands — the anchor's up, which the seating math
            // (IntakePull.CarryTo) actually uses, so what the arrow promises is what Play does.
            Vector3 up = anchor.rotation * Vector3.up;
            Handles.ArrowHandleCap(0, anchor.position, Quaternion.LookRotation(up), handle * 0.9f,
                EventType.Repaint);
            Handles.Label(anchor.position + up * handle,
                i == 0 ? "Hold point (pieces stand along this)" : $"Slot {i}");

            EditorGUI.BeginChangeCheck();
            if (rotateHandles)
            {
                Quaternion turned = Handles.RotationHandle(anchor.rotation, anchor.position);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(anchor, "Rotate intake slot");
                    anchor.rotation = turned;
                }
            }
            else
            {
                Vector3 moved = Handles.PositionHandle(anchor.position, anchor.rotation);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(anchor, "Move intake slot");
                    anchor.position = moved;
                }
            }
        }

        Handles.zTest = wasZTest;
    }
}
