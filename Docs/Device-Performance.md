# Device performance check

Measuring the app on the phone. The phone can't be connected to Xcode or to Unity's profiler, so
the app measures itself: **Settings ▸ Robot ▸ Show Performance Stats** puts a thin see-through
column of numbers in the top-left corner (under L1/L2 in a game) and writes the same numbers to a
file once a second.

- What it answers — the numbers the home stage (UI Stage 3) had never had from a real device.
  **Answered 2026-09-17** — see *Measured* at the bottom, and `Version-1.2.md` for what follows
  - How long a cold launch takes to reach the home screen, and to put the robot on the stage
  - What the turning robot costs: frame time, heat and memory, against the stage switched off
  - How the field holds up over a long drive, and how long it takes to load
- Needs a build that has it — its Settings ▸ Robot page ends in a **Performance** section
- Needs **Frame Timing Stats** on (Player Settings ▸ Other Settings; `enableFrameTimingStats: 1` in
  `ProjectSettings.asset`)
  - Off, a release build measures no CPU or GPU time, and the readout's `CPU` and `GPU` say `off`
  - `Validate Performance Overlay` fails while it's off
- The readout itself costs next to nothing: two short columns of text redrawn once a second

---

## Before each run

- **Unplug the phone**
  - Charging heats the battery, and heat is one of the things being measured
- **Low Power Mode off**
  - It caps the CPU, the GPU and the screen's refresh rate. The readout adds a `Low Power` row while
    it's on
- **Start cool** — the readout's `Heat` should say `Nominal`
  - If it says `Fair` or worse, let the phone sit for a few minutes first

## Turning it on

1. Settings ▸ Robot ▸ scroll to the bottom ▸ tick **Show Performance Stats**
   - The readout appears at once, top-left, and a new log starts
   - The button under it, **Home Screen Robot**, switches the home screen's robot between
     `Turning`, `Still` and `Off`. The runs below use it
2. Leave it ticked for the whole check
   - It stays on across launches, and a launch is only measured when the app *starts* with it on

## The runs

1. **Three cold launches**
   - Swipe the app away in the app switcher, wait ~10 s, tap the icon
   - Wait on the home screen for about 10 s after the robot appears
     - The log sums the launch up once its first 5 s are over and the robot is showing. Those 5 s
       are the window where first-time shader compiles show up
   - Each launch writes its own log
2. **10 minutes on the home screen, robot turning**
   - Home Screen Robot on `Turning`, the default. Close Settings and don't touch anything
3. **10 minutes on the home screen, robot off**
   - Settings ▸ Robot ▸ tap **Home Screen Robot** twice: `Turning` → `Still` → `Off`. Close Settings
   - `Off` shows the chassis mark and draws nothing. The difference from run 2 is what the turning
     robot costs
   - `Still` draws the robot once, as a picture — worth a couple of minutes if `Off` shows the robot
     is expensive
   - It's a setting, so it stays: tap it back to `Turning` when you're done
4. **10 minutes driving**
   - Tap **Match**. The game always plays the full field: the Lite Field switch is gone (12-26)
   - Match Robots (Settings ▸ Robot) says how many robots there are. Use the same choice in runs you compare
   - Drive the way you normally would. The log also records how long the field took to load

## Reading the readout

- `FPS 60` — frames in the last second. The app caps itself at 60, so a frame has 16.7 ms
- `CPU 6.1 ms`, `GPU 4.4 ms` — the average time the main thread and the GPU spent on one frame. The
  rest of the 16.7 ms is headroom
- `Heat Nominal` — iOS's own heat level
  - It goes `Nominal` → `Fair` → `Serious` → `Critical`. From `Serious` iOS slows the phone down to
    cool it, and every frame time after that point measures a throttled phone
- `RAM 412 MB` — the memory iOS counts against the app. How much more it may take before iOS closes
  it is in the log (`headroom_mb`)
- `Low Power` — only there while Low Power Mode is on
- Long times read `1.2 s` and big memory `1.4 GB`, so the column never gets wider
- Launch and load times and the slowest frame aren't on screen. They're in the log: the `launch`
  row, each scene's `first_frame` row, and `worst_frame_ms` on every row, where a hitch shows up

## Getting the logs to the Mac

- Files ▸ On My iPhone ▸ RoboSimL ▸ **Performance**
  - One file per session, named for when it started
- Select them ▸ Share ▸ AirDrop to the Mac
- Hand them to Claude to read, or open them in Numbers
- Delete them from Files afterwards — a 10-minute session is under 100 KB, but they pile up

## What's in a log

