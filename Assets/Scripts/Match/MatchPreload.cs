using UnityEngine;

// Every robot starts the match holding a match load (Connor 12-13: "all bots start with a matchload of their
// alliance color / yellow. for the purposes of v3, just have it inside the intake for now, with yellow facing
// away from the intake"): its alliance's pin, alone, caught in its floor intake (the lowest IntakePull, as
// AiPickup finds it), lying along the intake's slots with its yellow end toward the slots' up, away from the
// mouth. On v3 the slots' up points to the back, so v3 scores it yellow end UP: the end toward the mouth
// lands down (AiScore's flip, slice 3a).
//
// A robot with no IntakePull holds it in its claw (ClawGrab) instead (Connor 12-26: "in the claw on a claw robot"):
// standing up the robot's up, yellow end on top, its middle on the claw's hold point, and the clamp shut through its
// piston as its button would, so the driver's next press opens it. Dropped on a goal without the flip, it lands
// yellow end UP. v2's claw arm keeps the claw level as it swings (its mount follows the arm at -1), so only the flip
// turns it over. A robot with neither starts with nothing: Why says so.
//
// RobotSpawner adds this to every robot it places, the player's and each AI robot's (RobotSpawner.Watching),
// once the robot's alliance is set. It gives the pin on the robot's first physics step, once every intake has
// started, and then switches itself off. The pin comes from a match loader of the robot's alliance
// (MatchLoaderController.Spawn, shaped to a pin alone), not through the loader's request, so it is not one of
// the loader's loads. MatchPreloadSettings.On switches it off: the older Play sessions start empty, as they
// were written to.
public class MatchPreload : MonoBehaviour
{
    // The pin it gave, or null: not yet, switched off, or Why.
    public Rigidbody Pin { get; private set; }
    public string Why { get; private set; } = "not given yet";

    // RobotSpawner's call, for each robot it places.
    public static void Add(GameObject robot)
    {
        if (robot == null || !MatchPreloadSettings.On || robot.GetComponent<MatchPreload>() != null) return;
        robot.AddComponent<MatchPreload>();
    }

    void FixedUpdate()
    {
        Pin = Give(gameObject, out string why);
        Why = why;
        if (Pin == null) Debug.Log($"MatchPreload: {name} starts with nothing: {why}.", this);
        enabled = false;
    }

    // Spawns the alliance's pin and puts it in `robot`'s floor intake, yellow end away from the mouth, or, with no
    // intake, in its claw, yellow end up.
    public static Rigidbody Give(GameObject robot, out string why)
    {
        IntakePull intake = AiPickup.FloorIntake(robot);
        ClawGrab claw = intake == null ? ClawOf(robot) : null;
        if (intake == null && claw == null) { why = "it has no intake or claw"; return null; }
        if (intake != null && intake.HeldCount > 0) { why = "its intake already holds something"; return null; }
        if (claw != null && claw.HeldCount > 0) { why = "its claw already holds something"; return null; }
        if (claw != null && claw.clampPneumatic == null) { why = "its claw has no clamp"; return null; }
        Alliance us = RobotAlliance.Of(robot.transform);
        MatchLoaderController loader = null;
        foreach (MatchLoaderController l in FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.InstanceID))
            if (l.Alliance == us) { loader = l; break; }
        if (loader == null) { why = $"there is no {us} match loader to take its pin from"; return null; }

        GameObject load = loader.Spawn(PinAlone, 0f);
        Rigidbody pin = null;
        if (load != null)
            foreach (Rigidbody rb in load.GetComponentsInChildren<Rigidbody>())
                if (rb.name.StartsWith("Pin")) pin = rb;
        if (pin == null) { why = $"{loader.name} made no pin"; if (load != null) Destroy(load); return null; }

        if (intake != null)
        {
            // Lying along the slots, its yellow end toward their up, its middle on slot 0.
            Stand(pin, intake.SlotUp(0), intake.SlotPosition(0));
            if (!intake.TryCapture(pin)) { why = $"{intake.name} would not take it"; Destroy(load); return null; }
        }
        else
        {
            // Standing up the robot's up, yellow end on top, its middle on the hold point; then the clamp shuts.
            Stand(pin, claw.UprightWorldDir(), claw.HoldTf.position);
            if (!claw.TryCapture(pin)) { why = $"{claw.name} would not take it"; Destroy(load); return null; }
            claw.Close();
        }
        why = null;
        return pin;
    }

    // Turns `pin` to lie along `up`, its yellow end toward it, and puts its middle at `at`.
    private static void Stand(Rigidbody pin, Vector3 up, Vector3 at)
    {
        pin.transform.rotation = Quaternion.FromToRotation(GoalStack.StandingAxis(pin, up), up) * pin.transform.rotation;
        if (PieceHalves.TryRead(pin, up, out _, out PieceHalves.Look upper) && upper != PieceHalves.Look.Yellow)
        {
            Vector3 level = Vector3.Cross(up, Mathf.Abs(up.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            pin.transform.RotateAround(pin.transform.TransformPoint(pin.centerOfMass), level, 180f);
        }
        pin.transform.position += at - pin.transform.TransformPoint(pin.centerOfMass);
        Physics.SyncTransforms();
    }

    // The robot's working claw, or null.
    private static ClawGrab ClawOf(GameObject robot)
    {
        foreach (ClawGrab c in robot.GetComponentsInChildren<ClawGrab>())
            if (c.enabled) return c;
        return null;
    }

    // The pin alone, out of the eight loads (which way up does not matter: Give turns it).
    private static MatchLoadKind PinAlone
    {
        get
        {
            foreach (MatchLoadKind kind in MatchLoadKind.All)
                if (kind.Pieces == MatchLoadPieces.Pin) return kind;
            return MatchLoadKind.All[0];
        }
    }
}
