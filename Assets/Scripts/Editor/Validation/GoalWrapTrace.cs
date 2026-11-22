using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;

// TEMP DIAGNOSTIC (2026-11-18): one goal-wrap hit, step by step. Which rail pushes, whether the
// rotation is what the rails' roll speeds allow (no slip: yaw = (vL - vR) / track), and where the
// energy comes from. Env ROBOSIM_TRACE_ROBOT (default 654V_v3), ROBOSIM_TRACE_OFFSET (default -1.5).
public static class GoalWrapTrace
{
    public static void RunBatchProbe() => ValidationUtil.RunBatch("Goal Wrap Trace", Run);

    private static string Run()
    {
        string robot = System.Environment.GetEnvironmentVariable("ROBOSIM_TRACE_ROBOT") ?? "654V_v3";
        float offset = float.TryParse(System.Environment.GetEnvironmentVariable("ROBOSIM_TRACE_OFFSET"), out float o) ? o : -1.5f;

        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        List<BoxCollider> source = GoalEntrapmentValidation.NearestGoalRing(out _, out Vector3 c);
        var panels = source.Select(b => (pos: b.transform.position - c, rot: b.transform.rotation,
            scale: b.transform.lossyScale, size: b.size, centre: b.center)).ToList();

        GameObject prefab = RoboSimPaths.RobotPrefabs().First(p => p.name == robot);
        ArticulationBody root = ValidationUtil.SpawnOnBareFloor(prefab, out RobotMotorController motor);
        motor.Initialise();
        Physics.simulationMode = SimulationMode.Script;
        TipOverValidation.StepDriven(motor, 0f, 0f, 100);

        Vector3 fwd0 = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up).normalized;
        Vector3 start = root.worldCenterOfMass; start.y = 0f;
        Vector3 ringCentre = start + fwd0 * 30f + Vector3.Cross(Vector3.up, fwd0) * offset;
        var ring = new GameObject("Goal");
        foreach (var p in panels)
        {
            var wall = new GameObject("Wall");
            wall.transform.SetParent(ring.transform);
            wall.transform.SetPositionAndRotation(ringCentre + p.pos, p.rot);
            wall.transform.localScale = p.scale;
            BoxCollider box = wall.AddComponent<BoxCollider>();
            box.size = p.size; box.center = p.centre;
            if (float.TryParse(System.Environment.GetEnvironmentVariable("ROBOSIM_TRACE_GOALMU"), out float mu))
                box.sharedMaterial = new PhysicsMaterial("GoalMu") { dynamicFriction = mu, staticFriction = mu,
                    frictionCombine = PhysicsMaterialCombine.Maximum };
        }
        Physics.SyncTransforms();

        ArticulationBody[] L = motor.leftWheels.Where(w => w != null).ToArray();
        ArticulationBody[] R = motor.rightWheels.Where(w => w != null).ToArray();
        float radius = DrivetrainTuning.MeasureWheelRadius(L.Concat(R));
        ArticulationBody[] links = root.GetComponentsInChildren<ArticulationBody>();
        float full = motor.maxWheelRpm * 6f;

        float Roll(ArticulationBody[] side, bool invert)
            => side.Average(w => w.jointVelocity.dofCount > 0 ? w.jointVelocity[0] : 0f) * radius * (invert ? -1f : 1f);
        float KE() => links.Sum(l => 0.5f * l.mass * l.linearVelocity.sqrMagnitude
                                   + 0.5f * Vector3.Dot(l.angularVelocity, Vector3.Scale(l.inertiaTensor,
                                        Quaternion.Inverse(l.transform.rotation * l.inertiaTensorRotation) * l.angularVelocity)));

