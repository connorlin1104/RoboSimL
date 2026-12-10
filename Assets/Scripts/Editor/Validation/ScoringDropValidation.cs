using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Headless checks for getting a scored piece OUT of the mechanism.
//
// THE BUG THESE EXIST FOR: reversing the scoring mechanism handed the cup back to physics in the same
// instant it let go, so it turned solid while still between the rollers, found itself interpenetrating
// plastic, and jammed. Since 2026-12-06 it is solid to the world at once and passes through ONLY its own
// robot until it is clear (IntakePull.dropGhostSeconds); before that it was fully ghosted for 0.15 s and
// could fall into the stack below.
//
// Getting it DOWN onto the goal used to be checked here too (the goal magnet's descent speed). The
// magnets are gone (12-06): the goal and the pieces' own colliders stack a piece now, and
// PhysicalScoringValidation checks that.
//
// Usage: Tools > RoboSim > Validate > Validate Scoring Drop, or headless
//   Unity -batchmode -quit -projectPath . -executeMethod ScoringDropValidation.RunBatchValidate
public static class ScoringDropValidation
{

    [MenuItem("Tools/RoboSim/Validate/Validate Scoring Drop", false, 45)]
    private static void RunInteractive()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive("Validate Scoring Drop", Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch("Validate Scoring Drop", Run);

    private static string Run()
    {
        string previousScenePath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        int checks;
        SimulationMode previousMode = Physics.simulationMode;
        try
        {
            checks = ADroppedPieceIsSolidButPassesThroughItsRobot();   // 9
            checks += ThePassThroughHasAFloorAndACap();
            checks += ThePassThroughIsOptional();
            checks += APieceTakenByAnotherIntakeStopsPassingThrough();
        }
        finally
        {
            Physics.simulationMode = previousMode;
            // Don't leave the editor sitting on the throwaway fixture scene.
            if (!string.IsNullOrEmpty(previousScenePath))
                EditorSceneManager.OpenScene(previousScenePath, OpenSceneMode.Single);
        }

        return $"Validate Scoring Drop: PASSED ({checks} checks) — a piece released by the outtake is " +
               "solid to the world at once and passes through only its own robot until it is clear.";
    }

    // --- 1. Out of the mechanism ---------------------------------------------------------------------
    //
    // Rewritten 2026-12-06. The old rule switched the released piece's colliders OFF for dropGhostSeconds
    // (1.2 units of fall), so a piece let go close above a goal fell INTO the stack and turned solid
    // inside it (PhysicalScoringProbe). Now it is solid to the world at once and muted only against its
    // own robot, until it is clear of it. The fixture's "robot" is the outtake's own hierarchy with one
    // solid roller wrapped round the piece; the "goal" is a solid box that belongs to nobody.

    private static int ADroppedPieceIsSolidButPassesThroughItsRobot()
    {
        IntakePull outtake = MakeOuttake(out Rigidbody piece, out Collider roller, out Collider goal);
        Collider pc = piece.GetComponent<Collider>();
        ValidationUtil.Assert(outtake.TryCapture(piece), "the fixture starts with the outtake holding a piece");
        ValidationUtil.Assert(piece.isKinematic && !AnyColliderLive(piece),
            "a held piece is kinematic and ghosted — that is the carry model this releases FROM");

        ValidationUtil.Assert(outtake.EjectOneNow(), "reversing must release the piece it is holding");
        ValidationUtil.Assert(!piece.isKinematic,
            "the released piece must be DYNAMIC the instant it is let go — falling, not hanging in the mechanism");
        ValidationUtil.Assert(IntakePull.CarrierOf(piece) == null,
            "...and nobody's piece any more, or nothing could ever pick it up again");
        ValidationUtil.Assert(AllCollidersLive(piece),
            "it must be SOLID at once. Switched off, it falls up to 1.2 units through whatever is under it " +
            "and turns solid inside the stack it was dropped on");
        ValidationUtil.Assert(Physics.GetIgnoreCollision(pc, roller),
            "...but it must pass through its OWN robot, or it is solid inside the rollers and jams there");
        ValidationUtil.Assert(!Physics.GetIgnoreCollision(pc, goal),
            "...and only its own robot: a goal or a piece under it must stop it from the first step");

        // Still inside the roller after the window: still passing through it.
        StepFor(outtake, outtake.dropGhostSeconds + 0.1f);
        ValidationUtil.Assert(Physics.GetIgnoreCollision(pc, roller),
            "still inside the robot after dropGhostSeconds, it must still pass through it: unmuting it now " +
            "would pop it out of the mechanism sideways");

        // Clear of it: collides with the robot again.
        piece.transform.position += Vector3.right * 5f;
        Physics.SyncTransforms();
        StepFor(outtake, ValidationUtil.StepSeconds * 2f);
        ValidationUtil.Assert(!Physics.GetIgnoreCollision(pc, roller),
            "once clear of the robot it must collide with it again, or the robot drives through its own drop");

        Cleanup();
        return 9;
    }

    // Two limits on the pass-through: never shorter than dropGhostSeconds, and never longer than a second
    // for the parts of the robot the piece is not inside. The part it IS still inside waits until the two
    // are apart (12-08): switched back on inside it, the robot hooked the piece and carried it up as the
    // lift rose, and the goal's pin it was pressed into with it (Connor: "the entire chain gets dragged").
    private static int ThePassThroughHasAFloorAndACap()
    {
        IntakePull outtake = MakeOuttake(out Rigidbody piece, out Collider roller, out _);
        Collider pc = piece.GetComponent<Collider>();
        ValidationUtil.Assert(outtake.TryCapture(piece) && outtake.EjectOneNow(), "the fixture needs a released piece");
        piece.transform.position += Vector3.right * 5f;   // clear of the robot at once
        Physics.SyncTransforms();
        StepFor(outtake, outtake.dropGhostSeconds - ValidationUtil.StepSeconds * 3f);
        ValidationUtil.Assert(Physics.GetIgnoreCollision(pc, roller),
            "even clear of the robot it must pass through it for dropGhostSeconds: the mechanism moves too, " +
            "and that window is what the setting is for");
        StepFor(outtake, ValidationUtil.StepSeconds * 4f);
        ValidationUtil.Assert(!Physics.GetIgnoreCollision(pc, roller), "...and not a moment longer once it is clear");
        Cleanup();

        outtake = MakeOuttake(out piece, out roller, out _);
        pc = piece.GetComponent<Collider>();
        // Another part of the robot beside the piece, near enough to be muted with the roller, not touching it.
        var f = new GameObject("Frame");
        f.transform.SetParent(outtake.transform, false);
        f.transform.localPosition = new Vector3(1.2f, 0f, 0f);
        Collider frame = f.AddComponent<BoxCollider>();
        ((BoxCollider)frame).size = new Vector3(0.5f, 0.5f, 0.5f);
        Physics.SyncTransforms();
        ValidationUtil.Assert(outtake.TryCapture(piece) && outtake.EjectOneNow(), "the fixture needs a released piece");
        StepFor(outtake, 0.9f);
        ValidationUtil.Assert(Physics.GetIgnoreCollision(pc, roller) && Physics.GetIgnoreCollision(pc, frame),
            "inside the robot at 0.9 s it still passes through all of it nearby");
        StepFor(outtake, 0.2f);
        ValidationUtil.Assert(!Physics.GetIgnoreCollision(pc, frame),
            "...but not past a second for the parts of it the piece is not inside: a piece that comes to rest inside the " +
            "robot must not be a ghost to it forever");
        ValidationUtil.Assert(Physics.GetIgnoreCollision(pc, roller),
            "...while the roller it is still INSIDE stays muted: switched back on in there, the robot hooks the piece and " +
            "carries it off as the mechanism moves (12-08)");
        piece.transform.position += Vector3.up * 3f;   // out of the roller, clear of the frame
        Physics.SyncTransforms();
        StepFor(outtake, ValidationUtil.StepSeconds * 2f);
        ValidationUtil.Assert(!Physics.GetIgnoreCollision(pc, roller), "...until the two are apart, and then it collides again");
        Cleanup();
        return 8;
    }

    // Caught by a DIFFERENT intake while still passing through the first robot. Capturing switches the
    // piece's colliders off, and IgnoreCollision cannot be undone on a disabled collider, so the first
    // robot has to be given back its collisions before that happens.
    private static int APieceTakenByAnotherIntakeStopsPassingThrough()
    {
        IntakePull outtake = MakeOuttake(out Rigidbody piece, out Collider roller, out _);
        Collider pc = piece.GetComponent<Collider>();
        GameObject otherMouth = Track(new GameObject("OtherMouth"));
        otherMouth.AddComponent<BoxCollider>().isTrigger = true;
        IntakePull other = otherMouth.AddComponent<IntakePull>();
        other.logEvents = false;
        other.stabilizeHoldPoint = false;
        other.reverseDropsInPlace = true;
        other.dropGhostSeconds = 0f;

        ValidationUtil.Assert(outtake.TryCapture(piece) && outtake.EjectOneNow() && Physics.GetIgnoreCollision(pc, roller),
            "the fixture needs a piece falling out of the first robot, passing through it");
        ValidationUtil.Assert(other.TryCapture(piece), "...and a second intake that catches it");
        ValidationUtil.Assert(other.EjectOneNow() && AllCollidersLive(piece), "...and lets it go again, solid");
        ValidationUtil.Assert(!Physics.GetIgnoreCollision(pc, roller),
            "the first robot must collide with it again. Left muted, that piece passes through that robot for " +
            "the rest of the match");
        Cleanup();
        return 4;
    }

    // The escape hatch: 0 is the old solid-at-once behaviour, robot included.
    private static int ThePassThroughIsOptional()
    {
        IntakePull outtake = MakeOuttake(out Rigidbody piece, out Collider roller, out _);
        outtake.dropGhostSeconds = 0f;
        ValidationUtil.Assert(outtake.TryCapture(piece) && !AnyColliderLive(piece),
            "the fixture starts with a captured, ghosted piece");
        ValidationUtil.Assert(outtake.EjectOneNow(), "the fixture needs the release to happen");
        ValidationUtil.Assert(AllCollidersLive(piece) && !piece.isKinematic &&
                              !Physics.GetIgnoreCollision(piece.GetComponent<Collider>(), roller),
            "with dropGhostSeconds 0 the piece must be solid against everything at once, its robot included");
        Cleanup();
        return 3;
    }

    // --- Fixtures ------------------------------------------------------------------------------------

    private static readonly List<GameObject> spawned = new List<GameObject>();

    private static GameObject Track(GameObject go) { spawned.Add(go); return go; }

    private static void Cleanup()
    {
        foreach (GameObject go in spawned) if (go != null) Object.DestroyImmediate(go);
        spawned.Clear();
    }

    // A scoring mechanism set up the way the real one is: reverse LETS GO rather than launching. Its
    // hierarchy is the "robot": one solid roller round where the piece is held. The "goal" is a solid box
    // under the piece that belongs to nobody.
    private static IntakePull MakeOuttake(out Rigidbody piece, out Collider roller, out Collider goal)
    {
        IntakePull outtake = MakeOuttake(out piece);
        var r = new GameObject("Roller");
        r.transform.SetParent(outtake.transform, false);
        roller = r.AddComponent<BoxCollider>();
        ((BoxCollider)roller).size = new Vector3(1f, 1f, 1f);
        GameObject g = Track(new GameObject("GoalBox"));
        g.transform.position = new Vector3(0f, -0.6f, 0f);
        goal = g.AddComponent<BoxCollider>();
        ((BoxCollider)goal).size = new Vector3(1f, 0.5f, 1f);
        Physics.SyncTransforms();
        return outtake;
    }

    private static IntakePull MakeOuttake(out Rigidbody piece)
    {
        Cleanup();
        GameObject mouth = Track(new GameObject("Intake2Mouth"));
        BoxCollider box = mouth.AddComponent<BoxCollider>();
        box.isTrigger = true;
        box.size = new Vector3(4f, 4f, 4f);

        IntakePull outtake = mouth.AddComponent<IntakePull>();
        outtake.logEvents = false;
        outtake.stabilizeHoldPoint = false;   // no articulation here; the anchor rule has its own validator
        outtake.reverseDropsInPlace = true;
        outtake.maxHeld = 2;

        piece = MakePiece("Cup_Outtake", Vector3.zero);
        return outtake;
    }

    // A game piece: named so GamePiece.IsPiece sees it, with a solid collider and a real Rigidbody.
    private static Rigidbody MakePiece(string name, Vector3 at)
    {
        GameObject go = Track(new GameObject(name));
        go.transform.position = at;
        BoxCollider box = go.AddComponent<BoxCollider>();
        box.size = new Vector3(0.5f, 0.86f, 0.5f);
        Rigidbody rb = go.AddComponent<Rigidbody>();
        rb.useGravity = true;
        return rb;
    }

    private static void StepFor(IntakePull intake, float seconds)
    {
        for (float t = 0f; t < seconds; t += ValidationUtil.StepSeconds) intake.StepEjected(ValidationUtil.StepSeconds);
    }

    private static bool AnyColliderLive(Rigidbody rb)
    {
        foreach (Collider c in rb.GetComponentsInChildren<Collider>(true)) if (c.enabled) return true;
        return false;
    }

    private static bool AllCollidersLive(Rigidbody rb)
    {
        foreach (Collider c in rb.GetComponentsInChildren<Collider>(true)) if (!c.enabled) return false;
        return true;
    }
}
