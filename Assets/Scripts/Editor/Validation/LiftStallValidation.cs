using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

// A CASCADE LOWERED ONTO SOMETHING STOPS ON IT, PRESSES LIGHTLY, AND RAISES AT ONCE.
//
// Connor, 12-07: lowering a held cup onto a goal stack "the robot seemingly breaks, lags, and the
// robot and game objects go flying", and the cup "can still go through cups". The stages are stiff
// position drives (force limit 5000 each, about 4x v3's weight) that followed a hidden driver which
// ran on down to the bottom of its sweep whatever was in the way, so the lift pressed the stack with
// thousands. CascadeLift now STALLS: stopped on its way down, the bars hold their own weight and
// press with only StallPush, and the driver is blocked where they stopped.
//
// Every robot with a cascade, on the bare floor, the real components stepped by hand (MotorActuator
// on the driver, CascadeLift.ApplyStep, as LiftMotionValidation does). The thing in the way is a
// SCALE: a plate on a stiff vertical spring under the top bar, touching nothing but the top bar: (not even what hangs off it on hinges, which would fold out of the way and say more
// about the hinge than the lift), so the force on it is the spring's stretch times its stiffness.
//
// Claims, per robot:
//   1. Lowered freely, at full speed and at 0.3, from the top to the bottom, and held down there 1 s
//      more, it never stalls. Nor lowered at full speed and slowed to 0.3 halfway, as the AI does for
//      the last unit (the bars are a full-speed step behind on the step it slows, and that read as stopped).
//   2. Lowered at full speed onto the scale and held down 2 s, it stalls there and presses on average
//      no more than 2x StallPush over the last 1.5 s, and landing does not shove the robot more than
//      0.05 across (the top bar lowering at full stage force lifted one end and shoved it 0.13-0.20).
//      The peak as it lands is reported, not claimed.
//   3. Let go while stopped, it still presses no more than 2x StallPush.
//   4. Pressed up while stopped, the top bar rises 0.05 within 0.1 s.
//   5. Lowered onto the scale again, held down, and the scale taken away, it carries on to the bottom
//      within 2 s, and never jumps back up on the way.
//   6. Lowered onto it once more and let go, and the scale taken away, it settles where it drops to and
//      does not climb back.
//
//   Unity -batchmode -quit -projectPath . -executeMethod LiftStallValidation.RunBatchValidate
public static class LiftStallValidation
{
    private const string Title = "Lift Stall";
    private const int SettleSteps = 150;
    private const int MaxTravelSteps = 600;
    private const float PushMultiple = 2f;       // the most the scale may read, as a multiple of StallPush
    private const float RaiseWithin = 0.1f;      // seconds for the top bar to rise RaiseBy once pressed up
    private const float RaiseBy = 0.05f;
    private const float MaxShove = 0.05f;
    private const float ScaleStiffness = 1e5f;   // 50 of push = 0.0005 of stretch
    private const float ScaleDamping = 2000f;

