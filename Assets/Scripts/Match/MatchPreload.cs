using UnityEngine;

// Every robot starts the match holding a match load (Connor 12-13: "all bots start with a matchload of their
// alliance color / yellow. for the purposes of v3, just have it inside the intake for now, with yellow facing
// away from the intake"): its alliance's pin, alone, caught in its floor intake (the lowest IntakePull, as
// AiPickup finds it), lying along the intake's slots with its yellow end toward the slots' up, away from the
// mouth. On v3 the slots' up points to the back, so v3 scores it yellow end UP: the end toward the mouth
// lands down (AiScore's flip, slice 3a).
//
// A robot with no IntakePull (a claw robot) starts with nothing, for now: Why says so.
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

    // Spawns the alliance's pin and puts it in `robot`'s floor intake, yellow end away from the mouth.
    public static Rigidbody Give(GameObject robot, out string why)
    {
        IntakePull intake = AiPickup.FloorIntake(robot);
        if (intake == null) { why = "it has no intake"; return null; }
        if (intake.HeldCount > 0) { why = "its intake already holds something"; return null; }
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

        // Lying along the slots, its yellow end toward their up, its middle on slot 0.
        Vector3 up = intake.SlotUp(0);
        pin.transform.rotation = Quaternion.FromToRotation(GoalStack.StandingAxis(pin, up), up) * pin.transform.rotation;
        if (PieceHalves.TryRead(pin, up, out _, out PieceHalves.Look upper) && upper != PieceHalves.Look.Yellow)
        {
            Vector3 level = Vector3.Cross(up, Mathf.Abs(up.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            pin.transform.RotateAround(pin.transform.TransformPoint(pin.centerOfMass), level, 180f);
        }
        pin.transform.position += intake.SlotPosition(0) - pin.transform.TransformPoint(pin.centerOfMass);
        Physics.SyncTransforms();

        if (!intake.TryCapture(pin)) { why = $"{intake.name} would not take it"; Destroy(load); return null; }
        why = null;
        return pin;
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
