using System;
using System.Collections.Generic;
using UnityEngine;

// Controller for a CASCADE (telescoping) lift: a stack of C-channel bars where each one slides out of
// the one below it. Unlike the DR4B — a closed kinematic loop that has to be faked with transform
// followers (see Dr4bLift) — a cascade is a pure SERIAL chain, which is exactly what an
// ArticulationBody tree expresses. So every bar here is a REAL prismatic link nested inside the one
// below it, with live colliders, and whatever rides the top (a claw arm and its claw) rides for free
// as a child in the physics tree.
//
// ONE hidden revolute joint (the driver, a MotorActuator mechanism on the buttons) supplies a 0->1
// Progress; this component turns that into a position target for every stage. The stages are NOT
// actuators and NOT registered mechanisms — if they were, ButtonRouter would fight this controller
// for their drives, the same rule a JointCoupler-driven follower obeys.
//
// Two motions, because teams rig cascades both ways:
//   All at once   — every bar extends together, each over its own travel.
//   One at a time — the bars run out in order (bottom-first or top-first), never at random.
//
// STALL. Lowered onto something (a goal stack, the robot's own frame), the lift stops there: the
// hidden driver is put where the lift really is and blocked from going further down, the lower bars
// hold where they are, and the top bar holds up all of its weight but StallPush, so whatever stopped
// it feels only that. Raising, or the top bar dropping away because what it rested on has gone,
// gives the lift back to the driver (put where the lift is again, so it never jumps).
//
// Why: the stage drives are Target drives, which reach their target in ONE step with whatever force
// that takes up to stageForceLimit (stiffness and damping do not enter into it: a bar sits exactly on
// its target, no sag). So a blocked bar pushes with the full limit at once, about 4x v3's weight, and
// the driver ran on to the bottom of its sweep and kept it there: a held cup went straight through
// the cup under it, the robot was lifted off the floor and pieces flew (Connor, 12-07).
//
// Wired by Tools > RoboSim > Robot > Mechanisms > Build Cascade Lift.
[DisallowMultipleComponent]
public class CascadeLift : MonoBehaviour
{
    // One sliding bar. `travel` is how far it can come out of the bar below it, in world units
    // (1 unit = 0.1 m) — measured from the C-channel at build time.
    [Serializable]
    public class Stage
    {
        public ArticulationBody body;
        public float travel;
        [Tooltip("For the Inspector only — which bar this is.")]
        public string label;
    }

    [Tooltip("The hidden revolute joint the buttons drive. Its angle, over the sweep, is the lift's 0->1 progress.")]
    public ArticulationBody driver;
    [Tooltip("The rigid robot base. Auto-resolved to the topmost ArticulationBody ancestor.")]
    public Transform chassis;

    [Header("Lift speed")]
    [Tooltip("Seconds to raise the lift fully while holding the UP button. Lower = faster. EDITABLE LIVE — " +
             "changing it here (even at Play) re-derives the hidden motor's speed and takes effect " +
             "immediately, no rebuild.")]
    public float raiseSeconds = 2f;

    // Internal: the driver's travel, used only to normalize progress. The user tunes per-stage travel
    // and the raise time instead, so this never needs to be touched.
    [HideInInspector] public float sweepDeg = 60f;

    [Header("Motion")]
    [Tooltip("OFF = every bar extends together (each over its own travel). ON = the bars run out one " +
             "at a time, in order.")]
    public bool oneAtATime;
    [Tooltip("One-at-a-time only: ON = the TOP bar goes first, OFF = the bottom bar goes first.")]
    public bool topFirst;

    [Header("Stages (bottom to top, wired by the cascade builder)")]
    public List<Stage> stages = new List<Stage>();

    [Header("Stage drive")]
    [Tooltip("Position spring gain holding each bar at its commanded height.")]
    public float stageStiffness = 20000f;
    [Tooltip("Velocity damping on each bar — enough to stop it ringing at the end of its travel.")]
    public float stageDamping = 500f;
    [Tooltip("Force limit per bar — the lift's stall force, so a lift jammed under the field stalls " +
             "like real hardware instead of shoving the whole robot. Gravity here is 10x, so this is " +
             "much higher than a small mechanism's: too low and the lift sags under the claw.")]
    public float stageForceLimit = 5000f;

    // How hard the lift may press down on whatever stops it on the way down, in force units (gravity is
    // 10x: a 1 kg piece weighs ~98). Stopped, the bars hold their own weight and press with just this.
    // Lowered onto a stack with the full stage force instead, a held cup went 1.7 deep into the cup under
    // it; holding the lift up and pressing 50, 0.15 (StackLoadProbe, 12-07). A constant, not a field:
    // robot scripts' saved shape is pinned (RobotBundleValidation), and a new field would need a bundle
    // format bump.
    public const float StallPush = 50f;