    [MenuItem("Tools/RoboSim/Validate/Validate Lift Stall", false, 23)]
    private static void RunInteractive() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var lines = new StringBuilder();
        int checks = 0, tested = 0;
        SimulationMode previous = Physics.simulationMode;
        try
        {
            foreach (string path in RoboSimPaths.RobotPrefabPaths())
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null || prefab.GetComponent<RobotMotorController>() == null) continue;
                if (prefab.GetComponentInChildren<CascadeLift>(true) == null) continue;
                tested++;
                checks += OneRobot(prefab, lines);
            }
        }
        finally { Physics.simulationMode = previous; }
        ValidationUtil.Assert(tested > 0, "no robot with a CascadeLift was found, so nothing was checked.");
        return $"{Title}: PASSED ({checks} checks) on {tested} robot(s).\n{lines.ToString().TrimEnd()}";
    }

    private sealed class Rig
    {
        public string name;
        public RobotMotorController motor;
        public CascadeLift lift;
        public MotorActuator driver;
        public Transform top;          // the top bar
        public ArticulationBody plate; // the scale
        public ArticulationBody scale; // its base, moved away and back
        public Vector3 scaleAt;
        public float push;             // what the scale reads this step

        public float TopHeight => top.position.y;
    }

    private static int OneRobot(GameObject prefab, StringBuilder lines)
    {
        ArticulationBody root = ValidationUtil.SpawnOnBareFloor(prefab, out RobotMotorController motor);
        CascadeLift lift = root.GetComponentInChildren<CascadeLift>(true);
        motor.Initialise();
        MotorActuator driver = lift.driver != null ? lift.driver.GetComponent<MotorActuator>() : null;
        ValidationUtil.Assert(driver != null, $"'{prefab.name}': the CascadeLift's driver has no MotorActuator.");
        driver.Configure();
        lift.BakeDrives();
        Physics.simulationMode = SimulationMode.Script;
        var r = new Rig { name = prefab.name, motor = motor, lift = lift, driver = driver, top = lift.stages.Last().body.transform };
        float limit = PushMultiple * CascadeLift.StallPush;
        Hold(r, 0f, SettleSteps);

        // 1. Freely, top to bottom.
        string free = "";
        foreach ((float speed, float slowTo) in new[] { (1f, 1f), (0.3f, 0.3f), (1f, 0.3f) })
        {
            Run(r, 1f, () => lift.Progress >= 0.99f);
            Hold(r, 0f, SettleSteps);
            int stalledSteps = 0;
            int steps = Run(r, -speed, () => lift.Progress <= 0.5f, () => { if (lift.Stalled) stalledSteps++; });
            steps += Run(r, -slowTo, () => lift.Progress <= 0.01f, () => { if (lift.Stalled) stalledSteps++; });
            bool down = lift.Progress <= 0.01f;
            Hold(r, -slowTo, 100, () => { if (lift.Stalled) stalledSteps++; });
            string how = speed == slowTo ? $"at {speed:0.0}" : $"at {speed:0.0} slowing to {slowTo:0.0} halfway";
            ValidationUtil.Assert(down && stalledSteps == 0,
                $"1. '{r.name}' lowered freely {how} and held down at the bottom: stalled for {stalledSteps} steps, got down {down}. " +
                "Nothing is in its way; the stall's tests are catching a lift that is starting, slowing, running or already down.");
            free += $"{(free == "" ? "" : ", ")}{how} in {steps * ValidationUtil.StepSeconds:0.00} s";
        }

        // The scale, under the top bar as it stands halfway up.
        Run(r, 1f, () => lift.Progress >= 0.5f);
        Hold(r, 0f, SettleSteps);
        r.plate = AddScale(root, r.top);
        r.scale = r.plate.transform.parent.GetComponent<ArticulationBody>();
        r.scaleAt = r.scale.transform.position;
        Run(r, 1f, () => lift.Progress >= 0.99f);
        Hold(r, 0f, SettleSteps);

        // 2. Onto it at full speed, held down 2 s.
        Vector3 rootBefore = root.transform.position;
        int landed = -1, stalledAt = -1, step = 0;
        float peak = 0f, sum = 0f;
        int counted = 0;
        Hold(r, -1f, 300, () =>
        {
            if (landed < 0 && r.push > 1f) landed = step;
            if (stalledAt < 0 && lift.Stalled) stalledAt = step;
            if (landed >= 0 && step - landed < 10) peak = Mathf.Max(peak, r.push);
            if (step >= 150) { sum += r.push; counted++; }
            step++;
        });
        float held = sum / Mathf.Max(1, counted);
        float shoved = Vector3.ProjectOnPlane(root.transform.position - rootBefore, Vector3.up).magnitude;
        ValidationUtil.Assert(landed >= 0 && lift.Stalled,
            $"2. '{r.name}' lowered onto the scale: {(landed < 0 ? "never reached it" : "reached it")}, stalled {lift.Stalled} " +
            $"(progress {lift.Progress:0.00}).");
        ValidationUtil.Assert(shoved <= MaxShove,
            $"2. '{r.name}' landing on the scale shoved the robot {shoved:0.000} across (at most {MaxShove}); peak {peak:0}. The top bar " +
            "came down with more force than it needs, so what it landed on lifted the robot instead of stopping the bar.");
        ValidationUtil.Assert(held <= limit,
            $"2. '{r.name}' held down on the scale presses {held:0} on average over the last 1.5 s; at most {limit:0} " +
            $"({PushMultiple}x StallPush {CascadeLift.StallPush:0}). Pressing that hard is what drove a held cup through the cup under it.");

        // 3. Let go.
        sum = 0f; counted = 0; step = 0;
        Hold(r, 0f, 100, () => { if (step++ >= 50) { sum += r.push; counted++; } });
        float letGo = sum / Mathf.Max(1, counted);
        ValidationUtil.Assert(letGo <= limit,
            $"3. '{r.name}' let go while stopped on the scale presses {letGo:0}; at most {limit:0}. The driver ran on " +
            "below where the lift stopped, and its hold now drives the bars down into what stopped them.");

        // 4. Up.
        float from = r.TopHeight;
        int rose = Run(r, 1f, () => r.TopHeight >= from + RaiseBy, null, 100);
        ValidationUtil.Assert(rose * ValidationUtil.StepSeconds <= RaiseWithin,
            $"4. '{r.name}' pressed up while stopped: the top bar took {rose * ValidationUtil.StepSeconds:0.00} s to rise {RaiseBy} " +
            $"(at most {RaiseWithin}). The driver is not where the lift stopped, and has to come back first.");
        Hold(r, 1f, 20);

        // 5. Onto it again, then it is taken away.
        Hold(r, -1f, 100);
        bool stalledAgain = lift.Stalled;
        Scale(r, false);
        float lastTop = r.TopHeight, jump = 0f;
        int carried = Run(r, -1f, () => lift.Progress <= 0.02f, () => { jump = Mathf.Max(jump, r.TopHeight - lastTop); lastTop = r.TopHeight; }, 200);
        ValidationUtil.Assert(stalledAgain && lift.Progress <= 0.02f && !lift.Stalled,
            $"5. '{r.name}': stalled on the scale {stalledAgain}; with it gone and still held down it got to progress " +
            $"{lift.Progress:0.00} in 2 s (stalled {lift.Stalled}). Whatever stopped it has gone and it should carry on down.");
        ValidationUtil.Assert(jump <= 0.01f,
            $"5. '{r.name}': held down with the scale gone, the top bar jumped UP {jump:0.000} in one step on its way down. The " +
            "driver was left where the lift stopped, above where the bar had dropped to.");

        // 6. Onto it once more, let go, then it is taken away.
        Run(r, 1f, () => lift.Progress >= 0.99f);
        Hold(r, 0f, 50);
        Scale(r, true);
        Hold(r, -1f, 150);
        bool stalledHeld = lift.Stalled;
        float heldTop = r.TopHeight, heldProgress = lift.Progress, heldPush = r.push;
        Hold(r, 0f, 50);
        bool stalledLetGo = lift.Stalled;
        Scale(r, false);
        float lowest = r.TopHeight, climbed = 0f;
        Hold(r, 0f, 150, () => { lowest = Mathf.Min(lowest, r.TopHeight); climbed = Mathf.Max(climbed, r.TopHeight - lowest); });
        ValidationUtil.Assert(stalledLetGo && !lift.Stalled && climbed <= 0.01f,
            $"6. '{r.name}': let go stalled on the scale ({stalledLetGo}) and the scale taken away, the top bar climbed {climbed:0.000} back " +
            $"up from the lowest it dropped to (stalled {lift.Stalled} after 1.5 s). The driver's hold kept the angle it had before. " +
            $"[held down: stalled {stalledHeld}, progress {heldProgress:0.00}, top {heldTop:0.000}, push {heldPush:0}; let go: top {r.TopHeight:0.000}]");
        Hold(r, 0f, 10);

        lines.AppendLine($"  '{r.name}': lowers freely {free} without stalling; onto the scale at full speed it lands at peak " +
                         $"{peak:0} for 0.1 s (robot shoved {shoved:0.000} across), stalls {(stalledAt - landed) * ValidationUtil.StepSeconds:0.00} s after landing, presses " +
                         $"{held:0} held down and {letGo:0} let go (StallPush {CascadeLift.StallPush:0}); up again in " +
                         $"{rose * ValidationUtil.StepSeconds:0.00} s; scale gone, down in {carried * ValidationUtil.StepSeconds:0.00} s");
        return 11;
    }

    // The scale in place under the top bar, or out of the way (moved, not switched off: switching a collider
    // off forgets which collisions it ignores).
    // Back in place, it is put under the top bar where the bar is now: the robot can shift a little.
    private static void Scale(Rig r, bool there)
    {
        Vector3 at = r.scaleAt + Vector3.down * 50f;
        if (there)
        {
            Bounds b = BarBounds(r.top);
            at = new Vector3(b.center.x, r.scaleAt.y, b.center.z);
        }
        r.scale.TeleportRoot(at, Quaternion.identity);
        r.push = 0f;
    }

    private static List<Collider> BarColliders(Transform top)
    {
        ArticulationBody bar = top.GetComponent<ArticulationBody>();
        return top.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger && c.attachedArticulationBody == bar).ToList();
    }

    private static Bounds BarBounds(Transform top)
    {
        List<Collider> cols = BarColliders(top);
        Bounds b = cols[0].bounds;
        foreach (Collider c in cols) b.Encapsulate(c.bounds);
        return b;
    }

    // A plate on a stiff vertical spring, just under the top bar's own colliders, that collides with
    // nothing else.
    private static ArticulationBody AddScale(ArticulationBody robot, Transform top)
    {
        List<Collider> topCols = BarColliders(top);
        ValidationUtil.Assert(topCols.Count > 0, $"the top bar {top.name} has no colliders of its own to land on the scale.");
        Bounds b = BarBounds(top);

        var baseGo = new GameObject("StallScale");
        baseGo.transform.position = new Vector3(b.center.x, b.min.y - 0.06f, b.center.z);
        ArticulationBody baseBody = baseGo.AddComponent<ArticulationBody>();
        baseBody.immovable = true;
        baseBody.useGravity = false;
        var plateGo = new GameObject("Plate");
        plateGo.transform.SetParent(baseGo.transform, false);
        ArticulationBody plate = plateGo.AddComponent<ArticulationBody>();
        plate.jointType = ArticulationJointType.PrismaticJoint;
        plate.linearLockX = ArticulationDofLock.FreeMotion;
        plate.anchorRotation = Quaternion.FromToRotation(Vector3.right, Vector3.up);
        plate.mass = 1f;
        plate.useGravity = false;
        plate.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        ArticulationDrive d = plate.xDrive;
        d.driveType = ArticulationDriveType.Force;   // a spring: a Target drive reaches its target in one step and never stretches
        d.stiffness = ScaleStiffness;
        d.damping = ScaleDamping;
        d.forceLimit = 1e8f;
        d.target = 0f;
        plate.xDrive = d;
        BoxCollider box = plateGo.AddComponent<BoxCollider>();
        box.size = new Vector3(b.size.x + 1f, 0.1f, b.size.z + 1f);

        var mine = new HashSet<Collider>(topCols);
        foreach (Collider c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
            if (c != box && !mine.Contains(c)) Physics.IgnoreCollision(box, c);
        Physics.SyncTransforms();
        return plate;
    }

    // Holds the lift's input for `steps` steps.
    private static void Hold(Rig r, float input, int steps, System.Action each = null)
    {
        for (int i = 0; i < steps; i++) { Step(r, input); each?.Invoke(); }
    }

    // Holds the lift's input until `done` (at most `max` steps); returns the steps it took.
    private static int Run(Rig r, float input, System.Func<bool> done, System.Action each = null, int max = MaxTravelSteps)
    {
        for (int i = 0; i < max; i++)
        {
            if (done()) return i;
            Step(r, input);
            each?.Invoke();
        }
        return max;
    }

    // One step as FixedUpdate runs it: the buttons, the drivetrain, the lift, physics.
    private static void Step(Rig r, float input)
    {
        if (!Mathf.Approximately(r.driver.CurrentInput, input)) r.driver.SetInput(input);
        r.motor.SetManualInput(0f, 0f);
        r.motor.ApplyStep(ValidationUtil.StepSeconds);
        r.lift.ApplyStep();
        TestRobot.Step(1);
        if (r.plate != null)
        {
            ArticulationReducedSpace p = r.plate.jointPosition;
            r.push = p.dofCount > 0 ? Mathf.Max(0f, -p[0] * ScaleStiffness) : 0f;
        }
    }
}
