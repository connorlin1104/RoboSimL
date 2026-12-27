using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;
using Look = PieceHalves.Look;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the full field: a claw robot's preload (Connor 12-26: "in the claw on a claw
// robot"), with 654V_v2 as the player's robot, red.
//
//   - On the robot's first physics step (MatchPreload): its claw holds its alliance's pin alone, the clamp shut,
//     the pin carried (kinematic, ghosted), standing up the robot's up with its yellow end on top and its red half
//     below.
//   - Settled: still so, its middle on the claw's hold point.
//   - The clamp's toggle, the call its button makes, opens it: the claw lets go, and the pin is solid and loose.
//   - Stood over an empty red alliance goal (GoalRedSouth) at the attitude it was held in, it lands yellow end up,
//     its red half down in the goal: dropped on a goal without the flip, the preload scores yellow up.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod ClawPreloadSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). Gives the player v2 and puts
// the selection back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class ClawPreloadSessionValidation
{
    private const string Name = "ClawPreloadSessionValidation";
    public const string ClawPrefabPath = RoboSimPaths.RobotsFolder + "/654V_v2.prefab";
    private const string Goal = "GoalRedSouth";
    private const float SettleSeconds = 2f;
    private const float OpenSeconds = 1.5f;     // the pin to fall out of the opened claw
    private const float ArriveSeconds = 8f;     // the stood pin to come to rest on the goal
    private const float FirstStepOff = 0.15f;   // its middle from the hold point on the step it is given (the robot moves in the step)
    private const float SettledOff = 0.1f;      // ...and once the robot has settled
    private const float UprightDegrees = 5f;

    static ClawPreloadSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 240);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GiveThePlayer(Name, ClawPrefabPath);
        Begin(Name, preload: true);
    }

    private sealed class Given
    {
        public bool Seen;
        public string Problem = "never given";
        public float Off;
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "the robot's first step";
        var given = new Given();
        EachStep(() => See(given));
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        StopEachStep();

        GameObject robot = Player();
        ClawGrab claw = robot != null ? robot.GetComponentInChildren<ClawGrab>() : null;
        MatchPreload preload = robot != null ? robot.GetComponent<MatchPreload>() : null;
        Claim(robot != null && claw != null && AiPickup.FloorIntake(robot) == null && preload != null &&
              RobotAlliance.Of(robot.transform) == Alliance.Red,
            $"Fixture: the player's robot is a red claw robot with no intake ({(robot != null ? robot.name : "none")}: claw " +
            $"{(claw != null ? claw.name : "none")}, floor intake {(robot != null && AiPickup.FloorIntake(robot) != null ? "yes" : "none")}, " +
            $"preload {(preload != null ? "added" : "none")}, {(robot != null ? RobotAlliance.Of(robot.transform).ToString() : "-")})");
        if (claw == null || preload == null) yield break;

        Claim(given.Seen && given.Problem == "",
            "On the robot's first physics step its claw holds its alliance's pin alone, the clamp shut, the pin carried, standing " +
            $"yellow end up, its middle {given.Off:F3} from the hold point (at most {FirstStepOff}){(given.Problem == "" ? "" : ": " + given.Problem)}");
        Rigidbody pin = preload.Pin;
        if (pin == null) yield break;

        Doing = "settled";
        string settled = Problem(robot, claw, preload, SettledOff, out float off);
        Claim(settled == "",
            $"Settled, {SettleSeconds} s on, it still holds it so, its middle {off:F3} from the hold point (at most {SettledOff}); " +
            $"its bottom {Bottom(pin) - FloorUnder(pin):F2} over the floor{(settled == "" ? "" : ": " + settled)}");
        Quaternion heldAt = pin.rotation;

        // ---- The clamp's button opens it ----
        Doing = "opening the clamp";
        claw.clampPneumatic.Toggle();
        foreach (object _ in Hold(OpenSeconds)) yield return null;
        var held = new List<Rigidbody>();
        claw.HeldPieces(held);
        Claim(!claw.Closed && held.Count == 0 && !pin.isKinematic && pin.detectCollisions && Middle(pin).y < claw.HoldTf.position.y,
            $"The clamp's toggle (what its button calls) opens it and the claw lets go: clamp {(claw.Closed ? "shut" : "open")}, holding " +
            $"{held.Count}, the pin {(pin.isKinematic ? "kinematic" : "dynamic")} and {(pin.detectCollisions ? "solid" : "ghosted")}, " +
            $"its middle {Middle(pin).y - claw.HoldTf.position.y:F2} from the hold point's height");

        // ---- Scored at once: on a goal, at the attitude it was held in ----
        Doing = "on " + Goal;
        GoalStack goal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).FirstOrDefault(g => g.name == Goal);
        Claim(goal != null && goal.SeatedCount == 0 && goal.TryGetSeat(pin, out _),
            $"Fixture: {Goal} is on the field, empty, and takes the pin ({(goal != null ? StackOf(goal) : "missing")})");
        if (goal == null || !goal.TryGetSeat(pin, out Vector3 seat)) yield break;
        PlayRobot.PutAtRest(pin, new Vector2(seat.x, seat.z), seat.y + 0.5f, heldAt);
        float dropped = Time.time;
        while (!goal.IsSeated(pin) && Time.time - dropped < ArriveSeconds) yield return null;
        foreach (object _ in Hold(0.5f)) yield return null;
        string stack = StackOf(goal);
        Claim(goal.IsSeated(pin) && stack == "goal > pin R/Y",
            $"Stood over {Goal} at the attitude it was held in, it lands yellow end up, its red half down in the goal ('{stack}')");
    }

    // The first step MatchPreload has run (it switches itself off), read once.
    private static void See(Given given)
    {
        if (given.Seen) return;
        GameObject robot = Player();
        MatchPreload p = robot != null ? robot.GetComponent<MatchPreload>() : null;
        ClawGrab claw = robot != null ? robot.GetComponentInChildren<ClawGrab>() : null;
        if (p == null || p.enabled || claw == null) return;
        given.Seen = true;
        given.Problem = Problem(robot, claw, p, FirstStepOff, out given.Off);
    }

    // "" when `claw` holds the robot's pin alone, shut, carried, standing up the robot's up, yellow end on top, its
    // middle within `within` of the hold point.
    private static string Problem(GameObject robot, ClawGrab claw, MatchPreload p, float within, out float off)
    {
        off = float.NaN;
        if (p.Pin == null) return $"no pin ({p.Why})";
        var held = new List<Rigidbody>();
        claw.HeldPieces(held);
        if (held.Count != 1 || held[0] != p.Pin)
            return $"its claw holds {held.Count} ({string.Join(", ", held.Select(h => h.name))}), not its pin alone";
        if (!claw.Closed) return "the clamp is open";
        if (!p.Pin.isKinematic || p.Pin.detectCollisions)
            return $"the pin is not carried ({(p.Pin.isKinematic ? "kinematic" : "dynamic")}, {(p.Pin.detectCollisions ? "solid" : "ghosted")})";
        Vector3 up = robot.transform.up;
        Look colour = RobotAlliance.Of(robot.transform) == Alliance.Red ? Look.Red : Look.Blue;
        if (!PieceHalves.TryRead(p.Pin, up, out Look lower, out Look upper)) return "its halves cannot be read";
        if (lower != colour || upper != Look.Yellow) return $"its {lower} half below and its {upper} half on top (wanted {colour}, then yellow)";
        float tilt = Vector3.Angle(GoalStack.StandingAxis(p.Pin, up), up);
        if (tilt > UprightDegrees) return $"{tilt:F0} degrees off the robot's up";
        off = Vector3.Distance(Middle(p.Pin), claw.HoldTf.position);
        return off <= within ? "" : $"its middle {off:F3} from the hold point";
    }

    private static GameObject Player() =>
        Object.FindObjectsByType<RobotSpawner>(FindObjectsSortMode.None).Select(s => s.SpawnedRobot).FirstOrDefault(r => r != null);

    // The pin's visible middle: its centre of mass is no guide while it is ghosted (PhysX puts it back on the pivot).
    private static Vector3 Middle(Rigidbody pin) => Extent(pin).center;

    private static float Bottom(Rigidbody pin) => Extent(pin).min.y;

    private static Bounds Extent(Rigidbody pin)
    {
        MeshRenderer[] renderers = pin.GetComponentsInChildren<MeshRenderer>();
        Bounds b = renderers[0].bounds;
        foreach (MeshRenderer r in renderers) b.Encapsulate(r.bounds);
        return b;
    }

    // The field's floor under the pin: the highest hit straight down that is neither a piece nor a robot.
    private static float FloorUnder(Rigidbody pin)
    {
        Vector3 from = Middle(pin) + Vector3.up * 50f;
        float floor = float.NegativeInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(from, Vector3.down, 100f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.attachedRigidbody != null || hit.collider.GetComponentInParent<ArticulationBody>() != null) continue;
            floor = Mathf.Max(floor, hit.point.y);
        }
        return floor;
    }

    private static string StackOf(GoalStack goal)
    {
        var stack = new List<MatchRules.StackPiece>();
        PieceHalves.ReadGoal(goal, stack);
        return MatchValidation.Describe(stack);
    }
}
