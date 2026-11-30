# Drivetrain experiments that were removed

Ideas that were built, measured, and taken out again.
Read the entry before building one of them again.
(These notes used to sit in `RobotMotorController.cs` as long comments.)

## Sharing a rail's torque by each wheel's load

- **The idea**
  - `brakeTorque` is mu·m·g·f·r/N: one N-th of what it takes to stop the ROBOT.
  - A rigid chassis on a rail of three unevenly spaced wheels rests on two of them.
    - 654V_v3's right rail: 220% / 56% / 1% of the even share, the same every run.
  - So a wheel carrying almost nothing was handed a robot-sized brake.
  - Fix tried: scale each wheel's torque by its contact load (`WheelTyreModel.ConsumeNormalImpulse`).
- **Why it was removed**
  - A contact impulse is a per-step number and very noisy: 0, then 699, then 244 on consecutive steps.
    - Used as a torque multiplier, the force limit dithers at 100 Hz.
  - Measured on 654V_v1:
    - moving turn 455 → 155 degrees;
    - "spinning, then throttle" 453 → 9;
    - mean slip 0.45 → 1.85 u/s, with 14 wheel direction changes where there had been none.
  - Filtering the load (0.2 s) recovered most of the yaw (317 / 421) but slip stayed 3.66 against 0.45.
  - The fault it was built for was really the parking hold.
    - Once `DriveForceLimit` asked whether the ROBOT was parked (not one wheel), every symptom went.
    - v3 on the field, released out of a full turn: from 4 wheels LOCKED to all 6 crossing the park gate together.
    - With the share removed as well, MovingTurnValidation matched the old baseline bit for bit.
- **Lesson**
  - A wheel carrying no load does not need less brake.
  - Its contact cannot pass on the brake it is given, and the contact already handles that.

## The motor curve on the force limit (2026-11-12)

- **The idea**
  - A DC motor at a fraction s of full voltage makes stall · (s − w/free).
  - `DrivetrainTuning` describes exactly that (damping = stall/free).
  - But a PhysX velocity drive is a velocity constraint bounded by `forceLimit`.
    - It gives full stall torque at every speed below its target; the damping shapes nothing.
  - Visible pushing a wall: at 0.3 stick, 360RpmDrivetrain's wheels spin at the commanded 643 deg/s.
    - A real motor would stall with them gripping.
    - A spinning wheel has no sideways grip, so the robot wanders along the wall (0.46–1.12 u in 3 s).
  - Fix tried: cap the accelerating quadrant's force limit on the curve every step.
- **Why it was removed**
  - It fixed the wall push (0.01–0.06 u) and cost far too much everywhere else.
  - Bare floor, curve off → on:

    | | 360Rpm | v1 | v2 | v3 |
    |---|---|---|---|---|
    | standing pivot, deg in 1.5 s | 549 → 360 | 469 → 293 | 342 → 222 | 336 → 224 |
    | arc, full throttle + half turn | 130 → 61 | 104 → 31 | 69 → 16 | 69 → 13 |
    | 1 s launch, u | 14.5 → 13.3 | | | 8.1 → 7.9 |

  - Turning while driving is the outer rail pushing past the inner.
    - An outer rail already at its commanded speed has no torque left on the curve.
  - Every turn rate would have to be re-derived. Not worth it for a part-throttle wall push.
