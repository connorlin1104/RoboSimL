# RoboSimL — Autonomous Robots: Complete Plan

Planned 2026-10-26. Line numbers are from that date — check them against the code before relying on them.

## Goal
- A match is 4 robots: 1 human + 3 AI.
  - AI ally: on the human's alliance, works around the human.
  - 2 AI opponents: work as a pair; how well they coordinate is a user knob.
- AI robots are 654V_v3 only for now (the one meta robot).
- The autonomous period is deferred — handled later as its own scripted routine.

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
  - `AiDriver` (`Assets/Scripts/Ai/AiDriver.cs`): `DriveTo(point)`, `Stop()`, `State` (Idle / Driving / Arrived / NoRoute).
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

## 🔨 STILL TO BUILD — nothing below exists in the code today
- 🔨 **Score counter.** There is no scoring anywhere. Today "scored" only means
  `GoalStackMagnet.SeatedCount` went up.
  - Needed: points per alliance from goals (and Toggles, and anything else the game scores), live while the match runs.
  - The task values in assignment and the SPSA objective both depend on it.
- 🔨 **Match clock.** No timer, no match start/end.
  - Needed for "time left" in the weights and to end self-play matches.
- 🔨 **Alliances.** There is no red/blue type.
  - `MatchLoaderController.AllianceSign` guesses a side from the transform.
  - Needed: an alliance on every robot, plus which goals/loaders/Toggles belong to which alliance.
- 🔨 **Multi-robot spawning.** `RobotSpawner` spawns ONE robot (plus the one-robot test fixture above).
  - Needed: 4 start poses, alliance per slot, AI vs human per slot.
  - Reuse `RobotSpawner.Watching` (one watcher per robot) for footprint placement and fall recovery.
- 🔨 **AI brain** — everything in Layers 1, 3 and 4 below. Layer 2 (getting there) is built, less the list under it.
- 🔨 **Stuck watchdog.** Robots beach on cups and hook on Toggles.
  - Without recovery, an AI robot that snags stays stuck all match.
  - Seen 11-24: driven straight at a goal with planning off, the robot sat pushing on it for 20 s.
- 🔨 **Difficulty knobs + UI** (Communication etc.) and presets on a settings screen.
- 🔨 **Headless self-play runner** in batch mode, for SPSA and for regression tests.
  - Proven possible: `AiPlaySessionValidation` already runs a real Play session headless.
- 🔨 **Autonomous period** (deferred).

## What already exists (use it, don't rebuild it)
- Drive: `RobotMotorController.SetManualInput(throttle, turn)` (`Assets/Scripts/Drivetrain/RobotMotorController.cs:1639` as of 11-23).
  - Skips deadzone/expo/sensitivity AND Reverse Drive, but keeps the slew + brake. Centred = brake.
- Forward direction: `RobotMotorController.DriveForwardWorld` (:266). Root +Z is NOT forward on v3.
- Mechanisms: `RobotMechanisms.Find(id)`.
  - v3's ids: GroundIntake, ScoringIntake, CascadeLift, Cascade, ArmRotate.
  - `MotorActuator.SetInput(-1..1)`, `PneumaticActuator.Extend/Retract/Toggle`.
  - `IntakePull.ScoreDrop()` / `IsCarrying` / `TryCapture`, `CascadeLift.Progress` (0..1).
- Goals: `GoalStackMagnet` — `SeatedCount`, `captureRadius = 0.6u`.
- Robot-vs-robot collision works: self-collision is muted per robot root (`IgnoreRobotSelfCollision`).
- There are almost no singletons.

## Step 0 — Foundations
- ✅ Input isolation + Reverse Drive fix (see BUILT).
  - ✅ Test: the player drives and presses every button → the AI robot doesn't move.
  - ✅ Test: the player still works after the AI robot is destroyed.
  - Both pass in `AiPlaySessionValidation`. Still worth one drive by hand.
