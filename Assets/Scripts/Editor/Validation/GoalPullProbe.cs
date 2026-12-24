using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using static PhysicalScoringProbe;

// What the goals' pull (GoalStack.StepPull, Connor 12-13: "pieces that are close enough are still scored instead of
// needing to be perfect") changes: the same drops onto one of SampleScene's neutral goals with the pull OFF and ON,
// a cup let go 0.2 s after the pin it lands on (how v3 lets go of a match-load stack), and a stack knocked by a box.
// A probe: it asserts nothing and is not in validate-all. Writes Logs/GoalPullProbe.txt.
//
//   Unity -batchmode -quit -projectPath . -executeMethod GoalPullProbe.RunBatchProbe
public static class GoalPullProbe
{
    public static void RunBatchProbe() => ValidationUtil.RunBatch("Goal Pull Probe", Run);
    public static void RunBatchSweep() => ValidationUtil.RunBatch("Goal Pull Sweep", Sweep);

    // The pull off and on over a spread: lowered held rigid onto the rim within AiScore's line-up and let go (claim 4),
    // turned about its axis and both ways up; and dropped from 1.5 up, 0.15-0.3 off the axis. A pin perched on a rim
    // is a coin toss that tiny differences decide, so only a spread compares. Writes Logs/GoalPullSweep.txt.
    private static string Sweep()
    {
        var sb = new StringBuilder("Goal Pull Sweep: PASSED\n");
        SimulationMode previous = Physics.simulationMode;
        try
        {
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
            Physics.simulationMode = SimulationMode.Script;
            World w = Setup(AsSaved);
            for (int i = 0; i < 150; i++) Step();
            GoalStack goal = w.goal;
            Rigidbody p0 = w.pins[0], p1 = w.pins[1], p2 = w.pins[2], pd = w.pins[3];
            Rigidbody c0 = w.cups[0], c1 = w.cups[1], cd = w.cups[2];
            float pocketTop = MaxUp(w.pocket, w.up);
            PullOff = true;
            Rest pinA = LowerAndPark(w, pd, false, 0f, pocketTop), pinB = LowerAndPark(w, pd, true, 0f, pocketTop);
            Lower(w, p0, false, 0f, pocketTop);
            Snap[] t2 = Take(p0);
            float pinTop = MaxUp(Solid(p0), w.up);
            Rest cupA = LowerAndPark(w, cd, false, 0f, pinTop); Restore(w, t2);
            Rest cupB = LowerAndPark(w, cd, true, 0f, pinTop); Restore(w, t2);
            Lower(w, c0, false, 0f, pinTop);
            Snap[] t3 = Take(p0, c0);
            float cupTop = MaxUp(Solid(c0), w.up);
            Rest pinInCupA = LowerAndPark(w, pd, false, 0f, cupTop); Restore(w, t3);
            Rest pinInCupB = LowerAndPark(w, pd, true, 0f, cupTop); Restore(w, t3);
            ParkAll(w);
            Restore(w, t3);
            Lower(w, p1, false, 0f, MaxUp(Solid(c0), w.up));
            Lower(w, c1, false, 0f, MaxUp(Solid(p1), w.up));
            Lower(w, p2, false, 0f, MaxUp(Solid(c1), w.up));
            Rigidbody[] stack = { p0, c0, p1, c1, p2 };
            Snap[] t5 = Take(stack);
            var cases = new (string what, Rigidbody piece, Snap[] under, float seatA, float seatB, float onTop)[]
            {
                ("pin/pocket", pd, new Snap[0], pinA.height, pinB.height, pocketTop),
                ("cup/pin", cd, t2, cupA.height, cupB.height, pinTop),
                ("pin/cup", pd, t3, pinInCupA.height, pinInCupB.height, cupTop),
            };
            var variants = new (string name, bool off)[] { ("no pull", true), ("the pull", false) };
            sb.AppendLine("Rims (claim 4): rows = 0.03 / 0.06 / 0.09 / 0.12 off; each = turned 3.75 / 11.25 / 18.75 / 26.25, right way up then over.");
            sb.AppendLine("Close drops from 1.5 up: rows = 0.15 / 0.2 / 0.25 / 0.3 off; each = tilt 0 A B, tilt 20 A B.");
            foreach (var v in variants)
            {
                PullOff = v.off;
                sb.AppendLine($"=== {v.name} ===");
                int total = 0, ok = 0;
                foreach (var c in cases)
                {
                    var line = new StringBuilder($"  rims {c.what,-10}");
                    var bad = new StringBuilder();
                    int caseOk = 0, caseN = 0;
                    foreach (float aside in new[] { 0.03f, 0.06f, 0.09f, 0.12f })
                    {
                        line.Append(' ');
                        foreach (bool flipped in new[] { false, true })
                            foreach (float roll in new[] { 3.75f, 11.25f, 18.75f, 26.25f })
                            {
                                Drop d = LowerThenRelease(w, c.piece, c.under, flipped ? c.seatB : c.seatA, c.onTop, aside, false, out _, flipped, roll);
                                bool good = goal.IsSeated(c.piece) && d.depth <= ClipDepth;
                                line.Append(good ? "+" : d.code);
                                caseN++;
                                if (good) caseOk++;
                                else bad.Append($" {aside:0.00}/{roll}{(flipped ? "B" : "A")} ({d.depth:0.000} in, {d.err:+0.000;-0.000}, " +
                                                $"{d.ax:0.000} off, counted {goal.IsSeated(c.piece)})");
                            }
                    }
                    total += caseN;
                    ok += caseOk;
                    sb.AppendLine($"{line}  {caseOk}/{caseN}");
                    if (bad.Length > 0) sb.AppendLine($"    not:{bad}");
                    bad.Clear();
                }
                sb.AppendLine($"  rims counted {ok}/{total}");
                int dn = 0, dok = 0, dclip = 0;
                foreach (var c in cases)
                {
                    var line = new StringBuilder($"  drops {c.what,-10}");
                    foreach (float aside in new[] { 0.15f, 0.2f, 0.25f, 0.3f })
                    {
                        line.Append(' ');
                        foreach (float tilt in Tilts)
                            foreach (bool flipped in new[] { false, true })
                            {
                                Drop d = DropOne(w, c.piece, c.under, flipped ? c.seatB : c.seatA, flipped, 1.5f, aside, tilt);
                                bool seated = goal.IsSeated(c.piece);
                                line.Append(seated ? "+" : d.code);
                                dn++;
                                if (seated) dok++;
                                if (d.code == "X") dclip++;
                            }
                    }
                    sb.AppendLine(line.ToString());
                }
                sb.AppendLine($"  close drops counted {dok}/{dn}, clipped {dclip}");
                int fn = 0, fclip = 0, fcentred = 0, fcentredOk = 0;
                var fl = new StringBuilder("  claim-5 drops clipped:");
                foreach (var c in cases)
                    foreach (float height in new[] { 1.0f, 3.2f })
                        foreach (float aside in new[] { 0f, 0.05f, 0.1f, 0.15f, 0.2f })
                            foreach (float tilt in new[] { 0f, 10f })
                                foreach (bool flipped in new[] { false, true })
                                {
                                    Drop d = DropOne(w, c.piece, c.under, flipped ? c.seatB : c.seatA, flipped, height, aside, tilt);
                                    fn++;
                                    if (d.code == "X") { fclip++; fl.Append($" {c.what} {height}/{aside}/{tilt}{(flipped ? "B" : "A")} ({d.depth:0.000}, {d.err:+0.00;-0.00})"); }
                                    if (aside == 0f && tilt == 0f) { fcentred++; if (goal.IsSeated(c.piece)) fcentredOk++; }
                                }
                sb.AppendLine($"{fl}  = {fclip}/{fn}; centred upright counted {fcentredOk}/{fcentred}");
            }
        }
        finally
        {
            PullOff = false;
            Physics.simulationMode = previous;
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        }
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/GoalPullSweep.txt", sb.ToString());
        return sb.ToString().TrimEnd();
    }

