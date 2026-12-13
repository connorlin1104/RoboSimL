using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

// What an AI robot is doing and why, in the Inspector while playing: the newest lines of each task's Log
// (AiChooser, AiGoalTask, AiToggleTask, AiLoadTask, AiBlockTask), newest first, under its state.
//
// Connor 12-12: the Block AI stood still and nothing said why. Every task wrote its reasons down ("waiting:
// ... has nothing worth anything to it on any goal") and every Add Test AI Robot message said "select the AI
// robot to see why", but nothing showed them. Now the AI Robot Spawner's Inspector shows every task on the
// robot it spawned that has said something, and each task's own Inspector shows its own.
//
// Editor only, and it only reads: nothing here changes what a robot does.
internal static class AiLogView
{
    private const int Lines = 12;
    private static GUIStyle style;

    public static void Draw(string title, string state, IReadOnlyList<string> log)
    {
        if (log == null || log.Count == 0) return;
        if (style == null) style = new GUIStyle(EditorStyles.helpBox) { wordWrap = true, richText = false, fontSize = 11 };
        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField($"{title}: {state}", EditorStyles.boldLabel);
        var text = new StringBuilder();
        for (int i = log.Count - 1; i >= 0 && i >= log.Count - Lines; i--) text.AppendLine(log[i]);
        EditorGUILayout.SelectableLabel(text.ToString().TrimEnd(), style, GUILayout.MinHeight(style.CalcHeight(
            new GUIContent(text.ToString()), EditorGUIUtility.currentViewWidth - 40f)));
    }

    // Every task on `robot` that has said something.
    public static void DrawRobot(GameObject robot)
    {
        if (robot == null) return;
        AiChooser chooser = robot.GetComponent<AiChooser>();
        if (chooser != null) Draw("Whole match (AiChooser)", chooser.State.ToString(), chooser.Log);
        AiBlockTask block = robot.GetComponent<AiBlockTask>();
        if (block != null) Draw("Block (AiBlockTask)", block.State.ToString(), block.Log);
        AiGoalTask goal = robot.GetComponent<AiGoalTask>();
        if (goal != null) Draw("Goals (AiGoalTask)", goal.State.ToString(), goal.Log);
        AiToggleTask toggles = robot.GetComponent<AiToggleTask>();
        if (toggles != null) Draw("Toggles (AiToggleTask)", toggles.State.ToString(), toggles.Log);
        AiLoadTask loads = robot.GetComponent<AiLoadTask>();
        if (loads != null) Draw("Match loads (AiLoadTask)", loads.State.ToString(), loads.Log);
    }
}

// The default Inspector, and while playing the log under it, kept up to date.
internal abstract class AiLogInspector : Editor
{
    public override bool RequiresConstantRepaint() => Application.isPlaying;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        if (Application.isPlaying) DrawLog();
    }

    protected abstract void DrawLog();
}

[CustomEditor(typeof(AiRobotSpawner))]
internal sealed class AiRobotSpawnerInspector : AiLogInspector
{
    protected override void DrawLog()
    {
        GameObject robot = ((AiRobotSpawner)target).SpawnedRobot;
        if (robot == null) return;
        EditorGUILayout.Space(8f);
        EditorGUILayout.LabelField("What the AI robot is doing, newest first", EditorStyles.miniBoldLabel);
        AiLogView.DrawRobot(robot);
    }
}

[CustomEditor(typeof(AiBlockTask))]
internal sealed class AiBlockTaskInspector : AiLogInspector
{
    protected override void DrawLog() { var t = (AiBlockTask)target; AiLogView.Draw("What it is doing", t.State.ToString(), t.Log); }
}

[CustomEditor(typeof(AiGoalTask))]
internal sealed class AiGoalTaskInspector : AiLogInspector
{
    protected override void DrawLog() { var t = (AiGoalTask)target; AiLogView.Draw("What it is doing", t.State.ToString(), t.Log); }
}

[CustomEditor(typeof(AiToggleTask))]
internal sealed class AiToggleTaskInspector : AiLogInspector
{
    protected override void DrawLog() { var t = (AiToggleTask)target; AiLogView.Draw("What it is doing", t.State.ToString(), t.Log); }
}

[CustomEditor(typeof(AiLoadTask))]
internal sealed class AiLoadTaskInspector : AiLogInspector
{
    protected override void DrawLog() { var t = (AiLoadTask)target; AiLogView.Draw("What it is doing", t.State.ToString(), t.Log); }
}

[CustomEditor(typeof(AiChooser))]
internal sealed class AiChooserInspector : AiLogInspector
{
    protected override void DrawLog() { var t = (AiChooser)target; AiLogView.Draw("What it is doing", t.State.ToString(), t.Log); }
}
