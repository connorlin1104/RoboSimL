using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Carrying a piece on a robot that is DRIVING, on every shipped robot with an intake.
//
// 1. NO TRAILING (2026-11-22, Connor: "if the bot is moving very fast while intaking it like follow behind
//    in midair and it looks bad"). The glide used to step glideSpeed through WORLD space toward a slot that
//    moved with the robot, so at full speed (v3: 17 u/s against a 6 u/s glide) the piece fell further
//    behind every step and never arrived. A piece captured 3 u behind its slot at full speed must now only
//    ever get closer, and must arrive in about the time the glide takes standing still.
//
// 2. SOLID WHILE SEATED (HeldPieceProxies). Once it arrives, the robot carries a solid copy of it: a real
//    collider on a robot link, never a trigger, posed where the piece visibly is, muted against every
//    collider of its own robot and NOT against the world, and the link's mass properties do not move
//    (carried pieces stay weightless). Letting go removes the copy and the piece is solid itself again.
//
// Usage: Tools > RoboSim > Validate > Validate Intake Carry, or headless
//   Unity -batchmode -quit -projectPath . -executeMethod IntakeCarryValidation.RunBatchValidate
public static class IntakeCarryValidation
{
    [MenuItem("Tools/RoboSim/Validate/Validate Intake Carry", false, 25)]
    private static void RunInteractive()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive("Validate Intake Carry", Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch("Validate Intake Carry", Run);

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly MethodInfo IntakeAwake = typeof(IntakePull).GetMethod("Awake", Any);
    private static readonly MethodInfo IntakeFixedUpdate = typeof(IntakePull).GetMethod("FixedUpdate", Any);
    private static readonly MethodInfo SlotWorldPos = typeof(IntakePull).GetMethod("SlotWorldPos", Any);
    private static readonly MethodInfo ReleaseAll = typeof(IntakePull).GetMethod("ReleaseAll", Any);

    private const float BehindSlot = 3f;

    private static string Run()
    {
        ValidationUtil.Assert(IntakeAwake != null && IntakeFixedUpdate != null && SlotWorldPos != null && ReleaseAll != null,
            "IntakePull's Awake/FixedUpdate/SlotWorldPos/ReleaseAll were renamed — this check drives them by reflection");
        int checks = 0;
        var lines = new System.Text.StringBuilder();
        foreach (GameObject prefab in RoboSimPaths.RobotPrefabs())
        {
            IntakePull[] intakes = prefab.GetComponentsInChildren<IntakePull>(true);
            if (intakes.Length == 0 || prefab.GetComponentInChildren<RobotMotorController>(true) == null) continue;
            for (int i = 0; i < intakes.Length; i++)
                checks += CarryOne(prefab, i, lines);
        }
        ValidationUtil.Assert(checks > 0, "no shipped robot has an intake — nothing was checked");
        return $"Validate Intake Carry: PASSED ({checks} checks)\n{lines.ToString().TrimEnd()}";
    }

    private static int CarryOne(GameObject prefab, int index, System.Text.StringBuilder lines)
    {
        SimulationMode previous = Physics.simulationMode;
        try
        {
            ArticulationBody root = ValidationUtil.SpawnOnBareFloor(prefab, out RobotMotorController motor);
            motor.Initialise();
            IntakePull intake = root.GetComponentsInChildren<IntakePull>(true)[index];
            IntakeAwake.Invoke(intake, null);
            Physics.simulationMode = SimulationMode.Script;
            TipOverValidation.StepDriven(motor, 0f, 0f, 100);   // settle
            TipOverValidation.StepDriven(motor, 1f, 0f, 150);   // up to full speed
            Vector3 forward = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up).normalized;
            float speed = Vector3.Dot(root.linearVelocity, forward);
            string label = $"'{prefab.name}' intake {index} ('{intake.name}', glide {intake.glideSpeed:0.#} u/s)";

            Vector3 slot = Slot(intake);
            Rigidbody piece = MakePiece(slot - forward * BehindSlot);
            ArticulationBody link = (intake.slotAnchors != null && intake.slotAnchors.Length > 0 && intake.slotAnchors[0] != null
                ? intake.slotAnchors[0] : intake.holdPoint != null ? intake.holdPoint : intake.transform)
                .GetComponentInParent<ArticulationBody>();
            Vector3 comBefore = link.centerOfMass;
            ValidationUtil.Assert(intake.TryCapture(piece), $"{label}: could not capture the test piece");

            // 1. Only ever closer, and arrives.
            slotWhenPlaced = slot;
            float last = Distance(intake, piece), worst = 0f;
            int arrivedAt = -1;
            int budget = Mathf.CeilToInt((BehindSlot / Mathf.Max(intake.glideSpeed, 0.1f) + 0.5f) / ValidationUtil.StepSeconds);
            for (int step = 0; step < budget && arrivedAt < 0; step++)
            {
                Tick(motor, intake);
                float d = Distance(intake, piece);
                worst = Mathf.Max(worst, d - last);
                last = d;
                if (d < 0.01f) arrivedAt = step;
            }
            ValidationUtil.Assert(worst <= 1e-3f,
                $"{label}: at {speed:0.0} u/s the piece fell {worst:0.000} u further behind its slot in one step — it trails the robot");
            ValidationUtil.Assert(arrivedAt >= 0,
                $"{label}: at {speed:0.0} u/s the piece is still {last:0.00} u from its slot after {budget} steps — it never arrives");

            // 2. The solid copy.
            for (int s = 0; s < 3; s++) Tick(motor, intake);
            var proxies = new List<Collider>();
            foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
                if (c.name == HeldPieceProxies.ProxyName) proxies.Add(c);
            ValidationUtil.Assert(proxies.Count > 0, $"{label}: a seated piece left the robot no solid copy");
            Bounds pieceBounds = piece.GetComponentInChildren<Collider>(true).bounds;
            Collider floor = GameObject.Find("Floor").GetComponent<Collider>();
            foreach (Collider proxy in proxies)
            {
                ValidationUtil.Assert(proxy.enabled && !proxy.isTrigger && proxy.attachedArticulationBody != null && proxy.attachedRigidbody == null,
                    $"{label}: the copy must be a live solid collider on a robot link, with no Rigidbody of its own");
                // Against the SLOT, not the piece's transform: a kinematic follower is placed from the
                // slot as it was before the step, so at full speed it reads one step (0.17 u) behind.
                Vector3 seated = Slot(intake) + (pieceBounds.center - intake.CarriedCenter(piece));
                ValidationUtil.Assert((proxy.bounds.center - seated).magnitude < 0.05f,
                    $"{label}: the copy sits {(proxy.bounds.center - seated).magnitude:0.00} u from where its piece is seated");
                foreach (Collider own in root.GetComponentsInChildren<Collider>(true))
                    if (own != proxy && own.enabled && !own.isTrigger && own.name != HeldPieceProxies.ProxyName)
                        ValidationUtil.Assert(Physics.GetIgnoreCollision(proxy, own),
                            $"{label}: the copy collides with its own robot's '{own.name}' — the stack must pass through the robot");
                ValidationUtil.Assert(!Physics.GetIgnoreCollision(proxy, floor),
                    $"{label}: the copy ignores the world — it must hit what the robot hits");
            }
            ValidationUtil.Assert((link.centerOfMass - comBefore).magnitude < 1e-4f,
                $"{label}: carrying a piece moved the link's centre of mass by {(link.centerOfMass - comBefore).magnitude:0.0000} — carried pieces are weightless");

            // Letting go.
            ReleaseAll.Invoke(intake, null);
            int left = 0;
            foreach (Collider c in root.GetComponentsInChildren<Collider>(true)) if (c.name == HeldPieceProxies.ProxyName) left++;
            ValidationUtil.Assert(left == 0, $"{label}: {left} solid copies outlived the piece being let go");
            foreach (Collider c in piece.GetComponentsInChildren<Collider>(true))
                ValidationUtil.Assert(c.enabled, $"{label}: the released piece is not solid again");

            lines.AppendLine($"    {label}: captured {BehindSlot:0} u behind at {speed:0.0} u/s, arrived in " +
                             $"{(arrivedAt + 1) * ValidationUtil.StepSeconds:0.00} s, {proxies.Count} solid copies");
            return 9;
        }
        finally { Physics.simulationMode = previous; }
    }

