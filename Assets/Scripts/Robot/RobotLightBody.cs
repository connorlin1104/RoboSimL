using System;
using UnityEngine;

// The light body an AI robot wears: the same robot to look at, much cheaper to draw. The player's never wears one.
//
// WHY. A v3 is 769 meshes and 2.36 million triangles. Three more of them took a frame from 18 ms to 43 ms to draw
// (RobotCostProbe, Mac, the phone's quality level; Docs/Autonomous-Opponents.md, Performance). An AI robot is seen
// from across the field, so it is drawn with one mesh for each moving part and material, reduced as far as it still
// looks the same at the home screen's size, without screws and spacers.
//
// Only what is DRAWN changes. The robot's own meshes are switched off, not taken away, and its links, colliders,
// masses and scripts are not touched, so it drives and collides exactly as the player's does.
//
// Baked from the robot prefab by Tools > RoboSim > AI > Build AI Robot Body (BuildAiRobotBody), and named by the
// robot's entry in the RobotModelCatalog. Binary on disk: as text its meshes are twice the size.
[PreferBinarySerialization]
public sealed class RobotLightBody : ScriptableObject
{
    public const string PartName = "Light Body";
    public const int RobotItself = -1;

    [Serializable]
    public struct Part
    {
        public int link;            // which ArticulationBody it rides, by its place among the robot's, or RobotItself
        public string linkName;
        public Mesh mesh;           // in the link's own space
        public Material material;
    }

    public string source;           // the robot it was baked from (BuildAiRobotBody.SourceStamp)
    public int links;               // how many ArticulationBodies that robot has
    public Part[] parts = Array.Empty<Part>();

    // Dresses `robot` in this body. Everything is checked first: when the body does not fit (the robot was rebuilt
    // since the bake) the robot keeps its own, and `why` says so. Call before the robot wakes (AiRobot.Spawn).
    public bool PutOn(GameObject robot, out string why)
    {
        ArticulationBody[] bodies = robot.GetComponentsInChildren<ArticulationBody>(true);
        why = null;
        if (parts.Length == 0) why = "it is empty";
        else if (bodies.Length != links) why = $"it was made for a robot with {links} links, this one has {bodies.Length}";
        foreach (Part part in parts)
        {
            if (why != null) break;
            if (part.mesh == null || part.material == null) why = $"its part on '{part.linkName}' has no mesh or material";
            else if (part.link == RobotItself) continue;
            else if (part.link < 0 || part.link >= bodies.Length) why = $"it has no link {part.link}";
            // The root link carries the robot's own name, which changes with who spawns it.
            else if (bodies[part.link].transform != robot.transform && bodies[part.link].name != part.linkName)
                why = $"the robot's link {part.link} is not '{part.linkName}'";
        }
        if (why != null) return false;

        foreach (Renderer own in robot.GetComponentsInChildren<Renderer>(true)) own.enabled = false;
        foreach (Part part in parts)
        {
            Transform link = part.link == RobotItself ? robot.transform : bodies[part.link].transform;
            var made = new GameObject(PartName, typeof(MeshFilter), typeof(MeshRenderer)) { layer = link.gameObject.layer };
            made.transform.SetParent(link, false);
            made.GetComponent<MeshFilter>().sharedMesh = part.mesh;
            made.GetComponent<MeshRenderer>().sharedMaterial = part.material;
        }
        return true;
    }
}