- Multi-robot spawning, alliances, match clock, score counter.
- ✅ The AI controller runs before `RobotMotorController.FixedUpdate` (`AiDriver`, order −10), or its commands land one step late.
- Check: the v3 prefab's robotId is `ryan-cascaderobot`, not `654v-v3` — intended?

## Layer 1 — Assigning tasks (Hungarian)
- Task slots: score, matchload, Toggle, goal, block-X. Repeatable tasks get several slots.
- Cost(robot, slot) = travel time (A* length / speed) − task value × weight + knob terms.
  - Task value comes from the 🔨 score counter + game state.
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
  - 🔨 Other robots are not obstacles. An AI robot will drive straight into the player's.
    - Planned: other robots as moving cost zones.
  - 🔨 The route is not re-planned as pieces get knocked about.
    - It plans on `DriveTo`, when it is 2.5 units off its route, and after a turn on the spot.
  - 🔨 The TARGET cup is not excluded from the piece cost (needed for slice 1c).
  - 🔨 Stuck watchdog: no progress for N seconds → back up, replan.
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
  - **A turn on the spot is not on the spot.** The robot swings about a point BEHIND its wheels: 0.66 units behind turning left, 0.17 turning right.
    - A quarter turn left carries the middle of the wheels 0.9 units.
    - So `DriveTo` has no "finish facing this way". Come in along the line you want to end up on.
    - And the driver plans again after any turn on the spot.

## Layer 3 — Doing the task (per-task controllers — the biggest chunk of work)
- A* gets a robot NEAR a task, not lined up with it. Each task needs its own finishing controller.
  - `AiDriver` stops within 0.4–0.6 units of its point, pointing along the last leg of its route.
  - To arrive FACING something, send it to a point short of the thing, on the line through it. Do not turn on the spot at the end (see Layer 2).
  - Useful pieces: `AiDriver.Position` / `Forward` / `FrontReach` / `HalfWidth`, `AiPurePursuit.SpinFor`.
- Scoring on v3 is a state machine driven by sensors, not timers:
  1. Intake with the lift DOWN.
     - Aim the IntakeMouth (not the robot's front) at the cup's centre of mass.
     - Intake is blocked while `lift.Progress > liftRaisedThreshold` (`IntakePull.cs:332`).
  2. Handoff GroundIntake → ScoringIntake.
     - 0.35 s cooldown; wait on held counts.
  3. Align the ScoringIntake hold point over the stake axis.
     - Within 0.6u (`captureRadius`), slow, near-zero turn.
  4. THEN raise the lift.
     - A raised lift rolls in turns — never turn hard with it up.
  5. `ScoreDrop`.
     - No-op unless the lift is raised and something is held.
     - Confirm `SeatedCount` went up.
- To find out: the exact human button sequence for scoring with v3, and what ArmRotate does.
- Still to design: matchload, Toggle, goal and block controllers.

## Layer 4 — Tuning the weights (gradient descent, OFFLINE, via SPSA)
- Weights: ~10–20 numbers, each a task value × a game-state factor.
  - Factors: time left, score difference, pieces held, pieces left.
  - Needs the 🔨 score counter + 🔨 match clock.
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
- Gate 1 (slice 1): measure 2 robots.
- Gate 2 (before assignment): measure 4 v3s.
- If it doesn't fit, make the AI robots lighter BEFORE writing more AI.
  - Options: decimated meshes (see `3b9897e`) or fewer physics parts.

## Build order
1. **Slice 1 — one AI v3 scores on its own:**
   1. ✅ Input isolation + Reverse Drive fix + spawn a second v3. Test: the player is unaffected.
   2. ✅ Drive to a fixed point with pure pursuit; then add A*.
   3. Pick up one cup.
   4. Handoff → align → raise → `ScoreDrop`.
   5. Stuck watchdog.
   6. Measure 2 robots on the iPhone 13.
2. 🔨 Score counter + match clock + alliances.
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