    // Where the slot was when the intake placed the piece this step. A kinematic follower is aimed at the
    // slot BEFORE the step moves the robot, so measuring against the slot afterwards would add a step of
    // travel (0.17 u at full speed) to every reading; this measures the glide itself.
    private static Vector3 slotWhenPlaced;

    private static void Tick(RobotMotorController motor, IntakePull intake)
    {
        motor.SetManualInput(1f, 0f);
        motor.ApplyStep(ValidationUtil.StepSeconds);
        slotWhenPlaced = Slot(intake);
        IntakeFixedUpdate.Invoke(intake, null);
        RobotPhysicsValidation.Step(1);
    }

    private static Vector3 Slot(IntakePull intake) => (Vector3)SlotWorldPos.Invoke(intake, new object[] { 0 });

    private static float Distance(IntakePull intake, Rigidbody piece) => (intake.CarriedCenter(piece) - slotWhenPlaced).magnitude;

    private static Rigidbody MakePiece(Vector3 centre)
    {
        var go = new GameObject("Cup_CarryTest");
        go.transform.position = centre;
        GameObject shell = GameObject.CreatePrimitive(PrimitiveType.Cube);
        shell.transform.SetParent(go.transform, false);
        Rigidbody rb = go.AddComponent<Rigidbody>();
        rb.mass = 0.1f;
        rb.centerOfMass = Vector3.zero;
        rb.position = centre;
        Physics.SyncTransforms();
        return rb;
    }
}
