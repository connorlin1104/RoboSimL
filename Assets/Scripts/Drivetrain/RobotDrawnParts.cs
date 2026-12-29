using System.Collections.Generic;
using UnityEngine;

// What a robot is DRAWN with, apart from what the physics owns, so the drawn robot can be leaned for one picture
// (RobotMotorController.PoseForRender) without touching a link or a collider.
//
// WHY. The lean used to be written to the chassis's own transform and put back before the next physics step. Putting
// it back was not enough: Unity hands every ArticulationBody below a moved transform back to PhysX, and each time
// leaves the joints a little off, for good. After 90 s of driving, 654V_v2's wheel mounts, toggles and roller bars
// were 0.2 to 0.46 units off their joints and still going (Connor 12-27: "the CAD isn't keeping a rigid shape").
// Moving the chassis and putting it straight back did it too. So: never write the transform of anything with an
// ArticulationBody or a Collider at it or below it, not even for a moment.
//
// A mesh that sits on such an object is drawn by a child made here instead, and its own renderer is switched off.
public sealed class RobotDrawnParts
{
    public const string DrawnName = "Drawn";

    private readonly List<Transform> parts = new List<Transform>();
    private Vector3[] restPosition;
    private Quaternion[] restRotation;
    private bool moved;

    public IReadOnlyList<Transform> Parts => parts;

    public RobotDrawnParts(Transform robot)
    {
        var solid = new HashSet<Transform>();
        foreach (Collider c in robot.GetComponentsInChildren<Collider>(true)) AddWithParents(solid, c.transform, robot);
        foreach (ArticulationBody b in robot.GetComponentsInChildren<ArticulationBody>(true)) AddWithParents(solid, b.transform, robot);
        solid.Add(robot);

        var taken = new HashSet<Transform>();
        foreach (Renderer r in robot.GetComponentsInChildren<Renderer>(true))
        {
            if (!r.enabled) continue;   // an AI robot's own meshes, under its light body
            Transform t = r.transform;
            if (solid.Contains(t)) t = DrawnByAChild(r);
            else while (!solid.Contains(t.parent)) t = t.parent;
            if (t != null && taken.Add(t)) parts.Add(t);
        }
        restPosition = new Vector3[parts.Count];
        restRotation = new Quaternion[parts.Count];
    }

    private static void AddWithParents(HashSet<Transform> set, Transform t, Transform top)
    {
        for (; t != null && t != top && set.Add(t); t = t.parent) { }
    }

    private static Transform DrawnByAChild(Renderer own)
    {
        if (!(own is MeshRenderer) || !own.TryGetComponent(out MeshFilter filter)) return null;   // left where it is: it does not lean
        var made = new GameObject(DrawnName, typeof(MeshFilter), typeof(MeshRenderer)) { layer = own.gameObject.layer };
        made.transform.SetParent(own.transform, false);
        made.GetComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
        var drawn = made.GetComponent<MeshRenderer>();
        drawn.sharedMaterials = own.sharedMaterials;
        drawn.shadowCastingMode = own.shadowCastingMode;
        drawn.receiveShadows = own.receiveShadows;
        drawn.lightProbeUsage = own.lightProbeUsage;
        drawn.reflectionProbeUsage = own.reflectionProbeUsage;
        drawn.renderingLayerMask = own.renderingLayerMask;
        own.enabled = false;
        return made.transform;
    }

    // Draws the robot as if its body stood at `toPosition`, `toRotation` instead of `position`, `rotation`.
    public void Move(Vector3 position, Quaternion rotation, Vector3 toPosition, Quaternion toRotation)
    {
        PutBack();
        Quaternion turn = toRotation * Quaternion.Inverse(rotation);
        for (int i = 0; i < parts.Count; i++)
        {
            Transform t = parts[i];
            if (t == null) continue;
            t.GetLocalPositionAndRotation(out restPosition[i], out restRotation[i]);
            t.GetPositionAndRotation(out Vector3 p, out Quaternion r);
            t.SetPositionAndRotation(toPosition + turn * (p - position), turn * r);
        }
        moved = true;
    }

    // Every part back exactly where Move found it. Safe to call at any time.
    public void PutBack()
    {
        if (!moved) return;
        moved = false;
        for (int i = 0; i < parts.Count; i++)
            if (parts[i] != null) parts[i].SetLocalPositionAndRotation(restPosition[i], restRotation[i]);
    }
}