    // 0 at rest -> 1 fully extended. Read by the followers/UI; also handy in the Inspector while tuning.
    public float Progress { get; private set; }

    // True from the lift being stopped by something on its way down until it is raised, or whatever
    // stopped it has gone (the bars have come down to where the driver stopped).
    public bool Stalled { get; private set; }

    // Two ways a lift lowered onto something shows it. Its bars fall behind: lowering freely they are
    // together exactly one step's travel behind their targets (each sits on last step's target; the
    // driver has moved on since), and blocked they fall a second step behind. Or, the usual one, they
    // do NOT fall behind: a Target drive reaches its target whatever it takes, so they lift the ROBOT
    // instead (v2 on the stall check: 960, its own weight, on what stopped it). Then the top bar stops
    // coming down in the world: the last step told it to come down, and it came down less than
    // SlowShare of that, SlowSteps steps running. Only for a lift standing more or less upright.
    private const float BehindSteps = 1.5f;
    private const float SlowShare = 0.25f;
    private const int SlowSteps = 1;
    // Lowering, the top bar's drive gets only what it needs: to hold up what it carries, plus this much
    // acceleration of it. What it lands on before the stall catches it then feels that, not the whole
    // stageForceLimit: blocked, the bar gives way and falls behind (caught at once) instead of lifting
    // the robot (caught a step later, and shoving it). Measured 12-07 (LiftStall / LiftMotion), landing
    // peak on a scale v2 / v3, and the chassis's shake lowering (raising: 1.6 / 25.1 deg/s):
    //   no cap: 1523 / 1603, robot shoved 0.13 / 0.20; shake 3.2 / 22.8
    //   1000:    910 / 1035, shoved 0.005 / 0.019;   shake 2.5 / 24.2
    //   600:     434 / 732,  shoved 0.001 / 0.006;   shake 1.7 / 21.1
    //   300:     341 / 438,  shoved 0.002 / 0.012;   shake 5.0 / 38.7 (too little to stop the bar cleanly)
    private const float LowerAccel = 600f;
    // Stalled, the top bar dropping this far below where it stopped means what it rested on has gone.
    // Further than a cup slides as it seats under StallPush. (A lift that runs its top bar in FIRST and
    // stalls with it already all the way in cannot drop, so stays stalled until raised; neither cascade
    // robot is rigged one at a time.)
    private const float ResumeDrop = 0.1f;

    private float restRad;
    private MotorActuator driverMotor;
    private float[] carried;    // per stage: the mass of the bar and everything it carries
    private float[] desired;    // per stage: where the driver's progress puts it, this step
    private float stalledTop;   // the top bar's height (along its travel) when the lift stalled
    private float toldBefore, toldLast;   // the bars' targets together, two steps ago and last step
    private float topYLast;               // the top bar's world height last step
    private int slowSteps;
    private float lastAppliedRaiseSeconds = float.NaN;   // so the first step always syncs the speed

    void Awake()
    {
        if (chassis == null) chassis = RobotRoot.Chassis(this);
        restRad = DriverRad();
        BakeDrives();
        ApplyLiftSpeed();
    }

    // Bake every stage's xDrive as a stiff position drive. Public so the authoring tool can bake the
    // SAME drive at edit time — edit-mode Physics.Simulate never runs Awake, and the validation
    // harness would otherwise be testing a different lift from the one that ships (the reason
    // JointCoupler.BakeDrive and PneumaticActuator's bake are public too).
    public void BakeDrives()
    {
        float seconds = Mathf.Max(0.05f, raiseSeconds);
        foreach (Stage s in stages)
        {
            if (s == null || s.body == null) continue;
            ArticulationDrive d = s.body.xDrive;   // struct: copy, modify, assign back
            d.driveType = ArticulationDriveType.Target;
            d.stiffness = stageStiffness;
            d.damping = stageDamping;
            d.forceLimit = stageForceLimit;
            s.body.xDrive = d;
            // maxJointVelocity is units/s for a prismatic joint. The default caps a stage well below
            // the speed a short raise time asks for, which silently makes every lift take the same
            // (slow) time however the raise seconds are set. One-at-a-time crams each stage's travel
            // into a fraction of the raise, so size for the worst case: the whole travel in one slot.
            s.body.maxJointVelocity = Mathf.Max(1f, Mathf.Abs(s.travel) / seconds * 3f);
        }
    }

