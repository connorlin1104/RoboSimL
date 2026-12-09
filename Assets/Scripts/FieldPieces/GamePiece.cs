using UnityEngine;

// Project convention for identifying game pieces (cups/pins): name prefix. The field pieces were split
// from one FBX and carry no marker component, tag, or layer — a dedicated GamePiece marker/layer is the
// clean upgrade (claws/scoring will want one); this class is the single swap point for that convention.
// Used by IntakePull, GoalStack, and the game-piece editor tools.
public static class GamePiece
{
    public static bool IsPiece(GameObject go) => go != null && IsPiece(go.name);

    public static bool IsPiece(string name) =>
        !string.IsNullOrEmpty(name) && (name.StartsWith("Cup") || name.StartsWith("Pin"));

    // ---- How every piece is simulated (2026-12-07) ----
    // ContinuousSpeculative with 12 position / 2 velocity solver iterations (the project runs 6/1).
    // Measured with StackLoadProbe and PhysicalScoringProbe after Connor drove the physical goals:
    //   - ContinuousDynamic (12-06) held a knocked tower together ("falling in slow motion like it's
    //     trying to stay together") and flung pieces pressed into a stack at 100-155 u/s. Speculative:
    //     the tower falls in 1-1.5 s and nothing pressed passes 10 u/s.
    //   - 12/2 keeps nested pieces nested under a press (a cup lowered onto a cup ended 0.15 deep,
    //     not 1.7); 24/4 holds tighter but brings the stuck tower back.
    //   - Dropped onto goals, 0 of 72 clipped (ContinuousDynamic 0; Speculative at 6/1, 1).
    public const CollisionDetectionMode CollisionMode = CollisionDetectionMode.ContinuousSpeculative;
    public const int SolverIterations = 12;
    public const int SolverVelocityIterations = 2;

    // Unity saves a Rigidbody's collision mode but NOT its solver iterations: those are set as the piece
    // wakes up, by MinHeightClamp.Awake, which every piece carries (the field's are saved with one, a
    // match load is given one as it spawns). TunePiecePhysics saves the collision mode.
    public static void ApplySolver(Rigidbody body)
    {
        body.solverIterations = SolverIterations;
        body.solverVelocityIterations = SolverVelocityIterations;
    }
}
