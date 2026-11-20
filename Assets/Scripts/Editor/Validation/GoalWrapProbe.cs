using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;

// PROBE: A ROBOT DRIVEN INTO A GOAL OFF-CENTRE, stick held full forward. Built 2026-11-18 for Connor:
// "if it hits a goal so that it turns the bot, it curves around it very very fast" (forward held;
// also on 1.2.0 build 1). The goal is copied from the real field (its octagon of box colliders, as
// GoalEntrapmentValidation does) onto the bare floor, and the robot arrives at full speed with its
// centre line `offset` to one side of the ring centre. Printed per offset: speed at impact, peak
// yaw rate and yaw over the 1.5 s after first contact, peak planar speed, and the robot's own
// held-pivot yaw rate for scale. Asserted nowhere. Env: ROBOSIM_PROBE_ROBOT filters by name.
public static class GoalWrapProbe
{
    public static void RunBatchProbe() => ValidationUtil.RunBatch("Goal Wrap", Run);

    private struct Panel { public Vector3 pos; public Quaternion rot; public Vector3 scale, size, centre; }

    private static string Run()
    {
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        List<BoxCollider> source = GoalEntrapmentValidation.NearestGoalRing(out string goal, out Vector3 c);
        var panels = new List<Panel>();
        float radius = 0f;
        foreach (BoxCollider b in source)
        {
            panels.Add(new Panel { pos = b.transform.position - c, rot = b.transform.rotation,
                scale = b.transform.lossyScale, size = b.size, centre = b.center });
            radius = Mathf.Max(radius, Vector3.ProjectOnPlane(b.bounds.max - c, Vector3.up).magnitude);
        }
        string filter = Environment.GetEnvironmentVariable("ROBOSIM_PROBE_ROBOT");
        var lines = new StringBuilder($"Goal Wrap: '{goal}', {panels.Count} panels, radius {radius:0.00} u\n");
        foreach (GameObject prefab in RoboSimPaths.RobotPrefabs())
        {
            if (!string.IsNullOrEmpty(filter) && !prefab.name.Contains(filter)) continue;
            if (prefab.GetComponentInChildren<RobotMotorController>(true) == null) continue;
            lines.AppendLine($"'{prefab.name}':");
            foreach (float offset in new[] { 0.5f, 1.5f, 2.5f, 3.5f, -1.5f, -2.5f })
                lines.AppendLine($"    offset {offset,4:+0.0;-0.0}  {Drive(prefab, panels, offset)}");
        }
        return lines.ToString().TrimEnd();
    }

    private static string Drive(GameObject prefab, List<Panel> panels, float offset)
    {
        SimulationMode previous = Physics.simulationMode;
        try
        {
            ArticulationBody root = ValidationUtil.SpawnOnBareFloor(prefab, out RobotMotorController motor);
            motor.Initialise();
            Physics.simulationMode = SimulationMode.Script;
            TipOverValidation.StepDriven(motor, 0f, 0f, 100);
            Vector3 fwd = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 start = root.worldCenterOfMass; start.y = 0f;
            Vector3 centre = start + fwd * 30f + right * offset;
            var ring = new GameObject("Goal");
            foreach (Panel p in panels)
            {
                var wall = new GameObject("Wall");
                wall.transform.SetParent(ring.transform);
                wall.transform.SetPositionAndRotation(centre + p.pos, p.rot);
                wall.transform.localScale = p.scale;
                BoxCollider box = wall.AddComponent<BoxCollider>();
                box.size = p.size; box.center = p.centre;
            }
            Physics.SyncTransforms();
            var contacts = new HashSet<Collider>(ring.GetComponentsInChildren<Collider>());

            float impact = 0f, peakYaw = 0f, yaw = 0f, peakSpeed = 0f, t0 = -1f;
            Vector3 last = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up);
            Collider[] hits = new Collider[64];
            for (int i = 0; i < 600; i++)
            {
                TipOverValidation.StepDriven(motor, 1f, 0f, 1);
                float speed = Vector3.ProjectOnPlane(root.linearVelocity, Vector3.up).magnitude;
                Vector3 now = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up);
                float d = Vector3.SignedAngle(last, now, Vector3.up);
                last = now;
                if (t0 < 0f)
                {
                    // First contact: any ring wall overlapping the robot's bounds, slightly inflated.
                    Bounds b = RobotBounds(root);
                    b.Expand(0.1f);
                    int n = Physics.OverlapBoxNonAlloc(b.center, b.extents, hits);
                    for (int k = 0; k < n; k++) if (contacts.Contains(hits[k]) && Touching(hits[k], root)) { t0 = i * ValidationUtil.StepSeconds; impact = speed; break; }
                    continue;
                }
                if (i * ValidationUtil.StepSeconds - t0 > 1.5f) break;
                yaw += d;
                peakYaw = Mathf.Max(peakYaw, Mathf.Abs(d) / ValidationUtil.StepSeconds);
                peakSpeed = Mathf.Max(peakSpeed, speed);
            }
            if (t0 < 0f) return "missed";
            return $"impact {impact,5:0.0} u/s  peak {peakSpeed,5:0.0} u/s  yaw {Mathf.Abs(yaw),4:0} deg in 1.5 s  peak rate {peakYaw,4:0} deg/s";
        }
        finally { Physics.simulationMode = previous; }
    }

    private static Bounds RobotBounds(ArticulationBody root)
    {
        Collider[] cs = root.GetComponentsInChildren<Collider>();
        Bounds b = cs[0].bounds;
        foreach (Collider c in cs) b.Encapsulate(c.bounds);
        return b;
    }

    // A wall counts as touched when it is within 0.05 u of any robot collider.
    private static bool Touching(Collider wall, ArticulationBody root)
    {
        foreach (Collider c in root.GetComponentsInChildren<Collider>())
            if (c.enabled && Physics.ComputePenetration(wall, wall.transform.position, wall.transform.rotation,
                    c, c.transform.position, c.transform.rotation, out _, out _)) return true;
            else if (c.enabled && (c.ClosestPoint(wall.bounds.center) - wall.ClosestPoint(c.bounds.center)).magnitude < 0.05f) return true;
        return false;
    }
}