    // Re-derive the hidden motor's speed from raiseSeconds + the sweep, exactly as Dr4bLift does: the
    // driver runs at maxRpm*6 deg/s, so a full sweep takes sweepDeg/(maxRpm*6) s. Also pins the
    // driver's angle whenever the button is released, so contact can't back-drive the lift up or down.
    private void ApplyLiftSpeed()
    {
        if (driver == null) return;
        if (driverMotor == null) driverMotor = driver.GetComponent<MotorActuator>();
        if (driverMotor == null) return;
        float seconds = Mathf.Max(0.05f, raiseSeconds);
        driverMotor.SetMaxRpm(Mathf.Abs(sweepDeg) / (6f * seconds));
        driverMotor.SetHoldPositionWhenIdle(true);
        lastAppliedRaiseSeconds = raiseSeconds;
    }

    void FixedUpdate() => ApplyStep();

    // One step: read the driver's progress and command every stage's height. Public so a headless
    // edit-mode harness (Physics.Simulate, which never calls FixedUpdate) can step the lift the same
    // way it steps a JointCoupler.
    public void ApplyStep()
    {
        if (driver == null) return;
        if (raiseSeconds != lastAppliedRaiseSeconds) { BakeDrives(); ApplyLiftSpeed(); }

        float sweepRad = Mathf.Max(1e-4f, Mathf.Abs(sweepDeg) * Mathf.Deg2Rad);
        Progress = Mathf.Clamp01((DriverRad() - restRad) / sweepRad);

        int n = stages.Count;
        if (n == 0) return;
        SetDesired();
        UpdateStall();

        for (int i = 0; i < n; i++)
        {
            Stage s = stages[i];
            if (s == null || s.body == null) continue;
            if (Stalled && i == n - 1) { Press(s, i); continue; }
            if (i == n - 1) Limit(s, Lowering() ? Mathf.Min(stageForceLimit, Mathf.Abs(Weight(s, i)) + Carried(i) * LowerAccel) : stageForceLimit);
            s.body.SetDriveTarget(ArticulationDriveAxis.X, desired[i]);
        }
    }

    private bool Lowering() => driverMotor != null && driverMotor.JointDirection(driverMotor.CurrentInput) < 0;

    // The weight a bar holds up along its travel: everything it carries, under gravity.
    private float Weight(Stage s, int i)
    {
        Vector3 raise = Up(s) * (s.body.transform.rotation * s.body.anchorRotation * Vector3.right);
        return Carried(i) * Vector3.Dot(-Physics.gravity, raise);
    }

    private static void Limit(Stage s, float forceLimit)
    {
        ArticulationDrive d = s.body.xDrive;
        if (Mathf.Approximately(d.forceLimit, forceLimit)) return;
        d.forceLimit = forceLimit;
        s.body.xDrive = d;
    }

    private void SetDesired()
    {
        int n = stages.Count;
        if (desired == null || desired.Length != n) desired = new float[n];
        for (int i = 0; i < n; i++)
            if (stages[i] != null) desired[i] = FractionAt(Progress, i, n) * stages[i].travel;
    }

    private void UpdateStall()
    {
        if (driverMotor == null) return;
        Stage top = stages[stages.Count - 1];
        if (top == null || top.body == null) return;

        float told = 0f, behind = 0f;
        for (int i = 0; i < stages.Count; i++)
        {
            if (stages[i] == null || stages[i].body == null) continue;
            told += Up(stages[i]) * desired[i];
            behind += Height(stages[i]) - Up(stages[i]) * desired[i];
        }
        float topY = top.body.transform.position.y;
        float toldDown = toldBefore - toldLast;   // what the last physics step was told: the bars together down this much
        float cameDown = topYLast - topY;         // what the top bar did in the world
        float upright = Vector3.Dot(Up(top) * (top.body.transform.rotation * top.body.anchorRotation * Vector3.right), Vector3.up);
        // How far this step's targets moved: the bars trail them by that much and no more while nothing is
        // in the way (a Target drive gets there in one step). Usually one step of the input, but not the
        // step the input drops: the driver still turns at the old speed for that step, so slowing from
        // full speed to 0.3 left the bars a full-speed step behind and read as stopped (AiScoreSession, 12-08).
        float toldMove = Mathf.Abs(told - toldLast);
        toldBefore = toldLast;
        toldLast = told;
        topYLast = topY;

        int asked = driverMotor.JointDirection(driverMotor.CurrentInput);   // + raises: Progress grows with the driver's angle
        if (Stalled)
        {
            if (asked > 0 || Height(top) < stalledTop - ResumeDrop) SetStalled(false);
            return;
        }
        if (asked >= 0) { slowSteps = 0; return; }
        float step = Mathf.Abs(driverMotor.CurrentInput) * TotalTravel() / Mathf.Max(0.05f, raiseSeconds) * Time.fixedDeltaTime;
        bool slow = upright > 0.5f && toldDown > 0.25f * step && cameDown < SlowShare * toldDown * upright;
        slowSteps = slow ? slowSteps + 1 : 0;
        if (behind > BehindSteps * Mathf.Max(step, toldMove) + 1e-4f || slowSteps >= SlowSteps) SetStalled(true);
    }