        var sb = new StringBuilder($"Goal Wrap Trace: {robot}, offset {offset}, wheel r {radius:0.000} u, full {full * Mathf.Deg2Rad * radius:0.00} u/s, mass {links.Sum(l => l.mass):0.00}\n");
        sb.AppendLine("   t   yaw   yawRails  vFwd  vLat |  vL    vR  |  KE    dKE  | dist  goalAng  contacts");
        int contactStep = -1; float peakYaw = 0f, sumYaw = 0f;
        int release = int.TryParse(System.Environment.GetEnvironmentVariable("ROBOSIM_TRACE_RELEASE"), out int rl) ? rl : -1;
        int releasedAt = -1, stoppedAt = -1; float travel = 0f, turned = 0f;
        float lastKE = KE();
        for (int i = 0; i < 500; i++)
        {
            bool let = release >= 0 && contactStep >= 0 && i - contactStep >= release;
            if (let && releasedAt < 0) { releasedAt = i; sb.AppendLine($"RELEASE at contact+{release} steps"); }
            TipOverValidation.StepDriven(motor, let ? 0f : 1f, 0f, 1);
            if (releasedAt >= 0 && stoppedAt < 0)
            {
                travel += Vector3.ProjectOnPlane(root.linearVelocity, Vector3.up).magnitude * ValidationUtil.StepSeconds;
                turned += Mathf.Abs(root.angularVelocity.y) * Mathf.Rad2Deg * ValidationUtil.StepSeconds;
                if (Vector3.ProjectOnPlane(root.linearVelocity, Vector3.up).magnitude < 0.3f && Mathf.Abs(root.angularVelocity.y) * Mathf.Rad2Deg < 10f) stoppedAt = i;
            }
            Vector3 fwd = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 com = root.worldCenterOfMass;
            Vector3 lp = L.Aggregate(Vector3.zero, (a, w) => a + w.transform.position) / L.Length;
            Vector3 rp = R.Aggregate(Vector3.zero, (a, w) => a + w.transform.position) / R.Length;
            float track = Mathf.Abs(Vector3.Dot(rp - lp, right));
            float vL = Roll(L, motor.invertLeft), vR = Roll(R, motor.invertRight);
            float yaw = root.angularVelocity.y * Mathf.Rad2Deg;
            // Left rail forward faster than right turns the robot clockwise seen from above (+y yaw).
            float yawRails = (vL - vR) / Mathf.Max(track, 1e-3f) * Mathf.Rad2Deg;
            float ke = KE(), dke = ke - lastKE; lastKE = ke;

            // Nearest wall to the robot's colliders.
            float dist = float.PositiveInfinity; Vector3 at = Vector3.zero;
            foreach (Collider rc in root.GetComponentsInChildren<Collider>())
            {
                if (!rc.enabled || rc.isTrigger) continue;
                foreach (BoxCollider wc in ring.GetComponentsInChildren<BoxCollider>())
                {
                    Vector3 pw = wc.ClosestPoint(rc.bounds.center), pr = rc.ClosestPoint(pw);
                    float d = (pw - pr).magnitude;
                    if (d < dist) { dist = d; at = pw; }
                }
            }
            if (contactStep < 0 && dist < 0.05f) contactStep = i;
            if (contactStep >= 0 && i - contactStep < 150) { peakYaw = Mathf.Max(peakYaw, Mathf.Abs(yaw)); sumYaw += Mathf.Abs(yaw) * ValidationUtil.StepSeconds; }
            if (releasedAt >= 0 ? (i - releasedAt) % 10 != 0 || stoppedAt >= 0 && i > stoppedAt + 10
                : contactStep < 0 ? i % 50 != 0 : (i - contactStep) > 120 || ((i - contactStep) > 40 && (i - contactStep) % 4 != 0)) continue;
            Vector3 rel = Vector3.ProjectOnPlane(at - com, Vector3.up);
            float ang = Vector3.SignedAngle(fwd, rel, Vector3.up);
            sb.AppendLine($"{i * ValidationUtil.StepSeconds,5:0.00} {yaw,5:0} {yawRails,7:0}  {Vector3.Dot(root.linearVelocity, fwd),5:0.0} {Vector3.Dot(root.linearVelocity, right),5:0.0} | {vL,5:0.0} {vR,5:0.0} | {ke,6:0} {dke,6:0.0} | {dist,4:0.00} {ang,5:0}@{rel.magnitude:0.0}  track {track:0.00}");
        }
        if (releasedAt >= 0) sb.AppendLine($"STOP after release: {(stoppedAt < 0 ? "never (>" + (500 - releasedAt) * ValidationUtil.StepSeconds + " s)" : ((stoppedAt - releasedAt) * ValidationUtil.StepSeconds).ToString("0.00") + " s")}, slid {travel:0.0} u, turned {turned:0} deg");
        sb.AppendLine($"SUMMARY peak yaw {peakYaw:0} deg/s, turned {sumYaw:0} deg in 1.5 s after contact");
        return System.Environment.GetEnvironmentVariable("ROBOSIM_TRACE_SUMMARY") == "1"
            ? sb.ToString().Split('\n')[0] + "\n" + sb.ToString().Split('\n').Last(l => l.StartsWith("SUMMARY"))
            : sb.ToString().TrimEnd();
    }
}