- One row a second with `kind` = `tick`:

  | column | what |
  | --- | --- |
  | `t_s` | seconds since the app's process started (since pressing Play, in the editor) |
  | `scene` | `HomeScene`, `LiteScene`, `SampleScene` |
  | `fps`, `frame_ms`, `worst_frame_ms` | frames that second, their average and the slowest, as felt |
  | `cpu_main_ms`, `cpu_render_ms`, `gpu_ms`, `worst_gpu_ms` | Frame Timing Stats' averages for that second |
  | `heat`, `low_power` | `Nominal`/`Fair`/`Serious`/`Critical`, and `1` for Low Power Mode |
  | `footprint_mb`, `headroom_mb` | memory iOS counts against the app, and what's left before it closes it |
  | `battery_pct`, `power` | battery level, and `Discharging` / `Charging` / `Full` |
  | `stage` | the home stage: `Drift` (`Turning` in Settings), `Still`, `Off`, or `hidden` behind a full-screen page |

  - An empty cell is "not measured" — the editor has no heat or memory figures, for one
- Rows with `kind` = `event` in between, with `event` and `detail` filled in:
  - `session` — the app version, phone model, iOS version, screen size, refresh rate, frame cap
  - `first_frame` — each scene's first frame, with `load_s` when a load was asked for
  - `stage_robot_shown` — a robot up on the stage: `built` or `cached`, `build_ms` (the hitch of
    building it) and `ready_ms` (from picking it to seeing it)
  - `launch` — once a launch's first 5 s are over and its robot is showing: its first frame, robot
    and slowest frame
  - `stage_mode` — Home Screen Robot switched in Settings
  - `match_robots` — a Match's field started: `Alone`, `OneVsOne` or `TwoVsTwo` (Settings ▸ Robot ▸ Match Robots)
  - `load_requested`, `heat`, `low_power`, `low_memory`, `background`, `foreground`, `quit`,
    `stats_off`

## Turning it off

- Untick Show Performance Stats. The readout goes and the log closes

---

## Measured 2026-09-17 — the first real device run

iPhone 13 (`iPhone14,5`), iOS 26.6.2, 2532x1170 at 60 Hz, app 1.1.0 off TestFlight. Unplugged, Low
Power off, `Discharging` and `low_power=0` on every row of every session. Six logs.

What to do about all of this is `Version-1.2.md`. The numbers:

### Runs 2 and 3 — what the turning robot costs

The run the whole check was built to answer. Same phone, back to back, `Nominal` throughout both.

| home screen | fps | `frame_ms` | `cpu_main` | **`gpu`** | `footprint` | worst frame |
| --- | --- | --- | --- | --- | --- | --- |
| robot `Turning`, 11.6 min | **47.8** | 21.02 | 1.78 | **15.84** | 661 MB | 74.9 ms |
| robot `Off`, 20.6 min | **60.1** | 16.64 | 0.79 | **1.63** | 667 MB | 20.2 ms |

- The turntable is **~14.2 ms of GPU a frame**, and it is the only difference. The CPU is idle in
  both, and memory does not move
- It draws at 30 Hz, so a frame it draws on costs ~28-30 ms of GPU — twice the 16.7 ms budget. That
  is why the average lands at 48 fps and not at 60
- Battery: `Turning` went 40% -> 35% inside 10 minutes; `Off` held 35% flat for 20. The phone
  reports in 5% steps, so read that as a direction, not a rate
- Ignore `cpu_render_ms` here — it reads 14.6 and 15.7 in two runs whose GPU cost differs 10x,
  because a render thread blocked on present counts the wait as time

### Run 4 — driving, and the thermal wall

LiteScene, 8.6 minutes, from a cold phone.

| | fps | `frame_ms` | `cpu_main` | `gpu` | heat |
| --- | --- | --- | --- | --- | --- |
| first 2.5 min | 48.7 | 20.60 | 6.05 | 22.04 | `Nominal` |
| after 4:10 | **30.0** | 33.34 | 10.77 | 24.57 | `Serious` |

- `Fair` at 2:45, **`Serious` at 4:10**. From there iOS pins the app to exactly 30.0 fps and holds
  it for the rest of the session
- The field is over budget before any of that: **22 ms of GPU on a cool phone** against 16.7. So 60
  fps is not reachable in LiteScene on this phone at all, and 46-49 was the ceiling
- `cpu_main` 6.0 -> 10.8 is the throttle slowing the CPU, not new work
- Memory 807 -> 890 MB, headroom never under 1208 MB
- Field load: **2.467 s** the first time, 0.17 / 0.21 / 0.30 s on warm reloads. Each reload's worst
  frame (186 / 150 / 283 ms) is the load itself: `LoadScene` does it all in one frame. Not a hitch in
  play (Version-1.2.md §5)

### Cold launches — nothing wrong

Three of them, all `Nominal`.

| | engine ready | first frame | robot on stage |
| --- | --- | --- | --- |
| 1 | 3.064 s | 3.283 s | +58 ms |
| 2 | 3.525 s | 3.741 s | +35 ms |
| 3 | 3.198 s | 3.408 s | +38 ms |

- `build_ms` for the showcase robot was 1.7-2.4, and `cached` on every later show
- The 2.3-2.7 s `worst_frame_ms` in each launch window **is the first frame itself**. Not a hitch
- The home screen was sitting on `Drift` for all three, so these launches carry the 48 fps above
