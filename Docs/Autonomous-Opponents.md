# RoboSimL — Autonomous Robots: Complete Plan

Planned 2026-10-26. Line numbers are from that date — check them against the code before relying on them.

## Goal
- A match is 4 robots: 1 human + 3 AI.
  - AI ally: on the human's alliance, works around the human.
  - 2 AI opponents: work as a pair; how well they coordinate is a user knob.
- AI robots are 654V_v3 only for now (the one meta robot).
- The autonomous period is deferred — handled later as its own scripted routine.

## Where we are (2026-12-12)
- **Slice 3 started: one AI v3 plays a whole match for points.** Plan: `~/.claude/plans/slice3-task-controllers.md`.
  - Order (Connor, 12-09): goal task, Toggle, matchload, block, then a chooser for one robot.
  - Rules for the AI (Connor, 12-09): it never scores on the OTHER alliance's alliance goal (SG9). Holding 2 pieces is fine (SG6).
  - ✅ 3a measured (`AiPieceProbe`, no game change). See "Slice 3a: what the goal task plans with" in BUILT.
  - ✅ 3b built: `AiGoalValue`, what one more piece on a goal is worth to the AI. See "Slice 3b" in BUILT.
  - ✅ 3c built (12-10, not yet driven by Connor): `AiGoalTask`, the AI chooses a piece and a goal, picks it up, scores it, and tries again. See "Slice 3c" in BUILT.
    - To watch it: Tools > RoboSim > AI > Add Test AI Robot (On Its Own). Do not save the scene.
  - ✅ 3d built (12-10, not yet driven by Connor): `AiToggleTask`, the AI strikes a Toggle with its nose until it shows its colour. See "Slice 3d" in BUILT.
    - To watch it: Tools > RoboSim > AI > Add Test AI Robot (Toggles). Do not save the scene.
  - ✅ 3e built (12-10, not yet driven by Connor): `AiLoadTask`, the AI takes match loads from its alliance's loader to the goals. See "Slice 3e" in BUILT.
    - To watch it: Tools > RoboSim > AI > Add Test AI Robot (Match Loads). It makes the AI red (the lite field's one loader is red). Do not save the scene.
    - The loader's gate now rises for ANY robot on its tape, an AI one too. The player's Match Load button still answers only to the player's robot.
  - ✅ 3f built (12-11, not yet driven by Connor): `AiBlockTask`, the AI stands between an opponent carrying a piece and the goal it is heading for, and keeps the rules on Holding and protected zones. See "Slice 3f" in BUILT.
    - The Blocks menu item now starts "following on purpose" (below), not this. A whole match (3g) still blocks this way.
    - 12-12, Connor: "doesn't seem to be blocking me or even moving". On the stock field it never could: both lite neutral goals start with a yellow pin, and it priced only the first piece the opponent carried (a pin on a pin, or a cup on a yellow pin nobody owns, is 0). It now prices the whole load (see "Slice 3f").
    - The rules come from the PUBLIC manual v1.1 (Connor's copy is v2.1). Two readings, what counts as Pinning and that the Holding count runs until a tile apart (see "Slice 3f"): Connor 12-12, "deal with pinning and holding later".
  - ✅ 3g built (12-12, not yet driven by Connor): `AiChooser`, one AI robot plays a whole match: it asks the four tasks what each is worth a second, runs the best, and parks in the Midfield at the end when that pays more. See "Slice 3g" in BUILT.
    - To watch it: Tools > RoboSim > AI > Add Test AI Robot (Whole Match). It makes the AI blue. Start the Match Timer to see it park at the end. Do not save the scene.
  - ✅ Pinning on purpose (12-12, a test mode Connor asked for, to record it): the AI pushes your robot against the nearest wall, holds it 1.3 s, backs a tile off, waits 5 s and comes again. See "Pinning on purpose" in BUILT.
    - To record it: Tools > RoboSim > AI > Add Test AI Robot (Pins You). Pin Seconds is on the spawner. Do not save the scene.
  - ✅ Following on purpose (12-12, a test mode Connor asked for: "make it constant so that once it starts it always pushes against me and just follows me around"): the AI follows your robot everywhere, carrying or not, and pushes you away from the goal you are heading for, all the time. See "Following on purpose" in BUILT.
    - To try it: open SampleScene (or LiteScene), Tools > RoboSim > AI > Add Test AI Robot (Blocks), Play. Do not save the scene.
    - It lets go only for the rules: pinned against anything fixed (it backs a tile off after 1 s), your Load Zone, your own alliance goal. Then it follows a tile off.
  - ✅ A 2v2 test match (12-13, Connor: "a 2v2 match, with 3 ai bots"): a red AI teammate and two blue AI opponents, all three playing a whole match (3g). Not yet driven by Connor.
    - To try it: open SampleScene, Tools > RoboSim > AI > Add Test AI Robots (2v2), Play. Select one spawner in the Hierarchy to see its reasons. Do not save the scene.
    - Where they start (`AddTestAiRobot.AddTwoVsTwo`): the teammate 10 along red's wall from you; the blue two are those two spots turned half a turn about the middle. A blocked spot moves to the nearest clear one, up to 12 away, and keeps partners at least 8 apart.
    - Checks: `AiTwoVsTwoSessionValidation.RunBatchValidate` (where they start, both fields: 44 checks) and `.RunBatch` (a Play session on the full field, the four for 90 s, with preloads: 9 claims). Both pass; both are in `Tools/validate-all.sh`.
    - Known, and NOT from the preload: in 90 s the three AI robots strike a Toggle about once between them (with preloads 1 strike and 1 score; without, 0 and 0). Four robots crowd the Toggles; nothing shares the work yet (slice 5), and no AI robot steers round another (1e).
  - ✅ Every robot starts holding a match load (12-13, Connor: "all bots start with a matchload of their alliance color / yellow ... inside the intake for now, with yellow facing away from the intake"). `MatchPreload`.
    - Its alliance's pin alone, in its floor intake (the lowest `IntakePull`), lying along the slots, yellow end away from the mouth. The player's robot and every AI robot.
    - On v3 that lands it yellow UP when scored, its alliance half hidden in the goal. So it is worth 10 only on a goal whose Toggle shows your colour, and 0 at the start: the AI turns a Toggle first and scores the pin once it pays. Flipping it (alliance colour up, 5 points anywhere) is one line in `MatchPreload.Give`.
    - A robot with no `IntakePull` (a claw robot) starts with nothing for now.
    - `MatchPreloadSettings.On` (no menu yet) switches it off. The older Play sessions start empty: `HeadlessPlaySession.Begin(name, preload: false)` is the default, and the setting is put back after.
  - ✅ The AI grabs field stacks (12-13, Connor: "irl its better to grab a stack"). Not yet driven by Connor.
    - A standing cup with a pin in it (16 on the full field at the start) is ONE choice for the goal task, fetched by the cup. Priced as both pieces: the pin lands first, turned over, then the cup, turned over.
    - `IntakePull`: a piece riding in place on the one it catches comes in with it, in the same step (`GoalStack.RidesOn`: in its place, moving with it within 3 u/s). This applies to every robot's intake, the player's too: drive a v3 into a stack and both come in.
      - Why: the robot tips the stack as it rolls on. At the catch the pin sat 0.01 from its place but moved at 5 u/s, so "at rest" missed it.
    - `AiScore`: holding two, it lets go ONE AT A TIME, as a driver does. The lift stays still, the bottom piece goes, the next is lowered to its place on it, then let go.
      - Why: v3 holds pieces 1.5 apart, a cup nests 0.835 above a pin, and IntakePull waits 0.2 s between drops. With the lift rising, the cup left 1.0 above its place and wedged on the pin's tip, leaning 30, for good.
    - Measured (`AiPieceProbe.RunBatchStacks`): a stack each way up (cup opaque up/down, pin yellow up/down), 4 in all. Each came in whole in one pickup, and each scored both pieces.
    - Checks:
      - `AiGoalTaskValidation`: a field stack lands as read, and its cup counts (45 checks).
      - `AiGoalTaskSessionValidation`, new last part (or `.RunBatchStack` alone): it chooses the stack, takes the pin in the same step as the cup, and one trip puts both in place, counted.
      - Mutants, all 7 killed. Edit mode: the cup not priced, the stack not landed as read. Session: no ride-along capture, stacks not seen, the bottom piece predicted, the stack not turned over, and the old let-go (lift rising, cup from its slot).
      - `AiScoreSessionValidation` 50/50, `AiPickupSessionValidation` 36/36, `AiPlaySessionValidation` 23/23 re-run on it.
    - Knock-on: the lite field's Cup1 has a pin in it, and both now come in together.
      - AiScore's and AiPickup's sessions fetch Cup1 to score or carry a lone cup, so they take its pin out of play first (the test arranging the field).
      - So does `AiDriveSessionValidation.RunBatchStuck` before its pickup and score that stick. Without that, the pin would land first on the central goal's pin, and the score was refused (NoGoal) before it could stick. The full suite caught it (1 of 15).
      - Add Test AI Robot gives the robot a goal for what lands FIRST. For a cup with a pin in it, that is the pin, so an empty goal. Before, it picked a goal topped with a pin, where the pin cannot go, and the score was refused. `AiNavigationValidation` (478) checks the new rule; the old rule fails it.
  - Full suite on batch 2 (12-13, uncommitted): 69 passed, 9 failed, out of 78 entries.
    - 8 of the 9 are the known reds. RobotPhysics turned 1.0° this time (0.1° before), still far below its 15°. TipOver failed v3's roll-travel check (2.3 against 2, first seen 11-16) where it usually fails the 0.43 g one. Both run edit-mode physics only, where none of batch 2's code runs.
    - It ran in parts: Claude Code stopped the first for low memory after 34 entries. The rest ran by name in five batches.
    - The suite caught `AiDriveSessionValidation.RunBatchStuck` (Cup1's pin, above). Fixed, 15/15.
    - **New red: `AiBlockTaskSessionValidation`**, "with it between, the attacker never got to lower its pin". It fails every run on this code. Green twice that morning, before batch 2.
      - The gentle pull touched the attacker's pin for 0.13 s as it dropped into the north goal in the unblocked practice score, 25 s before the block part. That small change sends the run down another path.
      - In that path, the blocker takes 14.9 s to get between (3.5 s before). It pushes the attacker back until the attacker's tail is on the south wall. The attacker starts 3.1 from that wall. The hold count (GG17) starts, the blocker backs off a tile and keeps hands off for 5 s, and the attacker scores. Before, the attacker's stuck watchdog gave up first.
      - With the pull switched off, the block claim passed (between in 3.4 s), but the run failed a later claim: the attacker read as heading for its own goal before the shove. So the session is sensitive to small changes at the start.
      - Connor's call: start the attacker away from the wall so the block part tests getting between, not the wall rule; or look at the 5 s hands-off (part of the pinning readings he deferred 12-12); or leave it red.
  - ✅ What the AI is thinking, in the Inspector (12-12): keep the AI Robot Spawner selected while playing. It lists each task's newest lines (why it waits, what it chose). Each task's own Inspector on the AI robot shows its own.
  - ✅ Full suite at the end of slice 3 (12-12, on `e7a2a84`): 67 passed, 8 failed, and the 8 are the known reds with the same text (GoalEntrapment, MeshRobot, ModelStore 13/50, MovingTurn 1/4, PaintedTape 92, RobotPhysics turn 0.1°, TipOver v3 0.43 g, WheelTyre v1 RS1). All 13 Play sessions green, the chooser (19) and the pin session (8) included.
    - It ran in two parts: Claude Code stopped the first for low memory after 45 checks, and the other 30 ran by name.
  - Next: Connor drives following on purpose on the full field, then 3c-3g.
- **Goals are physical now: the magnets are gone** (12-05 to 12-08, on `main`). See "Physical scoring" in BUILT.
  - A piece scores where its own colliders put it. `GoalStack` only reads the stack; it never moves a piece.
  - `AiScore` scores as a real v3 does: it lowers the held piece INTO the goal, then outtakes while the lift rises.
  - Connor drove it after `b98d7c9` (12-09): "it works". Full suite on it: only the 8 known reds.
  - ✅ A gentle pull back in (12-13, Connor: "add that back just a little bit so that pieces that are close enough are still scored"). `GoalStack.StepPull`. Not yet driven by Connor.
    - Nothing like the old magnets: collisions stay on, nothing is held or muted, a piece in its place is never touched, so a robot still knocks a stack apart.
    - Each goal eases ONE loose piece that nests on its top piece: within 0.4 of the axis, up to 2 above its place, leaning under 40, not knocked sideways (over 4 u/s across) nor falling faster than a 3.2 drop (25 u/s).
    - Its lower end, the end going in, is pulled onto the axis: firmly while it falls, a nudge once it has landed. It is stood up only once it has landed.
    - Measured (`GoalPullProbe.RunBatchSweep`): dropped 1.5 up, 0.15-0.3 off the axis, 42 of 48 counted (19 without). Lowered onto the rim within AiScore's line-up: 79 of 96 (80 without). From 3.2 up, 1 of 120 ends a little inside a wall (2 without).
    - Every firmer version measured clipped more: shoving a landed piece pushed a pin's tip through a cup wall, and standing it up as it fell landed it turning.
    - `PhysicalScoringValidation` claim 7 (169 checks). Mutants: 11 of 12 killed; the survivor ("may pull a piece in its place") is equivalent, the zone's height window already keeps those out.
    - Found on the way, NOT from the pull: claims 4 and 5 were nine and 72 lucky samples. Lowered rigidly onto a rim 0.06-0.12 off and let go, about 1 in 5 ends stuck in a 0.01 wall, pull or no pull; dropped from 3.2, the colliders alone graze a wall 2 in 120. Both are now rates over a spread (claim 4: at least 68 of 96; claim 5: at most 4 of 72, none past 0.05).
- Work is on `main`. Slice 1 and the refactor merged in `8b26447` (11-30, pushed).
  - The LiteScene test AI robot was removed (`7555146`). To try the AI: Tools > RoboSim > AI > Add Test AI Robot. It comes with a cup, a goal and a drive target already set.
- **Slice 2 — score counter, match clock, alliances: built and checked** (11-30 to 12-01, `0927666` to `b181067`). See BUILT.
  - The live score is on the field screen: RED left of Reset, BLUE right of Camera.
  - Match Timer (Home > Robot) plays a 1:45 match: buzzer, every robot stopped, then the final score.
  - Every robot plays for red or blue. Every goal and Toggle knows its quadrant.
  - Field HUD changes after Connor's test (12-02, `5a39785`, `e6b45a1`): icon buttons, navy blue score, clock under Home, Match Load under the clock, and a picker of 8 match loads.
- **`AiScoreSessionValidation` flaked after the HUD work (12-02): the TEST, not the AI.**
  - AiScore runs the scoring intake forwards for one physics step to take the cup, and backwards for one step to drop it.
  - The session looked once per editor frame, and one frame can hold up to 32 steps, so it sometimes missed those steps.
  - Fixed: `HeadlessPlaySession.EachStep` measures at the end of every physics step. 3 of 3 runs green; 5 mutants caught.
- **Refactor done** (11-29 to 11-30): same behaviour, robot fields frozen.
  - Scripts 79,887 -> 77,051 lines; the biggest files split (BuildHomeScene, ClawBuilder, RobotMotorController).
  - Shared helpers: `Checks.Report`, `TestRobot`, `EditorUtil`, `MechanismRegistry`, `RobotSelfCollision`, `RobotRoot`.
- **Slice 1 — one AI v3 scores on its own: 1a to 1e are built and checked. 1f is left.**
  - 1e (the stuck watchdog) was finished 11-27: all seven AI checks green on the final code, and its 16 mutants all killed.
  - 1f is a measurement on the iPhone 13, so it is Connor's to run. Steps are under Performance.
    - No code waits on it. It decides whether the AI robots must be made lighter before four of them share a field.
- What ONE AI robot can do today:
  - drive anywhere on the field, round the goals, the walls and the loose pieces (A* + pure pursuit, 1b);
  - pick a cup up off the floor (1c);
  - carry it to a goal and score it (1d);
  - get itself unstuck when it runs into something its plan did not know about (1e).
- **What it scores is worth nothing.** Slice 1's AI scores CUPS, and cups score 0 (manual SC3).
  - A cup can even cost points: its opaque (grey) half hides the pin half inside it, and v3 delivers cups upside down.
  - Slice 3's goal controller must score PINS, and mind which way up each piece goes on.
- What decides WHAT it does: nothing yet.
  - The test fixture (`AiRobotSpawner`) hands it one cup, one goal and one point to drive to.
- A* is built. **Hungarian (task assignment) is not started**, and neither is anything else in "STILL TO BUILD".
- Next, in order (see Build order):
  1. 1f: 2 robots on the phone.
  2. The other task controllers (matchload, Toggle, goal, block). The goal one scores pins.
  3. Four robots, and the second performance gate.
  4. Assignment (Hungarian) with the Communication knob.
- **v3 turning a cup upside down is REAL, not a bug** (Connor, 12-03: his real v3 does the same).
  - Slice 3's goal controller plans for it: which half of a cup ends up down decides which pin half it hides.
  - ✅ Closed by physical scoring (12-06): lowered onto a pin, an upside-down cup rests within 0.02 of where a right-way-up one does, and counts at once.
- 🔨 Waiting on Connor:
  - A parked v3 drifts 0.0011 units/s. Not looked into.
  - **An AI robot does not go round another robot. It hits it** (see 1e): measured, the player's parked robot was shoved 14 units.
    - Worth doing before four robots share a field: "other robots as cost zones" under Layer 2.
  - On LiteScene the red South goal's quadrant has no Toggle, so yellow on that goal can never be owned there.
  - The final-score panel cannot be closed: it stays until Reset. A close button is a small addition.
- How to check the AI code (all headless; quit the editor first, or the run silently does nothing):
  - Every check in the project, one Unity launch each: `Tools/validate-all.sh` (1.5 to 2.5 hours). `Tools/validate-all.sh Ai` runs only the AI ones, `Tools/validate-all.sh Match` only the scoring ones.
  - Edit mode, with `-quit`: `-executeMethod AiInputIsolationValidation.RunBatchValidate`, and the same for `AiNavigationValidation` and `MatchValidation`.
  - Real Play sessions, WITHOUT `-quit`: `-executeMethod X.RunBatch` for `AiPlaySessionValidation`, `AiDriveSessionValidation`, `AiPickupSessionValidation`, `AiScoreSessionValidation`, `MatchPlaySessionValidation`, `MatchClockSessionValidation`; and `AiDriveSessionValidation.RunBatchStuck`.
    - Add `-aiPlayOut <file>` to get every claim, one per line.
    - A Play session that is killed part-way leaves its test settings behind (the selected robot, a button map, Match Timer). One that ends on its own puts them back.
  - Each Play session is 1.5 to 2.5 minutes on a quiet machine, and several times that on this Mac when it is busy.
  - This Mac has 8 GB. Quit Spotify, the iOS Simulator and spare Rider windows first.
    - On 11-27 a run was killed for lack of memory with those open. With them shut, the seven checks took 11 minutes between them.

## ✅ BUILT
- ✅ **Slice 1a — a second v3 that only code can drive** (2026-11-23, branch `ai-slice1`).
  - `AiRobot.Spawn` (`Assets/Scripts/Robot/AiRobot.cs`): instantiates the robot under an INACTIVE parent, cuts it off, then lets it wake.
    - `AiRobot.MakeAi` removes the ButtonRouter, nulls the stick / score / toggle action references, puts the drive under `SetManualInput(0, 0)`, and removes the "Player" tag.
    - The cut must come BEFORE the robot wakes. Cut after waking, the player's 12 buttons go dead the moment the AI robot spawns (measured).
    - The AI robot is untagged, so the follow camera ignores it. So do the match loaders — revisit with alliances.
  - Reverse Drive now flips the player's STICKS only. A `SetManualInput` command is never flipped.
  - `AiRobotSpawner` + `RobotSpawner.Watching`: places the AI robot by the field's own rules (floor drop, wall clamp) and gives it fall recovery.
    - A TEST FIXTURE, not the match spawner. No shipped scene has one.
    - Add it: Tools > RoboSim > AI > Add Test AI Robot (does not save the scene). Remove it: Remove Test AI Robot.
    - A field scene must keep exactly ONE `RobotSpawner`: the scene tools and validators look up "the" spawner.
  - Where the test AI robot stands: X −14.69, Z 3.90, facing +X (into the field). It is the player's spot turned half a turn about the field centre (0, 5.9).
- ✅ **Two checks for it.**
  - `AiInputIsolationValidation` (edit mode, 65 checks): no input reference left on any robot after the cut, no robot script reads a device directly, Reverse Drive is sticks-only, the fixture stands clear in both field scenes.
  - `AiPlaySessionValidation` (a REAL Play session, headless, 22 claims): the Step 0 tests below, run with a virtual gamepad.
    - Run it in batch mode WITHOUT `-quit` (see the file header). About 90 s.
    - It ends with a CONTROL: an uncut second robot drives off with the player's stick, and destroying it switches the player's controls off.
    - This is the starting point for the 🔨 headless self-play runner.
- ✅ **Slice 1b — it drives to a point, round what is in the way** (2026-11-24, branch `ai-slice1`).
  - `AiDriver` (`Assets/Scripts/Ai/AiDriver.cs`): `DriveTo(point)`, `Stop()`, `State` (Idle / Driving / Arrived / NoRoute, and Stuck since 1e).
    - Every AI robot has one. `AiRobot.MakeAi` adds it.
    - Its ONLY output is `SetManualInput`. It never writes a transform or a velocity.
    - It runs before `RobotMotorController` (execution order −10), so a command is used in the step it was made.
    - Idle, it leaves the drivetrain alone. A task controller can command the robot directly without being overwritten.
    - "Where the robot is" = the middle of its wheels (`AiDriver.Position`). NOT the root transform: on v3 they are 1.1 units apart.
  - `AiNavGrid` (`Assets/Scripts/Ai/AiNavGrid.cs`): the A* half.
    - Built at runtime from the loaded scene's colliders. 0.5-unit cells between the perimeter walls.
    - A cell is BLOCKED when something fixed is within the robot's half-width + 0.4 units of its middle.
      - Fixed = solid and not on a moving body: walls, goals, match loaders.
      - Not robots. Not pieces, even a carried (kinematic) one.
      - It errs wide: obstacles are grown a whole cell at a time, so open floor can start up to a cell and a half further out than that.
      - The 5.16-unit gap between a goal and the wall still stays open (the robot needs 4.38). Checked on both fields.
    - Loose pieces are a COST, not a wall: floor near one costs 5× to cross. Re-read at every plan.
    - The route is A* over the cells, then pulled tight.
  - `AiPurePursuit` (`Assets/Scripts/Ai/AiPurePursuit.cs`): the follower. Plain arithmetic, no scene in it.
    - Curvature becomes a turn command through the drivetrain's own mix, read backwards.
    - Brakes on a speed profile: speed allowed = sqrt(2 × 14 × distance left).
      - 14 units/s² is under the 15.7 the robot coasts at, so letting go is always enough to stop.
    - Slows for corners, and never drives an arc faster than the tyres can hold (4.9 units/s² sideways).
    - Turns on the spot first when its route is over 60° off its heading — or over 10° off, from a standstill.
    - Aims PAST the end, down the line of the last leg, so it arrives pointing the way it came in.
    - Tops up the turn by however much yaw the robot is short of (see "v3 turns less than it is told to" below).
  - Measured on v3, LiteScene, 2026-11-24:
    - 7 units of open floor: 1.5 s, ends 0.11 units off, rolls past by 0.06.
    - 18 units round the central goal: 3.4 s, its body never closer than 1.00 units.
    - Round a cup: the cup moved 0.000 units.
    - It counts as arrived within 0.4 units of the point (0.6 if it comes level a little to one side).
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot now also makes an "AI Drive Target" under the spawner.
    - Press Play: the robot drives to it, round the central goal.
    - Drag the target about in the Scene view: the robot follows.
    - Select the AI robot to see its route drawn (tick Draw Grid on its `AiDriver` for the blocked cells).
- ✅ **Two checks for 1b.**
  - `AiNavigationValidation` (edit mode, 226 checks).
    - Routes on a hand-built floor: through the one gap in a wall, none when it is shut, never between two corners.
    - The follower's arithmetic, and a made-up robot that follows a route round a corner and stops at the end.
    - Both field scenes: 16 routes swept with a robot-wide lane, asked of PhysX — nothing fixed touched.
    - Both field scenes: open floor starts where it should round every goal, and all 10 goal-to-wall gaps are open.
  - `AiDriveSessionValidation` (a REAL Play session, headless, 21 claims, about 100 s).
    - Open floor, the Drive Target, round the central goal, round a cup. The player's robot never moves.
    - CONTROLS: with pieces unpriced the robot knocks the cup about 6 units; with planning off it drives into the goal.
  - `HeadlessPlaySession` is now the shared harness under both Play-session validators.
  - Mutation-tested 11-24: 29 edit-mode mutants and 9 Play-session mutants killed.
    - One survivor, harmless: "MakeAi adds a second driver" — Unity itself refuses a second `AiDriver`.
- ✅ **Slice 1c — it picks a cup up off the floor** (2026-11-25, branch `ai-slice1`).
  - `AiPickup` (`Assets/Scripts/Ai/AiPickup.cs`): `PickUp(piece)`, `Cancel()`, `State`, `Why`.
    - Every AI robot has one. `AiRobot.MakeAi` adds it.
    - States: Idle / Approaching / Closing / Holding / Failed.
    - Two moves, both `AiDriver`'s:
      - APPROACH: `DriveTo(piece, stopShort)`. It stops with the intake's mouth 3 units short of the piece.
      - CLOSE: intake on, then `Reach`. It rolls in at up to 3 units/s, steering the MOUTH at the piece.
        - Re-aimed every physics step at where the piece is now.
    - It is done when the intake says so (`IntakePull.IsCarrying`). Never on a timer.
    - It works the intake through its motor only (`MotorActuator.SetInput`), the button a player holds.
      - The capture is `IntakePull`'s, exactly as for a player.
      - The intake runs only while closing. Off on the way there, off again after.
    - Which intake: the one whose mouth is lowest (`AiPickup.FloorIntake`). On v3 that is GroundIntake.
    - A failure says why: NoIntake, NotAPiece, Full, NoRoute, Missed, Taken, Gone. (And Stuck, since 1e.)
      - Missed = the mouth got level with the piece with nothing in it, or 6 s of closing ran out.
      - Taken = another intake has it (the player got there first).
    - If the piece is knocked more than 1 unit while the robot is on its way, it plans again.
    - `State` is how the last `PickUp` ENDED. For "does it have it now", ask the intake.
  - `AiDriver` gained the two moves. It is still the only file that calls `SetManualInput`.
    - `DriveTo(point, stopShort)`: the route is planned to the point, then cut off that far short of it.
    - `Reach(bodyPoint, target, speed)`: the last few units. No route, no planning.
      - Brings one point of the robot over one point of the floor.
      - `AiDriver.BodyPoint(world)` says where a point is from the middle of the wheels: (right, ahead).
      - Turns toward the target at 8 degrees/s per degree it is off.
      - The further off, the slower it rolls. 30 degrees or more off: it turns where it stands.
      - A target behind it: it turns round first.
      - The speed asked for is the speed of its FASTER side (see "what v3 taught us").
  - Measured on v3, LiteScene, 2026-11-25:
    - The floor intake's mouth is 1.86 units wide.
      - Its middle is 0.10 right of the middle of the wheels and 1.32 ahead.
      - The robot's front edge is 2.58 ahead. So the mouth is INSIDE the footprint.
      - A standing cup is not driven into the mouth. The robot's front tips it and it falls in: about 0.1 s and 0.3 units of pushing.
    - From the spawn, round the central goal, to Cup1 (a pin stands on it): held in 3.1 s.
      - The pin falls off and is left on the floor.
      - It reached its stand-off pointing 21 degrees off the cup. The reach lined it up: the cup met the mouth 0.09 units from its middle.
      - Rolling at 2.5 units/s at first touch. Cup pushed 0.33 units before the intake had it.
    - Carried 14.6 units across the field: still aboard, still in its slot.
    - A cup stood 3.6 units BEHIND it: it turned 166 degrees and held it in 1.3 s.
    - A cup lying on its side: held.
    - A cup moved 7.2 units while the robot was on its way: it went to the new spot.
    - 11 trial pickups (4 approach directions, 3 cup spots, behind, beside, toppled, a pin lying down): 11 of 11.
    - Without the stand-off, it hits the cup at 6.2 units/s and pushes it 18.6 units.
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot now also gives the spawner a cup to Pick Up.
    - The cup: the loose one standing on the floor nearest the middle of the field (Cup1 on the lite field).
    - Press Play: the robot fetches it, then carries it to the "AI Drive Target".
    - Drop a different piece into Pick Up on the spawner while playing: it goes for that one.
    - Select the AI robot: a yellow ring on the piece while it goes for it, green when held, red when failed.
- ✅ **Checks for 1c.**
  - `AiNavigationValidation` grew to 349 checks (was 226).
    - The cut that stops a route short of a cup.
    - The reach's arithmetic, and a made-up robot's mouth ending over a cup from five starts.
    - What `AiPickup` refuses, and why. Which intake it picks.
    - The cup the menu gives the test robot, and the route up to it, on both fields.
  - `AiPickupSessionValidation` (a REAL Play session, headless, 36 claims, about 170 s).
    - Every run under "Measured" above, plus: nudged as it closes, called off, beaten to it, the piece gone.
    - "Holding" is never taken from `AiPickup`'s word. It is read from the intakes' own registry.
    - CONTROL: with the intake deaf to its motor, the same pickup ends Failed/Missed, having pushed the cup 6.8 units.
  - Mutation-tested 11-25 and 11-26: 29 edit-mode mutants and 17 Play-session mutants killed. None survive.
    - Three survived first time and were closed with new checks:
      - The cut measured to the route's END instead of to the cup.
      - The driver ignoring WHICH point of the robot to bring over the cup.
        - A pickup cannot tell on v3: its mouth is a tenth of a unit off its centre line, and the intake has the cup before the reach is over.
        - It took a reach asked for directly, with a point 0.8 units off to one side.
      - `Cancel` not stopping the driver.
        - The robot carried on to its stand-off and stopped there. "Called off" only asked that it had stopped.
        - The claim is now "it stops WHERE IT IS":
          - the driver says Idle (one left to finish says Arrived);
          - it rolled less than half of what it still had to go.
        - Measured: 0.48 units rolled with 10.3 to go. With `Cancel` broken: 10.41.
  - Re-run green 11-26, after `MakeAi`, `AiDriver` and the test spawner changed:
    - `AiInputIsolationValidation` (65 checks), `AiPlaySessionValidation` (22 claims), `AiDriveSessionValidation` (21 claims).
  - A field scene SAVED with the test robot in it does not turn the validators red (11-26).
    - The trap: `Add` finds the saved spawner, cup and Drive Target and all. A validator's robot has to stand still.
    - Validators ask for `AddTestAiRobot.AddFresh`: it takes out whatever AI robot the scene holds, then adds the default one.
      - In memory only. A validator never saves a field scene.
    - `AiInputIsolationValidation` still uses `Add`, on purpose: it checks the robot that is there.
    - Saving it is still a decision: a field saved with the spawner SHIPS with an AI robot on it.
- ✅ **Slice 1d — it scores what it picked up** (2026-11-27, branch `ai-slice1`).
  - `AiScore` (`Assets/Scripts/Ai/AiScore.cs`): `ScoreOn(goal)`, `Cancel()`, `State`, `Why`, `Busy`.
    - Every AI robot has one. `AiRobot.MakeAi` adds it.
    - v3 scores from its TAIL. With the wrist turned, the stack hangs 2.28 units BEHIND the middle of its wheels.
      - So scoring is backing up to a goal.
    - 12-06: steps 4 to 8 below are how it scored with the goal magnets. Physical scoring (in BUILT) replaced them.
    - The steps, each ended by something read off the robot or the goal, never by a clock:
      1. HandingOver: the scoring intake runs until it has what the floor intake picked up.
         - Only the scoring intake runs. The floor intake's motor is never touched.
      2. Approaching: `DriveTo` a spot 7.3 units from the goal.
         - From further off: the route is cut short there, and it arrives facing the goal.
         - From nearer: it drives OUT to that distance, and arrives tail-first.
      3. LiningUp: `Reach`, backwards. It turns its tail to the goal and backs up to 5.3 units from it.
         - All the turning happens here, with the lift DOWN.
      4. Raising: standing still. Wrist to its stop. Lift up until the piece hangs 3.2 units above its place on the goal.
      5. BackingIn: `Reach` again, at 2 units/s, steering the hanging piece itself at the goal.
         - It stops with the piece 0.25 short of the goal's middle. See "the tail meets the goal" below.
      6. Dropping: the scoring intake runs backwards until it is empty.
      7. Leaving, then Stowing: forward until its wheels are 5.3 from the goal again. THEN lift down, wrist back.
      8. Confirming: it has scored when the GOAL says every piece is in its place (`GoalStack.IsSeated`; `GoalStackMagnet` until 12-06).
         - Not when the intake is empty.
         - The robot does not wait under the goal for the answer. It leaves and stows first.
    - It works every mechanism through its motor only (`MotorActuator.SetInput`), the buttons a player holds.
      - Handing over and letting go are `IntakePull`'s, exactly as for a player. (Catching was `GoalStackMagnet`'s until 12-06.)
    - Which mechanisms: found by where they are.
      - Scoring intake = the intake whose mouth is highest. Lift = the robot's `CascadeLift`.
      - Wrist = the nearest motor above where the scoring intake carries its stack (ArmRotate on v3).
      - Forward on the wrist is taken to point the intake down. True of v3.
    - A failure says why: NoMechanism, NothingHeld, NoGoal, NoRoute, Lost, Stuck, OffTarget, Missed.
      - Lost = the piece is no longer in the scoring intake.
      - Stuck = a step took over 8 s. The drive across the field is not timed: since 1e the driver watches that itself, and its Stuck ends the score as Stuck too.
      - OffTarget = it backed in and the piece was more than 0.4 units from the goal's middle. It does NOT let go.
      - Missed = it let go, and the goal does not have the piece in its place.
    - However it ends once the lift has moved, it pulls clear and stows FIRST, then says how it ended.
      - That includes `Cancel`: called off with the lift up, `State` is Idle only after it has stowed.
      - The one exception: a step that times out while it is already leaving or stowing ends it where it is.
    - `ScoreOn` while it is already scoring: refused, and nothing changes.
  - What it needed from the rest of the code:
    - `AiPurePursuit.Reach` / `AiDriver.Reach` go BACKWARDS for a point of the robot behind its wheels.
      - Worked out for the robot facing the other way; the throttle is turned round, the turn is not.
    - `IntakePull.HeldPieces(list)`: what an intake holds, bottom first (the order it lets go in).
    - `GoalStack.TryGetSeat(piece, out seat)`: where a piece would sit if scored now.
    - `GoalStack.IsSeated(piece)`: on the stack AND in its place. (Both were `GoalStackMagnet`'s until 12-06.)
    - All three are read-only.
  - Measured on v3, 2026-11-26 and 11-27:
    - The mechanisms:
      - CascadeLift: 6.09 units of travel in 1.0 s. ArmRotate: 0 to 70 degrees in 0.12 s.
      - At 70 degrees the scoring intake's stack is plumb. The piece hangs 2.28 behind the wheels, 0.01 to one side.
      - Wrist turned, the mechanism reaches 4.0 units behind the wheels. Hence 5.3 before the lift goes up.
      - Handing over: the scoring intake has the cup in 0.02 s, and it is in its slot 0.25 s later.
    - Letting go:
      - A dropped piece falls 1.1 units before it turns solid (0.15 s ghosted). The goal cannot see it until then.
      - The goal takes a falling piece only below 20 units/s (its `maxCaptureFallSpeed`), which is 2.0 units of fall.
      - Controlled drops onto a pin (a free cup, no robot): caught and seated from 2.0, 3.1 and 4.2 units up, as far as 0.5 off the middle.
    - **The tail meets the goal.** Backed straight in, the robot's tail touches the goal with the piece still 0.05 short of the middle.
      - First try: the reach never "arrived", and the robot sat pushing on the goal.
      - So it aims to stop 0.25 short. Measured, six scores: the piece hangs 0.18 to 0.20 from the goal's middle when it is let go.
      - The robot's body then stays 0.15 to 0.21 clear of the goal's side.
    - The lift does not tip it: at most 1.2 degrees of lean with the lift up, even spun at 198 degrees/s by a bug.
      - It never yaws faster than 25 degrees/s with the lift up.
    - A whole score, cup aboard to the goal's answer: 7.4 to 10.8 s.
    - The lift's height when it lets go, as a share of its travel:
      - 0.49 for the north goal with a pin on it, 0.63 with a cup on that.
      - 0.62 for the central goal with a pin on it, 0.76 with a cup on that, 0.90 with two.
  - **Two things the GAME does, found on the way. Neither is the AI's.**
    - v3 delivers a cup UPSIDE DOWN (measured: 178 degrees from how it stood on the floor). Connor 12-03: a real v3 does too, so it stays.
      - Why is my reading of `IntakePull`, not measured: the floor intake lays it on its side, and the scoring intake stands it up by whichever end is then uppermost.
      - An upside-down cup on a pin sits 0.16 units above its place.
        - The goal still counts it, but only when its own 3 s pull-in timer runs out.
        - Dropped by hand the same way (no robot), it does the same.
      - A cup on a cup seats exactly, at once.
    - A cup on an EMPTY goal never settles. Right way up or upside down, on the middle or off it.
      - Measured: 17 drops by hand and one by the robot. Every one was caught; none was in its place 4.5 s later.
      - It rests 0.5 to 1.0 units above its place.
      - From the goal's code, not watched: after 3 s it lets go, and catches the cup again if it is still in reach. So `SeatedCount` would flicker.
      - `AiScore` reports that as Missed, which is what the goal says.
      - ✅ Settled by the manual, not a bug (11-30): a PIN goes in first (SC2). A cup on an empty goal is not Placed and scores nothing, whether it settles or not.
        - Connor chose the manual over his 11-28 "a cup has to go inside first".
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot now also gives the spawner a goal to Score On.
    - The goal: the one nearest the cup it fetches (the central goal on the lite field).
    - Press Play: the robot fetches the cup, puts it on the goal, then drives to the "AI Drive Target".
    - Select the AI robot: a yellow ring where the piece will sit, green when scored, red when failed.
    - Do NOT save the scene afterwards unless the field is meant to ship with an AI robot.
- ✅ **Checks for 1d.**
  - `AiNavigationValidation` grew to 441 checks (was 349).
    - Backing: the throttle is turned round and the turn is not; a made-up robot's tail ends over a spot from five starts, never having rolled forwards.
    - `AiScore`'s rules: which intake, lift and wrist it finds; what it refuses, and why.
    - `TryGetSeat`, `IsSeated` and `HeldPieces`, on a goal and pieces made up for it.
    - The goal the menu gives the test robot, and the route up to where it stands back, on both fields.
  - `AiScoreSessionValidation` (a REAL Play session, headless, 45 claims, about 130 s).
    - A cup onto the central goal from close by; a second from across the field; a third onto another goal, called off as it backs in and then sent again; a fourth through the test fixture.
    - "Scored" is never taken from `AiScore`'s word. It is the goal's own count, its own `IsSeated`, and where the cup is.
    - WHERE each thing happened is checked, not only that it did:
      - the lift went up 5.3 from the goal, with the robot standing, and came down only once it was 5.3 away again;
      - the turning was done with the lift down;
      - the robot's body never came within 0.03 of the goal's side.
    - CONTROLS: a goal that will not catch (Missed), a lift that will not rise (Stuck), a tolerance nobody could meet (OffTarget), the piece gone part-way (Lost).
      - In the OffTarget one the top cup is also taken off the goal while the robot is on its way: it raises its lift for the stack as it FINDS it.
  - `HeadlessPlaySession` gained `-aiPlayFailFast`: stop at the first claim that does not hold. For mutation runs.
  - NOT exercised by any check: NoRoute. No field has a goal a robot cannot get near.
  - Mutation-tested 11-27: 26 edit-mode mutants and 25 Play-session mutants killed. None survive.
    - One survived first time, and the CODE went instead of a claim being added:
      - The mutant: let go without waiting for the piece to hang still.
      - Nothing measured changed. The robot has stopped within three physics steps of arriving anyway.
      - So the wait came out of `AiScore`. A rule nothing can test is a rule nobody knows works.
    - Three claims were added BEFORE the Play mutants ran, because nothing would have caught these:
      - the lift going up on the way in, instead of with the robot standing;
      - backing in at four times the speed;
      - not noticing the goal's stack change while it was on its way.
  - **The parked player's robot DRIFTS** (found by a mutant run that lasted 20 s longer than usual).
    - 0.0011 units every second, steadily: 0.027 in 24 s, 0.078 in 70 s, 0.096 in 85 s.
    - "The player's robot does not move" allowed a flat 0.1 units. The 1c pickup session was passing at 0.096.
    - The allowance now grows with the time watched (`PlayRobot.DriftPerSecond`, about twice the drift).
    - Checked: with the driver made to command BOTH robots, the claim fails (8.2 units against 0.29 allowed).
    - 🔨 Not looked into: why a parked v3 creeps at all. 0.1 units in 90 s is small, but it is not zero.
  - All six AI validators green 11-27 on the code as it stands:
    - `AiInputIsolationValidation` 65 checks, `AiNavigationValidation` 441 checks.
    - `AiPlaySessionValidation` 22 claims, `AiDriveSessionValidation` 21, `AiPickupSessionValidation` 36, `AiScoreSessionValidation` 45.
  - A Play session is timed on the WALL clock, and this Mac is not always fast enough.
    - Twice on 11-27 a session ran out of time with every claim it had reached holding.
      - Once Unity took 7 minutes to load (an iOS Simulator was booting). Once macOS's own night-time indexing was running.
    - Run again on a quiet machine before believing a "timed out".
- ✅ **Slice 1e — it gets itself unstuck** (2026-11-27, branch `ai-slice1`).
  - It is part of `AiDriver`, and only watches a ROUTE (`DriveTo`).
    - A `Reach` is not watched. Whoever asked for one knows how long it should take: the pickup gives up after 6 s, a scoring step after 8.
  - Stuck = on a route for 2 s without the middle of its wheels moving half a unit (`stuckSeconds`).
    - On a route the robot is always being told to roll or to turn, so one that goes nowhere is being held.
    - Turning on the spot is not a problem: a half turn carries the middle of the wheels 0.87 units, in under a second.
      - A separate "or it turned 15 degrees" rule was written and taken out again. Nothing needed it.
    - Healthy runs: the longest any went without getting anywhere was 0.57 s, in that half turn.
  - What it does about it:
    1. Backs straight up 3 units (`backOff`), at 4 units/s. If it cannot, it gives that up after 2.5 s.
    2. Marks a SNAG where its nose was: floor that costs 20 times extra, out to the robot's own width + 0.4 (4.0 units on v3).
       - The plan cannot see what stopped it. It is taken to be a thing about as wide as the robot.
       - A cost, not a wall: if the only way is through the snag, the route still goes through it.
    3. Plans again from where the back-off left it.
  - Three tries per drive (`unstickTries`). Stuck a fourth time, it stops and `State` says **Stuck**.
    - Snags and tries are forgotten at the next `DriveTo`.
    - `AiPickup` and `AiScore` take Stuck for an answer: Failed, with `Why` = Stuck. Before 1e they would have waited for ever.
  - `State` stays Driving while it backs off, and `Reaching` stays false, so nothing waiting on the driver mistakes it for an arrival. `BackingOff` and `BackedOff` say what is going on.
  - Measured on v3, LiteScene, 2026-11-27, a crate 3 units wide put across a 13-unit lane after the plan was made:
    - Hit it, pushed for 2.0 s, backed off 3.0 units, went round, arrived: 8.0 s in all. The open lane takes 1.9 s.
    - Same again the other way: 7.9 s. One back-off each time.
    - With no way round (planning off): three back-offs, then Stuck, after 13.2 s.
  - **It does NOT make the robot go round another robot.** Measured the same day:
    - Sent on a line through the player's parked robot, side-on, the AI robot never stuck. It hit it at about 15 units/s and shoved it 14 units.
    - Six omni wheels do not hold a robot sideways. A parked robot is not an obstacle, it is a thing that gets pushed.
    - So robots need pricing BEFORE they are hit (Layer 2, "other robots as cost zones"). The watchdog only covers what cannot be pushed.
  - To watch it: there is no crate in the game. Stand something solid in the robot's way while it drives — a Cube with a Box Collider dropped into the scene in Play mode will do — and select the AI robot.
    - Its snags are drawn as red circles. Do NOT save the scene.
- ✅ **Checks for 1e.**
  - A second session in `AiDriveSessionValidation`: `RunBatchStuck` (a REAL Play session, headless, 15 claims, about 80 s).
    - No crate: a half turn on the spot is not taken for being stuck.
    - The crate, both ways along the lane: runs into it, backs off about 3 units, goes round, arrives.
    - CONTROL: with the watchdog off the same run pushes on the crate for 8 s and never arrives.
    - No way round: backs off three times, says Stuck, and its wheels are told nothing afterwards.
    - A pickup and a score on a robot whose drivetrain is switched off: both end Failed, Stuck. The score keeps its cup.
  - The drive session (`RunBatch`) gained one claim, so it has 22: none of its five planned runs backs off.
    - The longest any of them goes without getting anywhere is 0.77 s. Stuck is 2.0.
    - Its "planning off" control ends differently now, and it is the watchdog on a real goal instead of a crate:
      - the robot runs into the central goal, backs off it three times, and says Stuck after 14.6 s. Before 1e it pushed on the goal for 20 s.
  - All seven AI checks green 11-27 on the code as it stands:
    - `AiInputIsolationValidation` 65 checks, `AiNavigationValidation` 441 checks.
    - `AiPlaySessionValidation` 22 claims, `AiDriveSessionValidation` 22 and 15 (`RunBatchStuck`), `AiPickupSessionValidation` 36, `AiScoreSessionValidation` 45.
  - Mutation tests: 16 mutants, all killed, none survive.
    - Never stuck. Stuck after 0.08 s. Stuck after 0.5 s.
      - The last two were run against the drive session as well, and it goes red on both.
      - At 0.5 s its new claim is one of the seven that fail (backed off 3 times). At 0.08 s the robot never arrives, and the run stops there.
    - No snag marked. Backs off forwards. Backs off 0.9 units. The back-off flagged as a Reach. No back-off timeout.
    - Never gives up. Gives up at once. Tries not forgotten at the next drive. No brake on Stuck.
    - Pickup ignores Stuck. Score ignores Stuck. Pickup says NoRoute. Score says NoRoute.
  - Two things the checks taught, both about the TESTS, not the robot:
    - A robot that gives up springs 0.13 to 0.17 units back off what it was pushing. "It did not move" is the wrong claim; "its wheels are told nothing" is the right one.
    - Switching a drivetrain off while the robot is still rolling leaves its wheels turning. A test that wants a robot that cannot move has to let it stop first.
  - NOT covered:
    - Beached on a cup, or hooked on a Toggle: the two things the watchdog was asked for. Neither could be made to happen on purpose. The crate stands in for both.
    - A snag in a place with no way round except through it.
- ✅ **Slice 2 — score counter, match clock, alliances** (2026-11-30 to 12-01, on `main`).
  - The rules are the game manual's (VEX V5 2026-27 "Override", v2.1), confirmed by Connor 11-30:
    - pin half in an alliance colour 5, to that colour; yellow pin half 10, to its owner (nobody: 0); robot in the Midfield at the end 8. Cups 0.
    - A pin goes in first. A cup counts only on a counted pin, and a pin on a pin does not count (SC2).
    - Only VISIBLE pin halves score: the goal hides the bottom pin's lower half, and a cup's opaque half hides the pin half inside it (SC3).
    - Yellow's owner: in a quadrant, the colour its Toggle is set to; on the central goal, the alliance with more robots in the Midfield (SC5).
    - Not built: the Autonomous Bonus, protected goals (SG9), the possession limit (SG6).
  - Everything is in `Assets/Scripts/Match/`. Nothing is authored into a field scene or a robot prefab: it is all made at runtime.
- ✅ **2a — the rules as plain code** (`0927666`).
  - `MatchRules.ScoreGoal(stack, yellowOwner)`: a goal's stack, bottom first, into red and blue points. No scene in it.
  - `MatchValidation` (edit mode) works through the manual's own examples.
    - Its table (one quadrant, 3 red, 1 blue and 3 yellow halves) comes out as printed: Toggle yellow 15/5, blue 15/35, red 45/5.
  - 15 mutants, one per rule, all killed.
- ✅ **2b — a goal's stack read off the field** (`d1398b9`).
  - Measured first: 40 pins dropped on a goal > pin > cup column. The goal's magnet caught all 40; the cup's never took one. So no physics change.
  - `PieceHalves`: what each half of a piece is, from its material's name (red, blue, yellow; a cup's grey or clear half). Where it is, from renderer bounds: a phone cannot read field meshes.
  - `GoalStack.SeatedPieces(list)` (`GoalStackMagnet` until 12-06): read-only, what is in place, bottom first.
  - Checked against the manual's field list: cups 24 grey side up and 12 clear side up; pins 4 red/blue, 8 red/yellow, 8 blue/yellow, 17 yellow/yellow. All match.
  - A goal's starting pin counts only after about 3 s: it rests just off its spot, and the goal's pull-in timer seats it. Nobody owns yellow at the start, so the score does not change.
  - 6 of 7 mutants killed (one harmless survivor).
- ✅ **2c — field layout and alliances** (`89c8260`).
  - `FieldLayout`: the central goal is the Midfield goal. Every other goal and each Toggle belongs to the quadrant (triangle between the diagonals) it stands in.
    - Goals are placed by their stack anchor and Toggles by their axle. Their own transforms sit at the field FBX's origin.
    - The Midfield is inside the inner edge of the white tape: 4.134 units from the centre, square to each edge (measured from the mesh; `MatchValidation` re-measures it every run).
  - `RobotAlliance`, added as a robot is put on the field: the player's robot is red; an AI robot gets its spawner's alliance (blue by default).
  - Full field: North = RollerNorth + GoalBlueNorth + GoalNeutralNorth; East, South and West the same way. Lite field: North has RollerNorth; South (GoalRedSouth) has NO Toggle.
  - 10 mutants, all killed.
- ✅ **2d — Toggle colour and robots in the Midfield** (`50971a7`).
  - `ToggleReading`: the colour that counts is the face looking up into the field. Every Toggle starts yellow, the manual's neutral start.
    - Set (SC4) = within 8 degrees of a stop, turning slower than 0.2 rad/s, and no robot within 0.02 units of it. Otherwise it counts as yellow. A piece resting on it does not unset it.
  - `RobotAlliance.InBox`: robots inside a box, each counted once, intake trigger boxes left out. The Midfield is a tall box turned 45 degrees.
  - The "nearest stop" maths moved out of `RollerSnap.StepDetent`, so the seated test shares it. `FieldFeatureValidation` unchanged.
  - 14 mutants, all killed.
- ✅ **2e — the live score on the field screen** (`c0ffbd8`).
  - `MatchScoreboard`: the score as if the match ended now, read off the field 4 times a second (0.02 to 0.1 ms a look, no garbage).
  - `MatchHud`: RED | Reset | Home | Camera | BLUE, each score a button-sized panel. Made at runtime, takes no touches, drawn just after its button so a popup covers it too.
  - `MatchPlaySessionValidation` (a REAL Play session, headless, LiteScene, 29 claims since 2f):
    - Start 0-0; a red/blue pin on RedSouth, blue half down, 5-0; the North Toggle knocked to blue 5-10; the player's robot parked in the Midfield 23-10; taken out again 5-10.
    - The score and the panels show each change within 0.06 s of it coming to rest. Placement checked on an iPad and an iPhone 13 screen.
  - 12 mutants, all killed.
- ✅ **2f — the match timer, the buzzer and the final score** (`b181067`).
  - Home > Robot > Match Timer (1:45). Off by default, and off is free drive as before. PlayerPrefs key `MatchTimer`.
  - `MatchClock` counts down under the RED score. At 0:00 the buzzer stops every robot, the player's and the AI's, and leaves them stopped:
    1. every `ButtonRouter` off (latched motors let go);
    2. the robot controls switched off at the input asset, so held sticks and buttons read nothing;
    3. the AI's spawner, pickup, scorer and driver off (the driver commands its drivetrain to 0, 0 as it goes);
    4. every motor set to 0;
    5. every `RobotSpawner` off (its fall recovery would switch an intake back on).
    - The drivetrains are never switched off: switched off while rolling, a robot keeps going. They brake as on a released stick.
  - The final score comes once everything is at rest, or 5 s after the buzzer, whichever is first. The scoreboard then freezes, and a panel shows each alliance's pin halves, yellow halves and Midfield robots. Reset starts a new match.
    - At rest = over each 0.25 s, every piece, Toggle and robot moved its CENTRE OF MASS under 0.1 units/s and turned under 0.2 rad/s.
    - Centre of mass, not the transform: a piece's transform sits 9 to 15 units off the piece, so a piece turning in place would read as travelling.
    - Distance, not reported speed: a parked v3's root reports 0.44 units/s of contact chatter while it moves 0.003 units in 2 s.
  - Every Play-session check now runs with Match Timer forced off and puts the setting back after (`HeadlessPlaySession`), so no AI session meets a buzzer.
  - `MatchClockSessionValidation` (a REAL Play session, headless, LiteScene with the test AI robot, 33 claims):
    - Timer off: no clock. A 12 s match counts down on the HUD and buzzes on time.
    - At the buzzer the player is holding the stick and a motor's button with another motor latched, and the AI is driving with its intake running.
    - Every motor is at 0, and every wheel's command reaches 0 within that drivetrain's own let-go stop time + 0.1 s. Nothing moves while the player keeps holding everything and presses the latch again.
      - v3's stop time: 1.11 s braking straight, up to 1.56 s if it is turning (the spin coast). Measured: player 1.39 to 1.47 s, AI 0.26 s.
    - The final comes 1.75 to 2.51 s after the buzzer, equals what the field is worth, and does not move when a Toggle is knocked after it.
    - Reset with Match Timer on: a fresh 1:45 and working controls.
    - A piece kept turning in place at 2 rad/s: the final waits the full 5 s. At 0.1 rad/s: the field is at rest and the final comes at once.
  - 32 mutants: 29 killed by a claim, 1 by checking the saved setting after the run, 2 survived.
    - A survivor, kept: the scoreboard's last look at the moment of the final. At rest the field has not changed since the last look; it matters only when the final comes on the 5 s limit.
    - A survivor that took code with it: commanding every drivetrain to 0, 0 at the buzzer. The controls being off already did it, so the step went.
  - What it taught:
    - A piece resting on the floor cannot be kept spinning by setting its angular velocity, even every frame: friction stops it within a physics step. A test poses it kinematic about its centre of mass instead.
    - A fixed stop limit (1.5 s) was 0.03 s from failing. Limits come from the drivetrain's own numbers now.
- ✅ **2g — close-out** (12-01): both match Play sessions are in `Tools/validate-all.sh`, and every check was run once on the finished code.
  - 46 pass, 11 fail. All 11 were failing before slice 2, with the same messages and numbers as the 11-29 baseline:
    - FieldAtRest, GoalEntrapment, LiftMotion, MeshRobot, ModelStore, MovingTurn, PaintedTape, RobotBundle (layout pin), RobotPhysics, TipOver, WheelTyre.
  - `HomeSceneValidation` passes again: it failed on the baseline because Home was out of date, and 2f rebuilt it.
  - All 7 Play sessions pass: AiPlay 23, AiDrive 22, AiDriveStuck 15, AiPickup 36, AiScore 45, MatchPlay 29, MatchClock 33.
  - The first run was stopped for low memory after 40 checks; the other 17 ran in a second launch (`Tools/validate-all.sh` takes names to filter by).
- ✅ **Physical scoring — goals are real colliders, no magnets** (12-05 to 12-06, on `main`).
  - Connor 12-05: "remove the ghost objects stuff and actually just use the colliders we made for them to score."
  - Step 1, measured (`PhysicalScoringProbe`, `3e446ad`): the old magnet heights were about half what the colliders give. Every piece counted only through its 3 s pull-in timer.
  - Step 2 (`c43e5b1`, `296612f`): pieces are ContinuousDynamic. A dropped piece is solid to the world at once and passes only through its own robot until clear.
  - Step 3, magnets out:
    - `GoalStackMagnet` became `GoalStack`. Same `.meta`, so the scene goals keep it. `PieceStackMagnet` and its menu are deleted.
    - `GoalStack` walks up from the pocket floor. A piece counts if all of these hold:
      - it nests on the piece below: a pin in the pocket or in a cup, a cup over a pin;
      - it is at the nested height (within 0.2);
      - it is within 0.15 across of the piece below;
      - it is tilted 12 degrees at most, either way up;
      - it is slower than 1 unit/s and 2 rad/s;
      - it is not kinematic.
    - Measured heights between centres: a pin 0.90 above the pocket floor, then 0.835 per nested piece.
    - Pieces that do not nest rest 0.7 higher: a cup on an empty goal, or a pin on a pin.
  - **How `AiScore` scores now** (Connor 12-06: lower it into the goal, then outtake while the cascade lifts):
    - Approaching: from a side the top of the stack does not lean away from (`leanAllowed` 0.02). If it does lean away, the robot goes round the goal, no further than it has to.
      - Why: the tail meets the goal with the piece 0.03 to 0.08 short of the middle, so a place beyond that is out of reach.
      - Measured: 73 to 88 degrees round, on a 3-piece stack whose top leaned 0.06 to 0.11.
    - BackingIn: `Reach` with the piece hanging 3.2 above its place. Then the robot turns on the spot (`AiDriver.Swing`) until the piece is within 0.04 to the side.
      - Why: backing in at a crawl, this robot yaws about 1 degree/s for a turn command of 0.14. On the spot, `pivotMinTurn` moves it.
      - Measured: before 0.09 to 0.16 to the side, after 0.03 to 0.04.
    - Lowering: lift down, slow (input 0.3) for the last 1.8 above the place, until the piece stops or reaches its place.
      - Further off than `lineUpWithin` (0.12) and it keeps the piece: OffTarget.
      - Its place is fixed once the lift goes up. The robot near the stack may jostle it.
    - Dropping: outtake while the lift rises (0.5).
      - Holding two (12-13): the lift stays still. The bottom piece goes, the next is lowered to its place on it (Lowering again), then let go. See the field stacks entry in "Where we are".
    - Confirming: the goal must count every piece let go, each slower than 0.5 units/s and 1 rad/s, for 0.5 s in a row. It asks for up to 3 s after stowing.
      - One look is not enough: a cup that knocked another off the goal sat in its place, rocking at 0.8 units/s, long enough to be counted.
  - Checks:
    - `PhysicalScoringValidation` (new, edit mode, 154 checks): lowered pieces seat, a flipped cup within 0.02 of right way up.
      - Also: what does not nest is refused; a leaning, off-axis, hovering, moving, spinning or kinematic piece is not counted.
      - Also: let go up to 0.12 off, a piece seats; 72 drops, none clip; a 5-stack moves 0.000 in 10 s.
    - `AiScoreSessionValidation` 49 claims; `AiNavigationValidation` 471 (on-the-spot turn and which side to come in from, as arithmetic).
    - `MatchValidation` 392, `MatchLoadValidation` 136, `ScoringDropValidation` 22, `FieldFeatureValidation`: all pass.
    - Mutation-tested 12-06: 18 mutants, all killed.
      - AI: 9 (5 in `AiNavigation`, 4 in the Play session).
      - The goal reader: 9 in `PhysicalScoringValidation`. Each part of the test removed, everything nesting, the pocket height wrong, `lineUpWithin` 0.2.
    - All 7 Play sessions pass on the final code: AiPlay 23, AiDrive 22, AiDriveStuck 15, AiPickup 36, AiScore 49, MatchPlay 50, MatchClock 34.
  - Found on the way, NOT fixed:
    - Stacks lean. A cup on a pin rests up to 0.08 off the axis, so the top of a 3-piece stack can be 0.1 off.
    - Pieces seated off-centre can chatter on each other (0.1 units/s, 0.5 rad/s) for up to 5 s before they sleep.
    - A held cup pressed rim to rim onto a cup goes 0.10 to 0.15 into it, and squeezes it off its pin. Slow or fast: the lift presses at its motor's stall torque, and the walls are 0.01 thick. (Fixed in step 4, below.)
  - **Step 4 — Connor drove it** (12-07): "everything is good", pins "really well and very realistic". Three physics complaints:
    - A knocked tower "falling in slow motion like it's trying to stay together", and it lags.
    - Lowering far into a stack: "the robot seemingly breaks, lags, and the robot and game objects go flying everywhere".
    - Cups "still ghost like": a held cup lowered onto the top of a goal stack goes through it.
  - Measured first (`StackLoadProbe`, new, edit mode, asserts nothing):
    - ContinuousDynamic pieces cause the first two. A 5-stack hit at 3 or 9 u/s does not fall in 4 s; pressed pieces fly at 100 to 155 u/s.
    - With Speculative pieces: the tower falls in 1 to 1.5 s; nothing pressed passes 10 u/s. Step cost was never the problem (0.3 to 0.5 ms).
    - The press is the third: v3's lift pressed with up to 5000 per stage, about 4x its weight, and its hidden driver ran on to the bottom while held.
      - The stage drives are `Target` drives: they reach their target in ONE step with up to their force limit. Stiffness and damping do nothing.
      - So a blocked lift does not lag: it lifts the robot (v2 put its own weight, 960, on a scale).
    - Tried and dropped: a lower force limit alone, a rim lip on the cups, a wider floor in the cup's waist. None changed it.
  - Connor picked all three fixes:
    - Pieces `ContinuousSpeculative` with 12/2 solver iterations (`GamePiece`).
      - `TunePiecePhysics` saves the mode. `MinHeightClamp.Awake` sets the iterations: Unity does not save them.
      - 24/4 holds tighter but brings the sticky tower back.
      - Probe: a cup pressed onto a cup ends 0.15 deep, not 1.7; a pin into a cup 0.17, not 1.6. 72 drops: 0 clipped, 6 crooked (was 1).
    - `CascadeLift` stalls when lowered onto something:
      - Caught when the bars fall 1.5 steps behind their targets, or the top bar comes down less than a quarter of what it was told for a step.
      - "A step" is how far the targets moved that step, not one step of the input: slowing from full speed to 0.3 (the AI does, for the last unit) leaves the bars a full-speed step behind for one step, and that read as stopped.
      - Then the driver is put where the lift is and blocked from going down (`MotorActuator.Block`). The lower bars hold. The top bar holds up its weight but `stallPush` (50).
      - Pressing up, or the top bar dropping 0.1 (what it rested on has gone), gives the lift back to the driver, put where the lift is again.
      - Lowering, the top bar's force is capped at its weight + 600 x its mass. Blocked, it gives way instead of lifting the robot.
      - `StallPush` is a constant, not a field: robot scripts' saved shape is pinned (`RobotBundleValidation`), and a field also re-stamps the home showcases.
    - Both cascade robots get it (v2 and v3).
  - Checks:
    - `LiftStallValidation` (new, edit mode, in `validate-all.sh`, 22 checks): v2 and v3 lower onto a spring scale under the top bar.
      - Lowering freely never stalls: full speed (1.00 s, as before), 0.3, and full speed slowing to 0.3 halfway. Landing peak 434 / 738, robot shoved 0.001 / 0.006.
      - Held down it presses 43 / 42; let go, the same. Pressed up, it rises in 0.02 s. Scale gone, it carries on down in 0.56 s with no jump up.
    - `LiftMotionValidation` is GREEN for the first time: v2 lowers at 1.7 deg/s against 1.6 raising (was 3.2), v3 at 21.1 (was 22.8).
    - `PhysicalScoringValidation` claim 0 checks the new mode and the iterations as Play gives them. `MatchPlaySession` checks them in Play, the dropped match load included.
    - 11 mutants of the stall, all caught (no stall; full force while stalled; weight the wrong way; driver not blocked / not synced / hold not resynced; never resumes; no told-down guard; 1-step lag allowance; lag judged by the input alone; no lowering cap).
  - Full suite (12-08): the 10 known reds less two: `FieldAtRest` LiteScene and `LiftMotion` are GREEN. New reds found and fixed:
    - `RobotBundle` + `HomeScene`: the stall push was first a saved field. Now a constant; both green.
    - `AiScoreSession` (19 of 49): the slowing-down false stall above. Fixed; no stall fires in its scores.
    - `AiScoreSession` (1 of 49, pieces Speculative only): the "cup put in its place" control has the AI's cup crash onto another cup, and that now shoves the central goal's pin out too. The next test assumed the pin was still there. The test now puts the pin back (a fixture claim); 50 of 50.
  - Still red, for Connor: `MatchLoadValidation` 1 of 218.
    - BlueSouth, blue-up pin in a clear-up cup: after 3 s the cup leans 45 (at most 35), the pin 0.27 off the cup's axis (at most 0.25), still 0.86 inside.
    - Every other setting tried breaks some one load too (Dynamic 12/2 topples a RedSouth stack; Speculative 6/1 and 24/4 others). The loads stood only under Dynamic 6/1.
    - BlueSouth is in 3 of the 4 failure sets, and its lone cup leans 30 where the others lean 0 to 23.
    - Test fix on the way: the check now wakes a spawned load (in edit mode it ran Unity's default iterations, which Play never does).
  - **Step 5 — Connor's last three** (12-08, after `e6a8723`: "its all good. last thing is..."):
    - **"The cups and pins clip into each other and stick, so the entire chain gets dragged"** (his answer: while scoring).
      - Measured (`ScoringFeelProbe`, new, edit mode, asserts nothing): tap out one piece, wait, lift with the other still held.
        - The dropped piece passes through its robot for at most 1 s. It was still inside the rollers when that ran out.
        - The robot turned solid inside it, hooked it, and carried it up 2.4 with the goal's pin it was pressed 0.08 to 0.1 into.
      - Fix (`IntakePull`): past the 1 s, each robot part is switched back on only once it and the piece are apart.
        - The held stack's solid copies: same rule. A piece stays passing through them until it is clear (`HeldPieceProxies.Overlaps`).
      - Now: the goal's pin rises 0.000, the cup 0.006.
    - **"The second mouth of v3 grabs the stuff under it even when it's clearly above it"** (his pick: only what is in its rollers).
      - v3's scoring mouth box was stretched on 09-14 to reach the floor intake's stack. Any part touching it was grabbed: measured from 2.31 under the hold point.
      - Fix: an intake that lets go to score (`reverseDropsInPlace`, only v3's `Intake2Mouth`) takes a loose piece only with its CENTRE inside the box.
        - Taking pieces from the floor intake is unchanged.
      - Also: a loose piece in the mouth passes through the held stack only while the intake is pulling and could take it.
        - Before, every piece touching that long box was a ghost to the stack being lowered onto it.
    - **"Scoring isn't accurate when the tower is slightly leaning or pins not perfectly in the cup"**.
      - Measured: a 9 degree lean lost the top pieces; a pin pushed 0.3 into its cup, or a cup clipped 0.16 across its pin, was not counted.
      - Fix (`GoalStack`): each piece is read against the piece under it, along THAT piece's own axis (the pocket keeps the goal's).
        - Up to 0.5 deeper than nested counts (pushed in; 0.39 seen). Across: 0.25 of a piece's axis (the rim is 0.29); the pocket keeps 0.15.
        - `TryGetSeat` still gives the place on the GOAL's axis. Tried along the top piece's: a leaning top moved the AI's aim 0.05 out, past its 0.12, and it ended OffTarget.
    - Not fixed: lowered at stall, the rigid held stack still presses 0.07 to 0.10 into the goal's pin. That is the clip he sees; it no longer drags anything or spoils the count.
    - Checks:
      - `ScoringFeelValidation` (new, edit mode, in `validate-all.sh`, 10 checks): the real v3 at the central goal.
        - Lowered with the intake idle: the held copies are never muted against the goal's pin.
        - Let go as the AI does: all three counted. Tap, wait, lift: nothing rises over 0.15.
        - The empty scoring mouth just touching the top piece takes nothing; with its centre inside, at once.
        - A cup let go inside a held copy stays passing through it past its half second, until clear.
      - `ScoringDropValidation`: the 1 s cap claim rewritten (a part not touched turns back on; the roller it is inside waits). 24 checks.
      - `PhysicalScoringValidation` 161: a tower bent 8 degrees at two joints, a pin 0.3 into its cup and a pin 0.2 across it are counted.
        - Checked last, on the five-stack: moving pieces and putting them back changes later simulations by more than claim 4's 0.02 allows.
      - 8 mutants, all caught.
- **Slice 3a: what the goal task plans with** (12-09, `AiPieceProbe`, a probe: it changes nothing in the game).
  - How to run it:
    - census: `-batchmode -quit -executeMethod AiPieceProbe.RunBatchCensus`;
    - the flip map: `-batchmode -nographics -executeMethod AiPieceProbe.RunBatch -aiPlayOut <file>`.
  - The field (SampleScene: 37 pins, 36 cups, 9 goals):
    - 17 pins are yellow at both ends: 5 on the neutral and Midfield goals, 12 standing in cups. Which way up doesn't matter.
    - 4 pins are red at one end and blue at the other, standing in cups. Which way up decides which alliance gets the 5.
    - 16 pins are yellow at one end and red or blue at the other, lying on the floor. Which way up decides 5 (colour up) or 10 to whoever owns yellow.
    - All 36 cups stand: 24 opaque half up, 12 opaque half down.
    - The 4 alliance goals start empty. The 4 neutral goals and the Midfield goal start with one yellow pin each.
    - All 4 Toggles start yellow (unset), so nobody owns yellow until a Toggle is set.
  - Pins go through v3 as cups do: 10 of 10 picked up (0.5 to 3.9 s from close by) and scored (8.7 to 13.2 s), 5 ways each.
  - **The flip map: the end that is AHEAD in the scoring intake lands DOWN on the goal.**
    - Standing: the top end lands down. v3 always turns a standing piece over (as Connor's real one does with cups).
    - Lying: the end AWAY from the robot as it picks the piece up lands down; the end nearest it lands up.
      - So the AI picks which end of a lying piece ends up on top, by which end it comes in from.
    - Lying across its path: either way (the pin went one way, the cup the other). Come in along a lying piece, never across it.
- **Slice 3b: what a piece is worth** (12-09, `AI/AiGoalValue.cs`, arithmetic only, no scene).
  - `OfAdding(stack, piece, yellowOwner, us)`: the goal scored as it is and again with the piece on top.
    - Both by `MatchRules.ScoreGoal`, the scoreboard's own sums. There is no second copy of the rules.
    - Gives `Ours` (points it gains us), `Theirs` (points it takes from them), `Net` (the two added) and `Yellow` (yellow halves it adds, owned or not).
    - The caller reads the goal with `PieceHalves.ReadGoal` and works out who owns its yellow, as `MatchScoreboard` does.
    - A goal with a piece on it not yet in its place reads as the stack below that piece. So wait for a goal to settle, or leave it alone.
  - `Best(stack, read, lying, ...)`: the most a floor piece is worth there, and the way up it must land (the 3a flip map).
    - Read the piece along the way it will travel: up for a standing piece, along its length for a lying one.
    - Standing: it lands turned over (`TurnedOver`), the only way.
    - Lying: whichever way up is worth more. A tie goes to the way with more yellow showing, for a Toggle to make 10.
    - To land a lying piece as `landsAs`, come in so the end that is lower in `landsAs` is the FAR end.
  - `MayScoreOn(goalName, us)`: own alliance goal, neutral goals and the Midfield goal; never the other alliance's (SG9).
    - By name: the field calls its goals `GoalRed*`, `GoalBlue*` and `GoalNeutral*`.
  - Worth knowing, from the worked examples:
    - An opaque-down cup on THEIR pin takes their points away: 5 for a colour half, 10 for a yellow half they own.
    - The same cup on OUR yellow costs us 10. A standing opaque-up cup always lands opaque-down, so it does this.
  - Checked by `AiGoalValueValidation` (edit mode, in `validate-all.sh`): 61 checks, 6 mutants all caught.
    - Every expected value is worked out by hand from the manual's rules, never by calling `ScoreGoal` again.
    - It also checks that every goal on both fields is named one of the three ways (full field: 2 red, 2 blue, 5 neutral).
- **Slice 3c: the goal task** (12-10, `AI/AiGoalTask.cs` + `AI/AiGoalChoice.cs`). Off until `Begin()`. `AiRobot.MakeAi` adds it.
  - What it does, over and over:
    1. Reads the field: every goal's stack and who owns its yellow, and every piece loose on the floor.
    2. Chooses the piece and goal worth the most points a second (`AiGoalChoice.Choose`, pure arithmetic).
    3. Picks the piece up (`AiPickup`), scores it (`AiScore`), and chooses again.
  - How it counts seconds:
    - Route lengths come from `AiNavGrid.Flood`: one flood from the robot, and one from each goal it may use. No A* run per piece.
    - Route over `routeSpeed` (6 units/s), plus `pickupSeconds` (3) and `scoreSeconds` (9).
    - Measured on the lite field: a cup trip guessed 17.7 s took 15.5; a pin trip guessed 21.0 took 19.2. Slightly pessimistic, left as is.
  - How it values pieces:
    - A pin by `AiGoalValue`: what it adds on that goal, landed the way the 3a flip map says.
    - A cup is worth 0 on its own. It is ranked together with the best pin it makes room for: (both points) / (both trips).
      - Without that, no cup would ever be chosen, and a goal with a pin on top would be dead for good.
    - Never a goal SG9 forbids (`AiGoalValue.MayScoreOn`).
  - Which way up:
    - A standing piece lands turned over, the only way.
    - A lying piece: it comes in along its length from the end that is to land UP. `AiPickup.PickUp(piece, along)` drives to a spot back down that line first.
  - Which pieces it leaves:
    - Pieces on a goal, carried, off the floor, leaning, or stacked on another piece.
    - A piece with another piece in the path of the intake's mouth ("the clear way"). The intake would swallow that one first and miss.
      - So the cup in a ring of four lying pins waits until a side of the ring is clear.
    - Pieces it cannot get its mouth to: the three cups 0.42 units from the lite field's west wall are never chosen.
  - Too close to turn by: it backs off STRAIGHT first, out of the circle its corners sweep (3.36 units, plus `turnMargin` 0.7).
    - Whichever way is clear: its tail is usually against the goal it just scored on, so then it goes forward.
    - The same before it sets off for a goal it is too near.
  - Tries again:
    - A missed pickup: goes again, 3 goes, then leaves that piece alone.
      - A miss leaves the piece inside the circle its corners sweep, so each new go backs straight off first (see above).
    - Stuck or no route to a piece: leaves the piece alone.
    - A missed or off-target score: chooses again from where the piece fell. 2 misses on one goal: leaves that goal alone.
    - "Alone" lasts 30 s, or until the piece is moved 1 unit.
    - Holding something worth nothing anywhere: puts it on a goal where it is worth 0, or else runs its intakes out where it stands. Put down twice, a piece is left alone.
  - Waits for `AiScore` to finish leaving the goal and stowing.
    - `AiScore.Cancel` does nothing once it is leaving, and it is still driving the robot then.
    - A pickup started then was fighting it for the wheels, and called a miss in 0.15 s (found 12-10).
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot (On Its Own). The spawner's `playOnItsOwn` box. Do not save the scene.
  - Checked by `AiGoalTaskValidation` (edit mode, in `validate-all.sh`): 43 checks, 11 mutants all caught.
    - Floods against hand-worked costs, the way-in strip against boxes, and 20 worked choices (SG9, ties, lying both ways, cup pairs, held pieces).
  - Checked by `AiGoalTaskSessionValidation` (a real Play session on the lite field, in `validate-all.sh`): 21 claims, 8 mutants all caught.
    - Each by the claim it targets, except the clear-way rule off: the ring cup is chosen, the intake comes back Full, and nothing is scored.
    - On its own, for blue: Cup1 then a pin on it, on the central goal. Both landed the way it said. The scoreboard counted the blue half.
    - It never went to the red goal, though an empty goal is the cheapest place for a pin.
    - A cup 2.6 units beside it: backed off 3.3, picked it up, pushed 0.16. CONTROL with no room asked for: knocked 2.25 to 2.44 units.
    - Its floor intake made deaf: 3 goes at the pin, backing straight off 3.0 between, then another pin.
    - Begun again while the scorer was still leaving: it waited 3.0 s for it.
  - Not done or not seen:
    - On the lite field it runs out of work after 2 scores: pins cannot go on pins, and the free cups are against the wall or in the ring.
    - Not run on the full field.
    - Choosing the goal again after the handover (when the landing can be read): written, never needed in a run.
    - Two pieces held at once: not run.
  - Seen in mutant runs, `AiScore`'s, not the task's (12-10, once each):
    - A pin onto the EMPTY red south goal: Missed. Blue never goes there (SG9), but a red AI would.
    - A pin reported Missed on the central goal, though the goal read it in its place afterwards. The task then counts a miss on that goal.

- **Slice 3d: the Toggle task** (12-10, `AI/AiToggleTask.cs`). Off until `Begin()`. `AiRobot.MakeAi` adds it.
  - Measured first (`AiToggleProbe`, no game change):
    - Every Toggle (SampleScene's 4, LiteScene's 1): axle 3.35 above the floor; the prism reaches 0.30 into the field, the wall under it 0.31.
    - v3 strikes it with its NOSE. The top of its front is 3.3 high and meets the Toggle at axle height, the same moment its front meets the wall.
    - Its tail cannot: the tail is lower, and the wall stops it at 1.2 high. 5 of 5 tail strikes never touched it.
    - Square on and 30 degrees off: one face. 60 degrees off: the wall stops it first.
    - Every nose strike, 2 to 6 units/s, turned it exactly one face (118 degrees), always the same way.
      - The top goes away from the field, so the face looking DOWN into the field comes up.
      - North and East: Yellow, Red, Blue, Yellow. South and West: Yellow, Blue, Red, Yellow.
      - So from the yellow start, red is 1 strike away on North and East and 2 on South and West. Blue is the other way round.
  - What one is worth: `AiGoalValue.OfOwning`, the scoreboard's own sums.
    - 10 for each Scored yellow half in that quadrant's goals we do not own; 20 when the other alliance owned it.
  - Seconds: the route to the spot in front of it over `routeSpeed`, plus `lineUpSeconds` (2), plus `strikeSeconds` (4) a strike.
    - Measured on the lite field: guessed 13.1 s, took 8.8; guessed 10.2, took 9.2.
  - What it does:
    1. Chooses the Toggle worth the most points a second (`AiToggleTask.Choose`). Never one worth nothing, already ours, or left alone.
    2. Drives to a spot square in front of the Toggle's middle, `runUp` (2.5) clear of the wall, and turns its nose to it.
    3. Strikes: rolls straight at it at `strikeSpeed` (3) until it turns, or the wall stops the robot.
    4. Backs straight off 2 units. A Toggle a robot touches is not set (SC4), so it never reads one it is touching.
    5. Reads it. Ours: done. Not ours: strikes again. 2 strikes that do not turn it, and it is left alone for 30 s.
    6. With nothing worth a trip it looks again every second. A Toggle turned back is worth something again, and it goes back.
  - It moves the robot only through `AiDriver` (DriveTo, Swing, Reach).
  - New and read-only: `ToggleReading.Facing` and `LookingDown`, the face looking a given way.
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot (Toggles). The spawner's `setToggles` box. Do not save the scene.
    - On the lite field it sets North to blue in 2 strikes, then waits.
  - Checked by `AiToggleTaskValidation` (edit mode, in `validate-all.sh`): 38 checks, 11 mutants all caught.
    - Worth: 11 worked examples by hand. Strikes: 7. Choice: 8. The faces of SampleScene's 4 Toggles. Wiring.
  - Checked by `AiToggleTaskSessionValidation` (a real Play session on the lite field, in `validate-all.sh`): 13 claims, 8 mutants all caught.
    - "Struck no more" has two guards in the code: it stops once it reads ours, and it never strikes a Toggle already showing ours. The mutant with both off was caught (3 more turns).
    - Set North to blue in the 2 strikes it reckoned (yellow, red, blue). The scoreboard gave blue the North goal's yellow half. No third strike.
    - Turned back to yellow by the test: it went back and set it again.
    - Held still (kinematic): 2 misses, then left alone, and it did not go back.
    - No yellow on the North goal: worth nothing, and it did not go.
  - Not done or not seen:
    - Choosing between this and the goal task: 3g.
    - Other robots near the Toggle, or a goal or piece on the spot it strikes from.
    - Not run on the full field (4 Toggles).
    - Only v3's nose was measured. Another robot (v2 has side arms) may turn it the other way.

- **Slice 3e: the matchload task** (12-10, `AI/AiLoadTask.cs`). Off until `Begin()`. `AiRobot.MakeAi` adds it.
  - Measured first (`AiMatchLoadProbe`, no game change; not in `validate-all.sh`):
    - Taking it: park nose-in under the loader, floor intake running, and have the load dropped from the manual height (the Match Load button's way).
      - Every one of the 12 loads, each kind once, was caught whole, 0.25 to 0.5 s after the drop. About 1 drop in 20 catches only 1 of a stack's 2.
      - Driving into a load already standing at the loader's foot took only one piece of a stack, 4 times in 5.
      - Parked, the middle of v3's wheels is 2.40 from the wall.
    - Every load turns over on its way through the robot: its top piece lands first, each piece's top half down. 24 of 24 pieces, read as they hung over the goal.
      - In the scoring intake that reads as: slot 0 lands first, each piece's half AHEAD goes down. The same rule as 3a.
    - Which loads stay on a goal (lite field):

      | Load | Onto | Result |
      |---|---|---|
      | Stack, pin at the bottom (lands its cup first) | a pin | 27 of 30 (probe 9 of 9, sessions 18 of 21); the 3 misses were the pin, the cup stayed |
      | Cup alone | a pin | 5 of 5 |
      | Pin alone | the empty pocket | 8 of 11 (the rest bounce back out) |
      | Stack, cup at the bottom (lands its pin first) | anywhere | 0 of 9 (the cup falls off the pin's tip) |

      - Holding the lift still while letting go, and letting go one piece at a time, did not save the cup-bottom stacks (1 of 5, 2 of 6). Those changes went.
      - A pin alone onto a cup was not measured on its own.
    - On the full field the gate stayed DOWN for the AI: 0 of 2 loads. The loader only answered to robots tagged "Player", and the AI robot is untagged on purpose.
      - Tagged, it got 2 of 2. So the gate now rises for any robot (below).
  - Game change, `MatchLoaderController`:
    - The gate rises for any robot on the tape (`AnyRobotOnTape`), and drops when the last one leaves.
    - `RobotOnTape` and `CanManualSpawn` (the player's Match Load button) still count the player's robot only. Automatic matchloading still spawns for the player only.
    - `RequestSpawn(kind)`: the AI's human player drops the kind asked for, from the manual height. Refused with no robot on the tape or a load still in the loader.
    - The player's own choice (`MatchLoadSettings`) is left alone.
  - What it may choose (`AiLoadTask.Candidates`): a pin alone either way up, a cup alone either way up, the four stacks with the pin at the bottom. Never a cup-bottom stack.
  - Where it lands (`AiLoadTask.Lands`): the load turned over, the top piece first. `AiLoadTask.Goes`: a pin into the empty pocket or a cup, a cup onto a pin.
  - What a load is worth: `AiGoalValue.OfAdding` with several pieces landing in order. The scoreboard's own sums.
    - Times how often it stays (`MissesOf`): a pin into the empty pocket misses 3 in 11, a stack onto a pin 3 in 30, a cup alone 0 (of 5).
  - Seconds: the route to the loader and on to the goal over `routeSpeed`, plus `loadSeconds` (7) and `scoreSeconds` (9).
    - Measured on the lite field: about 19 s a load, start to scored.
  - What it does:
    1. Chooses the (loader of ours, load, goal) worth the most points a second (`AiLoadTask.Choose`). Only goals it may score on.
    2. Drives to a spot square in front of the loader, its floor intake's mouth 4.5 short of the spawn point, and turns the mouth to it.
    3. Rolls in at 2 units/s until the loader stops it (no 0.02 of movement for 0.4 s). Stands 0.4 s.
    4. Floor intake on, asks the loader for the load, waits until it holds it all (or 3 s).
    5. Backs straight off 3 units. Hands the load to the scoring intake.
    6. Reads what it ACTUALLY holds, the way it will land, and picks the goal for that: the one it chose if that still takes it.
    7. Scores it (`AiScore`). Then chooses again.
    - A loader that will not drop, or a take that catches nothing: that loader is left alone for 30 s. A goal it missed: that goal.
    - Holding something already: it scores that first.
    - Parked, it can pick up a load an earlier visit did not catch (lying at the loader's foot). Then it takes that and asks for nothing.
  - It moves the robot only through `AiDriver` (DriveTo, Swing, Reach), and its intakes only through their motors.
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot (Match Loads). The spawner's `loadMatchLoads` box. Do not save the scene.
    - On the lite field it takes "pin colour up, cup grey up, pin at the bottom" to the red goal, again and again.
  - Checked by `AiLoadTaskValidation` (edit mode, in `validate-all.sh`): 70 checks, 11 mutants all caught.
    - Landing for 14 loads, written out by hand. Goes: 9. Misses: 5. Candidates. Worth: 16 worked by hand. Choice: 8. Every loader on both scenes. Wiring.
  - Checked by `AiLoadTaskSessionValidation` (a real Play session on the lite field, AI red, in `validate-all.sh`): 28 claims when no load falls off by itself, 9 mutants all caught. About 100 s.
    - The test drops a red and yellow pin into the red goal first, so no load it may choose is a pin into the empty pocket.
      - A field pin dropped in by the test rests 0.88 to 0.93 up, not the 0.85 of the field's own pins and of pins `AiScore` drops in. Noted, not claimed: loads stayed on it as often as anywhere.
    - Loads until 2 have scored, at most 4 (some fall off, as measured). Every load: a candidate for an allowed goal; the gate rose (2.80) for the untagged AI; the loader dropped exactly the load it chose; those very pieces caught (0.30 to 0.39 s); held what `Lands` predicted; what it reckoned is the scoreboard's sums.
    - A load it scored: the goal holds what it held plus that landing, and the scoreboard counts those halves. A load that fell off: the goal does not, and it left that goal alone.
    - A load that cannot stay: the test takes the goal's top piece away as the load is lowered. AiScore says it did not stay; the task leaves that goal alone and chooses another.
      - Without it the miss path is seen only by chance: the mutant that calls every load scored survived until it was added.
    - Passed its last 5 runs, 12-10 (3 before the forced miss was added, 2 after).
    - The player's Match Load button was never offered all session.
    - Switched to blue (no blue loader on the lite field): it says so and does not move.
  - Not done or not seen:
    - Choosing between this and the other tasks: 3g.
    - Another robot at the loader. Two AI robots sharing one.
    - Not run on the full field by the task (the probe got 2 of 2 there once tagged, before the gate change).
    - The match rules on match loads beyond "its own alliance's loader".
    - Cup-bottom stacks: v3 cannot score them (0 of 9). A pin alone into the empty pocket misses 3 in 11, a stack's pin 3 in 30; that is `AiScore`'s letting go, and the goal task has the first too.

- **Slice 3f: the block task** (12-11, `AI/AiBlockTask.cs`). Off until `Begin()`. `AiRobot.MakeAi` adds it.
  - Measured first (`AiBlockProbe`, no game change; not in `validate-all.sh`). Two v3s on the lite field:
    - Driven into flat out for 3 s:
      - Parked side-on: shoved 10.9 (six omni wheels do not hold sideways).
      - Parked nose-on, braked: spun 105 degrees out of the way.
      - Nose-on and driving back: held, and pushed the other 0.8 back.
      - So it faces the opponent and drives back while they touch. Braking is not blocking.
    - `AiScore` lowers with the middle of the wheels 2.33 from the goal's axis, facing out, after lining up 5.3 out.
      - A robot parked where it stands to score (broadside or nose-out): the scorer never lowered, and gave up stuck after 8.5 and 9.1 s. Unblocked it scored in 11.3 s.
  - The rules it keeps, from the public manual v1.1 (`content.vexrobotics.com`; Connor's copy is v2.1):
    - SG9: never covers the opponent's alliance goal. An opponent heading there is left alone.
    - SG13: an opponent partly in its own Load Zone is left alone, and it never guards from inside one. A Load Zone is the loader's tape out to the walls.
    - GG17, Holding:
      - The count runs until the two are a tile (2 ft) apart, or either has moved a tile. "Holding only becomes a Violation if a referee exceeds a three-count before the Robots separate."
      - It counts only Pinning: touching a robot whose way out is shut. A robot drives along its length, so its way out is its END away from us. Something fixed against that end pins it; a wall along its side does not.
      - **Two readings for Connor to confirm:** that Pinning means this, and the strict count (it runs on after touching stops).
      - Touching a pinned robot, it does not drive into it. At `holdLimit` (1 s) it backs off a tile and a unit at 12 units/s, along the clearest of 7 ways. It then leaves that robot alone for 5 s.
    - SG10: it pushes only from between the opponent and the goal, so it never pushes anyone into a goal.
    - SG7 (no defence in autonomous): the game has no autonomous period yet.
  - What it does:
    1. Looks every 0.5 s for a robot of the other alliance carrying a piece.
    2. Guesses the goal it is heading for: the goals that piece is worth something on, the nearest along its way (`HeadingCost`). A goal already guessed is kept until another is clearly nearer.
    3. Worth: what the pieces it carries would do on that goal for THEM (`WorthOfLoad`), the bottom one first, each the better way up: the best of landing the first, the first two, and so on (a piece that does not nest adds nothing, and nothing above it does). Points a second: `Option.Rate`, for 3g.
       - 12-12: it priced only the first piece. Every neutral goal starts with a yellow pin, so a cup then a pin read 0 (the cup) and nothing was ever worth blocking. Both orders are tried, since which intake lets go first is not known.
    4. Stands 4.5 out from the goal's axis on the line to the opponent, tail to the goal, nose to the opponent (`GuardSpot`).
    5. Drives there (A* while far, `Reach` close in), then turns its nose to the opponent.
    6. Shoved 0.3 back off its spot towards the goal, it drives into the opponent flat out until back on the spot. Never further on purpose.
    - A block ends when the opponent puts its piece down, goes into its Load Zone, turns for its own alliance goal, or is too near its goal to get between.
  - It moves the robot only through `AiDriver`. Game changes: read-only `ClawGrab.HeldPieces`, `MatchLoadTrigger.Loader`; `AiDriver.TryGetLocalBounds` made internal.
  - To watch it: Tools > RoboSim > AI > Add Test AI Robot (Whole Match). The Blocks item now starts following on purpose (below).
  - Checked by `AiBlockTaskValidation` (edit mode, in `validate-all.sh`): 88 checks. 16 mutants all caught (12-11); 12-13's 6 all caught (2 on the whole load, 4 on `PushMeetsFixed`).
    - A third whole-load mutant (no nesting check) survived: `ScoreGoal` already stops at a piece that does not nest, so the check was taken out.
    - Heading guesses (13), guard spot (4), touching (6 gaps), the Holding count (11 steps), worth (8 single pieces and 5 loads, by hand), points a second, both scenes' guarded goals and Load Zones, wiring.
    - The whole load in `Assess` (both orders, up to the first piece it cannot read) is not run by a session: no session gives an opponent two pieces.
    - Touching includes a square turned 45 degrees off another's corner: only its own sides show the 0.70 gap.
    - Pinning against the lite field's real walls:

      | A v3 (2.71 each way along, 1.79 across) | Pinned? |
      |---|---|
      | Tail on the east wall, the blocker at its nose | yes |
      | Tail a third of a unit off the wall | no |
      | Its side along the south wall, driving into the blocker | no |
      | Nosed into the south wall, the blocker behind it | yes |
      | In the open | no |

  - Checked by `AiBlockTaskSessionValidation` (a real Play session on the lite field, in `validate-all.sh`): 23 claims, 14 mutants all caught. About 220 s. Passed its last 4 runs (12-11).
    - The mutants ran before the Pinning test moved into a static `WayOutShut` (no change in what it does); the session passed twice after.
    - The test's AI blue is the blocker. A second AI robot, red, is the attacker, carrying a red and yellow pin.
    - Unblocked, the attacker scored on the north goal in 11.4 s.
    - Blocked: the blocker named it and the goal, and got between, nose to it, in 3.4 s. The attacker never lowered; it gave up stuck after 10.3 to 10.5 s.
    - Shoved head-on, flat out, 3 s: it pushed back and drove the attacker 2.2 back, turning 15 degrees. No Holding count.
    - The attacker backed onto the east wall: a count started, it stood, backed off at 1.0 s (turned 30 to 60 degrees: the goal was straight behind), and the count ended at 1.9 to 2.1 s. It did not touch it again in the next 4.5 s.
    - Sent to its own alliance goal: left alone, never nearer than 15. Parked in its Load Zone carrying: left alone, never touched.
    - The player's robot, carrying nothing, was never named.
  - Bugs the session caught (all fixed before it passed):
    - It pushed on every touch. On the spot the noses are only 0.54 apart, so turning its nose swung a corner into a parked attacker. It pushed, came off the spot, backed up, pushed again, for 22 s.
    - The Holding count ran 10 s: backing straight off, it backed into the goal it guards (always behind it), never got a tile away, and the count never ended.
    - A wall along the attacker's side read as pinning it. The footprint came from axis-aligned world bounds: 2.34 a side at 11 degrees instead of 1.80.
  - Not done or not seen:
    - The points a second uses `blockSeconds` (10) and `blockOdds` (0.5), still placeholders: 3g's chooser uses them as they are. Against an AI attacker a block lasted about 10 s and stopped 1 of 1; against a person, not measured.
    - A shove that glances off its nose. From near the south wall, every time (6 runs): the attacker slid along the wall (it gave 2.0), or veered off with the blocker pushing after it (6.8, spun 138 degrees) until SG9 ended the block.
    - Two opponents at once. A person driving (only an AI attacker was tried). Trapping (only Pinning is counted). The full field.

- **Slice 3g: the chooser** (12-12, `AI/AiChooser.cs`). Off until `Begin()`. `AiRobot.MakeAi` adds it.
  - Plays a whole match for one robot: asks the four tasks what each is worth, runs the best, asks again.
  - Every task answers the same questions (`AiChooser.ITask`):
    - `Price()`: its best option now, in points a second. The same reading of the field as its own Decide, with nothing done.
    - `MayStop`: stopping it now leaves nothing half done (each task's `MayStopIn`, state by state).
    - `Begin(forget)`: started again in a match, it keeps what failed it.
  - Measured first (`AiChooserProbe`, no game change; not in `validate-all.sh`):
    - Asking costs (Mac editor, ms a call after the first):
      - Lite field: goal 4, Toggle 1.4, match load 0.05, block 1.5.
      - Full field: goal 15-47, Toggle 2.6-10, match load 11-38, block 3-7 (two runs, a busy machine in one).
      - Inside a price: re-reading the loose pieces 1.7-2.5, one route flood 1.0-1.5; the goal task floods from every goal it may use.
    - Asking all four every 0.5 s cost 52 ms a look, 99 at worst, on the full field.
    - So it asks ONE task a physics step: block every 0.5 s (an opponent picks things up at any moment), the other three every 2 s.
      - Full field after: 7.4 ms a price on average, 33 ms the worst step (a goal price), at most once every 2 s.
    - The drive to the Midfield: reckoned 1.9-2.1 s, took 1.6-1.9 s.
  - The loop:
    - Ask (as above). When the running task runs out of things to do, ask all four again before choosing.
    - Choose the best rate; the task it is doing counts `keepBonus` (30%) more, so near-equal tasks do not take turns.
    - Never stop a task halfway: a strike, rolling in under a loader through to the score, a score once AiScore has it, backing off a held robot (GG17).
  - The end of the match (match clock running):
    - Parking is worth 8 (SC6) plus the Midfield goal's yellow when one more of ours makes us the alliance with more robots there.
    - It parks once there is no longer time for the next trip AND the drive to the Midfield after it, unless that one trip still fits and is worth more.
    - With nothing to do it waits, and sets off when the drive and `parkMargin` (3 s) are left.
    - Parked, it stays; pushed out, it drives back in.
  - The buzzer now switches off the chooser and all four tasks too (`MatchClock.Buzz`).
  - Full field, one blue robot, a 75 s match: all four Toggles (S, W, N, E) by 44 s, one match load, then parked with 11 s left (the next load did not fit). Blue 68.
  - Test fixture: spawner `playWholeMatch`, menu "Add Test AI Robot (Whole Match)" (blue). The menus now set one way of playing at a time (`AddTestAiRobot.OnlyMode`).
  - Checks: `AiChooserValidation` (edit mode, 84) and `AiChooserSessionValidation` (Play session, LiteScene, 19 claims, green twice), both in `validate-all.sh`.
  - Mutation tested (12-12): 33 mutants (17 edit-mode, 9 chooser-session, 7 pin-session), 31 caught.
    - `S-no-bonus` survived the session (no near-tie on the lite field). The edit-mode check catches it.
    - `S-parked-anywhere` survived. It is equivalent: a robot that thinks it parked outside the Midfield is caught by `Parked`, which drives it back in.
  - The session caught two of its own staging mistakes and one chooser bug:
    - An attacker crossing the lite field to its Load Zone knocked Cup1 out of play: it now spawns in that Load Zone.
    - Emptying the north goal for the attacker's pin handed blue its own 5-point pin, and scoring it (0.22 a second) rightly beat blocking a 5-point pin (0.19). The attacker now carries a cup that would hide blue's yellow (10 to block).
    - BUG, fixed: the goal task ranks a cup with the pin that follows it, but its offer carried the cup's own points, 0, and the chooser threw it away. The offer is now the pair's points and seconds.
- **Pinning on purpose: a test mode to watch and record** (12-12, Connor: "i kind of want the opponent to temporarily intentionally pin me against wall. i want to be able to record it").
  - `AiBlockTask.pinOnPurpose`. Not something the chooser picks.
  - The nearest opponent, carrying or not, is pushed nose first, square into the nearest perimeter wall.
  - Held there `pinSeconds` (1.3) from when its nearest side is within 0.4 of the wall, whichever side. 3f's Pinning reading would never fire on a robot pushed broadside.
  - Then backed a tile and a unit off, hands off 5 s, and again.
  - Measured: backing a tile off a robot against a wall takes 1.45 s, so 1.3 s gets a tile away inside the 3-count. Past about 1.5 s it would be a Holding violation in a match.
  - To record it: Tools > RoboSim > AI > Add Test AI Robot (Pins You). Pin Seconds is on the spawner. Do not save the scene.
  - Checked by `AiPinSessionValidation` (in `validate-all.sh`, 8 claims): a red robot parked broadside 2.5 off the north wall. Pushed there in 2.6 s, held 1.31 s, a tile away 2.80 s after it was first against the wall, hands off, pinned again. All 7 of its mutants caught.
  - Connor deferred the two 3f rule readings (Pinning, the strict count): "deal with pinning and holding later".

- **Following on purpose: a test mode** (12-12, Connor: "make it constant so that once it starts it always pushes against me and just follows me around. Also i want to do it on main field").
  - `AiBlockTask.followOnPurpose`, set by the spawner's Block Opponents box (Add Test AI Robot (Blocks)). Not something the chooser picks.
  - The nearest opponent at the start, then that one for good, carrying or not.
  - Where it stands: nose to the opponent, on the line to the goal it is heading for (the nearest it may guard, along its way).
    - That spot blocked by something fixed (the goal itself, or another goal in between): the nearest clear spot round the opponent, up to 60 degrees either way, the side it took last time first. A push from there still takes the opponent away from the goal.
    - Any other robot there (a partner, the player's parked robot) counts as in the way too, every robot but the one it follows.
    - No clear spot at all: it follows a tile off and says so.
    - Behind the opponent: it goes round to the front first, clear of it, on its own side.
    - Not nose to it yet: it turns a little further out on the same line, where nothing it carries sweeps into the opponent (its farthest corner, 3.36 on v3, less its nose, plus 0.6), then drives in.
    - Near the opponent it drives straight, unless something fixed is in the way; then it plans a route.
  - In front of the opponent and nose to it: drives into it flat out, all the time. In the open it never stops (pushing a robot that can back away is not Holding).
  - The rules it keeps, and nothing else stops it:
    - GG17: anything fixed on the face the push meets, end or side, counts here (`PushMeetsFixed`, wider than the Pinning reading, which counts only the far end). It stands, backs a tile off after 1 s, follows a tile off for 5 s, then comes again.
    - The back-off (every block mode, not only this one): straight back along its own length when that is within 45 degrees of away, aimed 3 past the point so it is not braking as it crosses the tile. The count ends once it has moved a tile, which stops it. The old back-off braked for a point a tile and a unit off, and a count reached 3.21 s; now 2.07 s on the same push.
    - SG13: the opponent in its Load Zone, or a spot inside one: it follows a tile off.
    - SG9: a spot within 6.5 of the opponent's alliance goal: it follows a tile off.
  - What the session caught, in order:
    - Pushing from anywhere on the goal's side shoved a robot sideways into a goal for 45 s, and the Pinning reading (far end only) never counted it. Now it pushes only from in front, and any face counts.
    - Starting behind the robot it took 12 s of shoves to get round. Now it rounds it first.
    - After the 5 s it picked the nearest red robot, which was the parked player's. Now it keeps the one it started on.
    - With a goal between the robot and the goal it was heading for, its spot was inside that goal and it drove at it for 20 s. Now it takes the nearest clear spot round, and routes when the way is blocked.
    - With the robot close to the goal, its spot was pulled in clear of the goal: it sat wedged between them for 36 s, unable to turn to push. Now the spot is always nose to the robot, and a goal in it counts as blocked (above).
    - Arriving at its spot side on, its body against the robot, it could neither get onto the spot nor turn there, for 15 s. Now it turns further out first.
    - Its spot was inside the player's parked robot: it drove into it for 15 s. Now other robots count as in the way.
    - A GG17 count of 3.21 s, 2.2 s of it backing off (see the back-off above).
  - Checked by `AiFollowSessionValidation` (Play, SampleScene, in `validate-all.sh`, 16 claims, about 2 minutes). A red AI robot stands in for the player, carrying nothing; the player's robot stays parked. Numbers from the last two runs (12-13), which agree:
    - It comes for red and touches it. It pushes red, parked, 3.85 units in 4.8 s, 3.79 of them away from the goal.
    - Red pushed into the blue goal: a count, backed off, the longest count 2.07 s. For the 5 s it stays clear (nearest 6.00) and follows (12.5 units) while red drives 9.9 off, then is back on red in 0.8 s.
    - Red put down twice across the field: in front of it and pushing in 6.6-6.9 s and 2.2 s.
    - Red parked side on to a wall, pushed square into it (ends open, so only the wider reading sees it): a count, and it backs off 1.0 s later. The 4 pieces lying on that spot are taken off first.
    - Red in its Load Zone, and red by its own alliance goal: never touched in 10 s, and the task says why.
    - 17 mutants against the session, 15 caught: no follow mode, never pushes, no GG17, touches while keeping off, stands still in hands-off, gives up far away, no SG13, no SG9, the farthest robot, straight through without a route, the narrow pin reading, no turn round anything fixed, no turning further out, other robots ignored, the old back-off.
    - 2 survive, both about getting to the opponent's front: pushing from anywhere on the goal's side (not only within 45 degrees of in front), and no going round first. Blue gets in front and pushes in time either way. Both fixed real failures in the first runs, before the other fixes. On a long approach its route does not steer round robots, so it can bump the opponent before it lines up (the session saw red shoved 3.4 units that way).
  - Known: it pushes the opponent away from one goal, which can be into another (the session pushed red into the blue goal). Against a goal it stops within about a second (GG17 above); pieces on that goal can still be knocked.

## 🔨 STILL TO BUILD — nothing below exists in the code today
- Score counter, match clock and alliances are built (slice 2, see BUILT). What they leave out:
  - 🔨 The Autonomous Bonus (12) and the autonomous period.
  - 🔨 The match loaders still guess their side from the transform (`MatchLoaderController.AllianceSign`). `RobotAlliance` does not reach them.
  - 🔨 Conduct rules: protected alliance goals (SG9), the possession limit (SG6). Nothing enforces them on a player.
    - The AI keeps SG9 itself: `AiGoalValue.MayScoreOn` (3b). SG6: Connor, 12-09, "2 is fine", which is all v3 holds.
- 🔨 **Multi-robot spawning.** `RobotSpawner` spawns ONE robot (plus the one-robot test fixture above).
  - Needed: 4 start poses, alliance per slot, AI vs human per slot.
  - Reuse `RobotSpawner.Watching` (one watcher per robot) for footprint placement and fall recovery.
- 🔨 **AI brain** — everything in Layers 1, 3 and 4 below. Layer 2 (getting there) is built, less the list under it.
- 🔨 **Difficulty knobs + UI** (Communication etc.) and presets on a settings screen.
- 🔨 **Headless self-play runner** in batch mode, for SPSA and for regression tests.
  - Proven possible: `AiPlaySessionValidation` already runs a real Play session headless.
- 🔨 **Autonomous period** (deferred).

## What already exists (use it, don't rebuild it)
- Drive: `RobotMotorController.SetManualInput(throttle, turn)` (`Assets/Scripts/Drivetrain/RobotMotorController.cs:1441` as of 11-30).
  - Skips deadzone/expo/sensitivity AND Reverse Drive, but keeps the slew + brake. Centred = brake.
- Forward direction: `RobotMotorController.DriveForwardWorld` (:266). Root +Z is NOT forward on v3.
- Mechanisms: `RobotMechanisms.Find(id)`.
  - v3 has four. `Find` takes the id, not the display name (checked in the prefab 11-25):
    - `intakemech` = GroundIntake, `scoringmech` = ScoringIntake, `cascademotor` = CascadeLift, `outtake-1` = ArmRotate.
  - `MotorActuator.SetInput(-1..1)`, `PneumaticActuator.Extend/Retract/Toggle`.
  - `IntakePull.ScoreDrop()` / `IsCarrying` / `HeldCount` / `MouthCentre` / `TryCapture`, `CascadeLift.Progress` (0..1).
- Goals: `GoalStack` — `SeatedCount`, `SeatedPieces(list)`, `IsSeated`, `TryGetSeat`, `DescribeStack`. Read-only: it moves nothing.
- The score and the clock (slice 2): one `MatchScoreboard` per field, on the "Match" object, with `MatchClock` and `MatchHud`.
  - `MatchScoreboard.Red` / `Blue`, `Goals` (each goal's points), `TallyFor(alliance)`.
  - `MatchClock.State` (Off / Running / Buzzed / Final), `Remaining`, `StartMatch(seconds)`.
  - `RobotAlliance.Of(robot)`, `FieldLayout` (quadrants, their goals and Toggle, the Midfield), `MatchRules.ScoreGoal`.
- Robot-vs-robot collision works: self-collision is muted per robot root (`IgnoreRobotSelfCollision`).
- There are almost no singletons.

## Step 0 — Foundations
- ✅ Input isolation + Reverse Drive fix (see BUILT).
  - ✅ Test: the player drives and presses every button → the AI robot doesn't move.
  - ✅ Test: the player still works after the AI robot is destroyed.
  - Both pass in `AiPlaySessionValidation`. Still worth one drive by hand.
- ✅ Alliances, match clock, score counter (slice 2, see BUILT).
- Multi-robot spawning.
- ✅ The AI controller runs before `RobotMotorController.FixedUpdate` (`AiDriver`, order −10), or its commands land one step late.
- Check: the v3 prefab's robotId is `ryan-cascaderobot`, not `654v-v3` — intended?

## Layer 1 — Assigning tasks (Hungarian)
- Task slots: score, matchload, Toggle, goal, block-X. Repeatable tasks get several slots.
- Cost(robot, slot) = travel time (A* length / speed) − task value × weight + knob terms.
  - Task value comes from the score counter (`MatchScoreboard`, `MatchRules`) + game state.
- Commitment bonus: never switch tasks for a small gain.
  - Replan ~2 Hz and whenever a task completes.
- AI ally:
  - Estimate the human's task from heading/velocity.
  - Put the human in as a FIXED row; take the best of what's left.
- With 2–3 robots, brute force gives the same answer; the cost-matrix setup is what matters.

## Communication knob (opponent coordination)
- Each opponent runs ITS OWN assignment.
  - Its teammate is a row filled with what it BELIEVES the teammate will do.
- Hard (comm = 1): the teammate row holds the true task.
  - Both compute the same joint assignment and never double up.
- Medium: the teammate row is a delayed, noisy guess made from watching the teammate move.
  - A don't-duplicate penalty scales with comm.
- Easy (comm = 0): no teammate row.
  - Each robot picks the best task for itself; they can chase the same cup.

## Other knobs (proposed — to cut or keep)
- Aggression: blocking weight.
- Reaction time: how stale its view is.
- Driving skill: speed cap, path sloppiness.
- Ally awareness: how well the ally reads the human.
- Presets Easy/Medium/Hard fill in all the knobs; Custom shows them.
  - Open question: are raw knobs shown to players, or only presets?

## Layer 2 — Getting there (A* + pure pursuit)
- ✅ Built in slice 1b: see BUILT. What it does NOT do yet:
  - 🔨 Other robots are not obstacles. An AI robot drives straight into the player's, and shoves it (14 units, measured in 1e).
    - Planned: other robots as moving cost zones.
  - 🔨 The route is not re-planned as pieces get knocked about.
    - It plans on `DriveTo`, when it is 2.5 units off its route, and after a turn on the spot.
  - The TARGET cup is still priced like any other piece. It turned out not to matter (slice 1c):
    - A route to a priced cup still ends ON the cup. Checked on both fields.
    - And the robot stops 4.3 units short of it, outside the cup's own 2.2-unit cost ring.
  - ✅ Stuck watchdog (slice 1e): no progress for 2 s → back up, mark the spot, plan again. See BUILT.
    - 🔨 A robot that ends Stuck just sits there. Nothing above it asks what next.
  - 🔨 Each AI robot builds its own grid (about 5000 PhysX queries, once). Share one when there are three.
- Tried and taken out (11-24): an exact answer per cell — ask PhysX whether anything is within the robot's radius of the cell's middle.
  - Same run, only that changed: the robot passed the central goal 0.69 units clear instead of 1.00. Nothing else moved.
  - The goal-to-wall gaps were open either way. Not worth the code.
- Rules that still hold:
  - The grid is built at RUNTIME. LiteScene is not the real field layout (3 goals, not 9).
  - Drive through `SetManualInput` only. Never set transforms or velocities.
- What v3 taught us (measured 11-23 and 11-24):
  - It rolls a long way: 12.3 units from a 0.5 s full-stick push. A 0.6 command: 7.5 units.
    - Top speed 17.4 units/s. It coasts at 0.16 g (15.7 units/s²).
  - It slides in turns: omni wheels hold only 4.9 units/s² sideways.
    - Launched at 30° to its route it ran 1.8 units wide. Turning to face the route first: 0.3.
  - **v3 turns less than it is told to.** A gentle turn command gives about HALF the yaw the drivetrain arithmetic says (asked 72°/s, got 36). A hard one gives nearly all of it (asked 200, got 190).
    - Its six wheels have to scrub to yaw at all.
    - So the follower measures the yaw rate and tops the command up.
  - **A gentle turn speeds it up.** Its slower side rolls along with the floor instead of holding the robot back, so it travels at its FASTER side's speed.
    - Told to close on a cup at 3 units/s while still turning, it met the cup at 3.8.
    - The same cause as the missing yaw. So `Reach` holds the faster side to the speed asked: 2.5 at first touch.
  - **A turn on the spot is not on the spot.** The robot swings about a point BEHIND its wheels: 0.66 units behind turning left, 0.17 turning right.
    - A quarter turn left carries the middle of the wheels 0.9 units.
    - So `DriveTo` has no "finish facing this way". Come in along the line you want to end up on.
    - And the driver plans again after any turn on the spot.

## Layer 3 — Doing the task (per-task controllers — the biggest chunk of work)
- A* gets a robot NEAR a task, not lined up with it. Each task needs its own finishing controller.
  - `AiDriver` stops within 0.4–0.6 units of its point, pointing along the last leg of its route.
  - To arrive standing back from something: `AiDriver.DriveTo(point, stopShort)`.
    - It arrives FACING the thing only if its route's last leg was longer than `stopShort`.
    - Otherwise the cut leaves a stub of that leg, and it arrives 21 to 31 degrees off (measured).
  - To finish: `AiDriver.Reach(bodyPoint, target, speed)`. It turns the rest of the way as it rolls in.
    - A body point BEHIND the wheels is backed onto the target (slice 1d).
    - Do not reach with the middle of the wheels itself: the bearing it steers by means nothing as it arrives, and the robot spins. Use the nose.
  - Useful pieces: `AiDriver.Position` / `Forward` / `BodyPoint` / `FrontReach` / `HalfWidth`, `AiPurePursuit.SpinFor`.
- ✅ Pick up a piece off the floor: `AiPickup`, slice 1c. See BUILT. What it does NOT do yet:
  - ✅ No second try after a miss: it reports Missed and stops. `AiGoalTask` tries again (3c).
  - ✅ A piece close beside the robot gets knocked by the turn towards it. `AiGoalTask` backs off first (3c).
    - Its front corner swings 3.1 units out from the middle of its wheels.
    - Cup 2.6 units to its right: knocked 2.2 units (1c), 2.25 to 2.44 (3c control). Backed off first: pushed 0.16.
  - 🔨 A piece against a wall or a goal: untested. The reach drives straight at it through whatever is there.
    - The lite field has three cups 0.42 units from the west wall.
  - ✅ It does not choose a piece. `AiGoalTask` does (3c).
  - 🔨 Whatever else lies in the last 3 units is driven through, and grabbed too if the intake has room (v3's holds 2).
    - `AiGoalTask` only chooses a piece with a clear way in (3c). Something knocked into the path on the way is still driven through.
- ✅ Score what it is carrying on a goal: `AiScore`, slice 1d. See BUILT. What it does NOT do yet:
  - ✅ It does not choose a goal. `AiGoalTask` does (3c).
  - ✅ No second try after a miss or an OffTarget. `AiGoalTask` chooses again from where the piece fell (3c).
  - Its `Cancel` does nothing once it is leaving the goal: it finishes leaving and stowing, still driving. Wait for `Busy` to clear (3c).
  - 🔨 It backs in through whatever is standing between it and the goal.
  - 🔨 It scores cups, which are worth 0 (SC3). Slice 3 has to score pins.
    - ✅ What each piece is worth on each goal, and which way up it must land for that: `AiGoalValue` (3b).
    - A cup is Placed only on a Placed pin, and a pin goes in first (SC2). So a goal starts with a pin.
    - Which way up matters: a cup's opaque half hides the pin half inside it.
  - 🔨 Two pieces in the scoring intake at once: written for (it lets go until empty and asks the goal about each), never run.
  - ✅ Pins: run in slice 3a (12-09), 5 ways, all picked up and scored. Which end lands down: see "Slice 3a" in BUILT.
  - ✅ If it is asked while nearer the goal than about 4 units, its first turn can clip the goal. `AiGoalTask` backs off first (3c). Seen once (0.8 units forward), not claimed by a check.
  - 🔨 A missed cup can roll under the robot's tail. The lift then comes down on it and the run ends Stuck, lift not quite down (seen 11-27).
- Scoring on v3, as it was planned and as it turned out:
  1. ✅ Intake with the lift DOWN (slice 1c).
     - Aim the IntakeMouth (not the robot's front) at the cup's centre of mass.
     - Intake is blocked while `lift.Progress > liftRaisedThreshold` (`IntakePull.cs:332`).
       - NOT ON v3: neither of its intakes has a `lift` assigned (checked in the prefab 11-25). That field is a `Dr4bLift`, and v3's lift is a `CascadeLift`.
  2. ✅ Handoff GroundIntake → ScoringIntake.
     - Run the ScoringIntake forward; wait on the held counts. It takes one physics step.
  3. ✅ Line up — but NOT "hold point over the stake" with the lift down. That is impossible on v3:
     - Wrist straight, the hold point is 1.37 behind the wheels, inside the robot. The goal cannot be there.
     - So: tail to the goal, standing back 5.3 units.
  4. ✅ THEN raise the lift and turn the wrist. Then back the hanging piece over the goal.
     - All turning is done before the lift goes up.
  5. ✅ Outtake = the ScoringIntake run backwards. NOT `ScoreDrop`.
     - `ScoreDrop` is the score button's, and no v3 intake has one wired.
     - Confirm with `GoalStack.IsSeated` for every piece let go, held for 0.5 s with each piece still. One look is not enough (see Physical scoring).
  6. ✅ Leave, then cascade down, wrist back.
     - NOT "raise a little more to clear the tower" first, which is where it differs from how Connor does it.
       - Since 12-06 it lowers the piece into the goal, outtakes while the lift rises, and pulls away from 3.2 above, over the tower.
- How Connor scores with v3 by hand (told 11-26). Slice 1d copies this:
  1. The stack is in the GroundIntake. Make sure it gets to the second intake (ScoringIntake).
  2. Press Up arrow. ONE key, bound to two mechanisms:
     - CascadeLift goes up.
     - ArmRotate turns the ScoringIntake about 90 degrees, so it can put the stack DOWNWARDS.
  3. Outtake.
  4. Raise the cascade a little, to clear the tower.
  5. Cascade down. Reset ArmRotate.
  - So ArmRotate is the wrist: it points the ScoringIntake down at the goal.
  - ✅ Measured in 1d:
    - "Outtake" is R2 in Connor's button map: BOTH intakes run backwards. The AI reverses the scoring one only.
      - R1 is both intakes forwards, which is the handoff. Up is CascadeLift forward + ArmRotate forward.
    - The cascade goes up until the piece hangs 3.2 units above its place. That is a different lift height on every goal, and one cup higher for each piece already there.
      - Lift at 0.49 of its travel for the north goal with a pin, 0.62 for the central goal with a pin, 0.76 with a cup on that.
    - ArmRotate goes to its stop: 70 degrees. The stack is then plumb.
    - The stack hangs 2.28 behind the wheels with the wrist turned (1.37 with it straight).
    - It pulls away BEFORE the cascade comes down. Lowered in place, the intake comes down on what it just dropped.
      - Seen in the first measuring run: let go over open floor and lowered where it stood, the mechanism sat on the cup.
- All four controllers are built: goal (slice 3c), Toggle (3d), matchload (3e), block (3f). Choosing between them is 3g.

## Layer 4 — Tuning the weights (gradient descent, OFFLINE, via SPSA)
- Weights: ~10–20 numbers, each a task value × a game-state factor.
  - Factors: time left, score difference, pieces held, pieces left.
  - Needs the score counter + match clock, both built in slice 2 (`MatchScoreboard.Red/Blue`, `MatchClock.Remaining`).
- SPSA = gradient descent with an estimated slope:
  - Nudge all weights at once.
  - Run two batches of matches (+nudge and −nudge).
  - Step toward the better result.
  - 2 batches per step regardless of weight count; tolerates noisy scores.
- Objective: average score margin over 🔨 headless self-play matches.
- Knobs are INPUTS, not tuned.
  - Each training match draws random knob values, so the weights work at every difficulty.
  - Otherwise SPSA just learns "turn communication up".
- Ship fixed weights. Nothing is learned during a match.
- Hand-tune first; SPSA is the last layer.
- Unknown until measured: how much faster than real time a headless match runs.

## Performance
- The iPhone 13 already misses 60 fps with ONE robot.
  - LiteScene 22 ms; Serious heat → 30 fps. See `Docs/Device-Performance.md`.
- Gate 1 (slice 1f): measure 2 robots. 🔨 Connor, on the phone. Rewritten 12-02: `ai-slice1` is merged and gone, and main's LiteScene has no AI robot.
  - What it measures: one player robot against one player robot plus one AI v3, on the same build, same phone, same drive.
    - Not against the September table: the field was decimated since.
  - On the phone, for both runs:
    - Follow "Before each run" and "Turning it on" in `Docs/Device-Performance.md`.
    - Settings ▸ Robot: Lite Field ON, **Match Timer OFF**. With it on, the buzzer stops everything at 1:45.
  - Run A, ONE robot (main as it is):
    - Build main to the iPhone 13 the usual way. Nothing to change first.
    - Do run 4 in `Docs/Device-Performance.md`: Drive, 10 minutes of normal driving.
  - Let the phone cool until the readout says `Heat Nominal` again.
  - Run B, TWO robots:
    - In the Editor, open LiteScene.
    - Tools ▸ RoboSim ▸ AI ▸ **Add Test AI Robot**. It goes in opposite your spawn, already given a cup, a goal and a spot to drive to.
    - **Save the scene** (Cmd+S). A build takes scenes from disk, so an unsaved robot is not in it.
    - Build to the iPhone 13 again, and do run 4 again, driving the same way.
    - The AI robot fetches its cup and scores in about the first 15 s, then parks. It is still simulated and drawn for the rest.
    - Keep clear of it in those 15 s: it does not steer round a robot, and it rams a parked one.
  - Afterwards, put LiteScene back. Don't save it again; close Unity or open another scene, then run:
    - `git restore Assets/Scenes/LiteScene.unity`
  - Send me both logs (Files ▸ On My iPhone ▸ RoboSimL ▸ Performance, AirDrop). I'll compare:
    - `cpu_main_ms`: a second robot is a second set of physics.
    - `gpu_ms`: a second robot to draw.
    - Both in the first 2.5 minutes, while the phone is cool. And how long each run takes to reach `Serious` (it was 4:10 in September).
- Gate 2 (before assignment): measure 4 v3s.
- If it doesn't fit, make the AI robots lighter BEFORE writing more AI.
  - Options: decimated meshes (see `3b9897e`) or fewer physics parts.

## Build order
1. **Slice 1 — one AI v3 scores on its own:**
   1. ✅ Input isolation + Reverse Drive fix + spawn a second v3. Test: the player is unaffected.
   2. ✅ Drive to a fixed point with pure pursuit; then add A*.
   3. ✅ Pick up one cup.
   4. ✅ Handoff → line up → raise → back in → outtake → leave → stow.
   5. ✅ Stuck watchdog.
   6. Measure 2 robots on the iPhone 13. (Connor, on the phone: see Performance.)
2. ✅ Score counter + match clock + alliances (slice 2, 2a to 2g).
3. The remaining task controllers (matchload, Toggle, goal, block).
4. 4-robot spawning + perf Gate 2.
5. Opponent assignment with the Communication knob.
6. AI ally working around the human.
7. Other knobs + presets + settings UI.
8. 🔨 Headless self-play runner → SPSA tuning.
9. Autonomous period.

## Rules
- Drive through `SetManualInput` and the actuators — the same path a player uses.
- Verify every claim here against the code before relying on it.
- Mutation-test assertions.
- Docs are nested bullets.