    private void SetStalled(bool stalled)
    {
        Stage top = stages[stages.Count - 1];
        if (!stalled) Limit(top, stageForceLimit);
        SyncDriver();
        Stalled = stalled;
        stalledTop = Height(top);
        slowSteps = 0;
        float told = 0f;   // the slow test starts over from here: nothing was told before
        for (int i = 0; i < stages.Count; i++) if (stages[i] != null) told += Up(stages[i]) * desired[i];
        toldBefore = toldLast = told;
        driverMotor.Block(stalled ? -1 : 0);   // stalled: the driver may not go further down; it may go up at once
        driverMotor.Resync();                  // an idle hold takes the driver's new angle
    }

    // The top bar while stalled: its drive holds up everything it carries but StallPush. A Target drive
    // pushes with its whole force limit toward a target out of reach, so the limit IS the force.
    private void Press(Stage s, int i)
    {
        float holdUp = Weight(s, i) - StallPush;
        ArticulationDrive d = s.body.xDrive;
        d.forceLimit = Mathf.Abs(holdUp);
        d.target = Joint(s.body.jointPosition) + Up(s) * Mathf.Sign(holdUp) * 10f;
        s.body.xDrive = d;
    }

    // Puts the hidden driver at the angle whose progress has the bars where they are now, so the lift
    // holds, raises or goes on down from there with no jump and no dead travel.
    private void SyncDriver()
    {
        float extended = 0f;
        foreach (Stage s in stages) if (s != null && s.body != null) extended += Height(s);
        float lo = 0f, hi = 1f;
        for (int k = 0; k < 24; k++)
        {
            float mid = (lo + hi) / 2f, at = 0f;
            for (int i = 0; i < stages.Count; i++)
                if (stages[i] != null) at += FractionAt(mid, i, stages.Count) * Mathf.Abs(stages[i].travel);
            if (at < extended) lo = mid; else hi = mid;
        }
        float sweepRad = Mathf.Max(1e-4f, Mathf.Abs(sweepDeg) * Mathf.Deg2Rad);
        Progress = (lo + hi) / 2f;
        driver.jointPosition = new ArticulationReducedSpace(restRad + Progress * sweepRad);
        driver.jointVelocity = new ArticulationReducedSpace(0f);
        SetDesired();
    }

    // How far a bar is out along its own travel.
    private static float Height(Stage s) => Up(s) * Joint(s.body.jointPosition);

    private static float Up(Stage s) => s.travel < 0f ? -1f : 1f;

    private static float Joint(ArticulationReducedSpace r)
    {
        float v = r.dofCount > 0 ? r[0] : 0f;
        return float.IsNaN(v) ? 0f : v;
    }

    private float TotalTravel()
    {
        float total = 0f;
        foreach (Stage s in stages) if (s != null) total += Mathf.Abs(s.travel);
        return total;
    }

    private float Carried(int i)
    {
        if (carried == null || carried.Length != stages.Count)
        {
            carried = new float[stages.Count];
            for (int k = 0; k < stages.Count; k++)
                if (stages[k] != null && stages[k].body != null)
                    foreach (ArticulationBody b in stages[k].body.GetComponentsInChildren<ArticulationBody>())
                        if (b.enabled) carried[k] += b.mass;
        }
        return carried[i];
    }

    // How far through ITS OWN travel stage i should be at the current progress.
    //  - all at once:   every stage tracks the whole press.
    //  - one at a time: the press is split into n equal slots; the stage whose turn it is runs 0->1
    //    across its slot while the ones before it stay out and the ones after stay in. Which slot a
    //    stage gets is its position in the order, so the sequence is always ascending or descending —
    //    never random.
    public float StageFraction(int index, int count) => FractionAt(Progress, index, count);

    private float FractionAt(float progress, int index, int count)
    {
        if (!oneAtATime || count <= 1) return progress;
        int slot = topFirst ? count - 1 - index : index;
        return Mathf.Clamp01(progress * count - slot);
    }

    private float DriverRad()
    {
        if (driver == null) return 0f;
        ArticulationReducedSpace p = driver.jointPosition;
        // A joint's position reads NaN until it has been stepped once; treat that as "at rest" rather
        // than poisoning every stage target with NaN on the first frame.
        float rad = p.dofCount > 0 ? p[0] : 0f;
        return float.IsNaN(rad) ? restRad : rad;
    }
}