    private static readonly float[] Heights = { 0.5f, 1.5f, 3.2f };
    private static readonly float[] Offs = { 0.1f, 0.2f, 0.3f, 0.4f };
    private static readonly float[] Tilts = { 0f, 20f };

    private static string Run()
    {
        var sb = new StringBuilder("Goal Pull Probe: PASSED\n");
        SimulationMode previous = Physics.simulationMode;
        try
        {
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
            Physics.simulationMode = SimulationMode.Script;
            World w = Setup(AsSaved);
            for (int i = 0; i < 150; i++) Step();
            GoalStack goal = w.goal;
            Rigidbody p0 = w.pins[0], p1 = w.pins[1], p2 = w.pins[2], pd = w.pins[3];
            Rigidbody c0 = w.cups[0], c1 = w.cups[1], cd = w.cups[2];
            float pocketTop = MaxUp(w.pocket, w.up);

            PullOff = true;
            Rest pinA = LowerAndPark(w, pd, false, 0f, pocketTop), pinB = LowerAndPark(w, pd, true, 0f, pocketTop);
            Rest base1 = Lower(w, p0, false, 0f, pocketTop);
            Snap[] t2 = Take(p0);
            float pinTop = MaxUp(Solid(p0), w.up);
            Rest cupA = LowerAndPark(w, cd, false, 0f, pinTop); Restore(w, t2);
            Rest cupB = LowerAndPark(w, cd, true, 0f, pinTop); Restore(w, t2);
            Rest base2 = Lower(w, c0, false, 0f, pinTop);
            Snap[] t3 = Take(p0, c0);
            float cupTop = MaxUp(Solid(c0), w.up);
            Rest pinInCupA = LowerAndPark(w, pd, false, 0f, cupTop); Restore(w, t3);
            Rest pinInCupB = LowerAndPark(w, pd, true, 0f, cupTop); Restore(w, t3);
            ParkAll(w);
            Restore(w, t3);
            Lower(w, p1, false, 0f, MaxUp(Solid(c0), w.up));
            Lower(w, c1, false, 0f, MaxUp(Solid(p1), w.up));
            Lower(w, p2, false, 0f, MaxUp(Solid(c1), w.up));
            Rigidbody[] stack = { p0, c0, p1, c1, p2 };
            Snap[] t5 = Take(stack);
            sb.AppendLine($"goal {w.goalName}; seats: pin {pinA.height:0.000}/{pinB.height:0.000}, cup on it {cupA.height:0.000}/{cupB.height:0.000}, " +
                          $"pin in that {pinInCupA.height:0.000}/{pinInCupB.height:0.000}");
            sb.AppendLine("Drops: S seated, C on the goal not in place, M off it, X clipped; + = the goal counts it. " +
                          "Columns: tilt 0 A, tilt 0 B, tilt 20 A, tilt 20 B.");

            var cases = new (string what, Rigidbody piece, Snap[] under, float seatA, float seatB)[]
            {
                ("pin into the empty pocket", pd, new Snap[0], pinA.height, pinB.height),
                ("cup onto a seated pin", cd, t2, cupA.height, cupB.height),
                ("pin into a cup on a pin", pd, t3, pinInCupA.height, pinInCupB.height),
            };
            foreach (bool off in new[] { true, false })
            {
                PullOff = off;
                int counted = 0, drops = 0, clipped = 0;
                sb.AppendLine($"=== pull {(off ? "OFF" : "ON")} ===");
                foreach (var c in cases)
                {
                    sb.AppendLine($"  {c.what}:");
                    foreach (float height in Heights)
                        foreach (float aside in Offs)
                        {
                            var line = new StringBuilder($"    {height:0.0} up, {aside:0.0} off:  ");
                            foreach (float tilt in Tilts)
                                foreach (bool flipped in new[] { false, true })
                                {
                                    Drop d = DropOne(w, c.piece, c.under, flipped ? c.seatB : c.seatA, flipped, height, aside, tilt);
                                    bool seated = goal.IsSeated(c.piece);
                                    line.Append($"{d.code}{(seated ? "+" : " ")}{(d.knocked ? "*" : " ")} ");
                                    drops++;
                                    if (seated) counted++;
                                    if (d.code == "X") clipped++;
                                }
                            sb.AppendLine(line.ToString().TrimEnd());
                        }
                }
                sb.AppendLine($"  counted {counted} of {drops}, clipped {clipped}");

                // A cup let go 0.2 s after the pin it is to land on, the two falling as v3 lets go of a stack.
                foreach (float aside in new[] { 0f, 0.1f, 0.2f })
                {
                    ParkAll(w);
                    Unpark(w, pd);
                    Unpark(w, cd);
                    Pose(w, pd, false, 0f, 0f, w.anchor.position + w.up * (pinA.height + 0.6f) + w.side * aside);
                    Pose(w, cd, false, 0f, 0f, w.anchor.position + w.up * (pinA.height + GoalStack.Nested + 1.4f) + w.side * aside);
                    cd.isKinematic = true;
                    for (int i = 0; i < 20; i++) Step();
                    cd.isKinematic = false;
                    RunUntilQuiet(Active(w), 400, out bool still, null);
                    sb.AppendLine($"  pin then cup 0.2 s later, {aside:0.0} off: pin {(goal.IsSeated(pd) ? "counted" : "NOT")}, cup " +
                                  $"{(goal.IsSeated(cd) ? "counted" : "NOT")} ({goal.DescribeStack()}){(still ? "" : ", still moving")}");
                }

                string bump3 = Bump(w, stack, t5, 3f, out double ms, out int in3);
                string bump9 = Bump(w, stack, t5, 9f, out _, out int in9);
                sb.AppendLine($"  {bump3}");
                sb.AppendLine($"  {bump9}");
            }
        }
        finally
        {
            PullOff = false;
            Physics.simulationMode = previous;
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        }
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/GoalPullProbe.txt", sb.ToString());
        return sb.ToString().TrimEnd();
    }
}
