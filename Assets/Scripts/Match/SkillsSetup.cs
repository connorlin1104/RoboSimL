using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Makes the field ready for Skills (GameModeSettings, Connor 12-26). MatchScoreboard.Begin adds it to the match's
// object as the field wakes, in Skills only:
//   - Awake: every AI robot's spawner switched off before it starts, so the player's robot is the only one ("one
//     robot"). The game ships no AI robot on its field; the Editor's Add Test AI Robot tool puts them there.
//   - Start: every pin in a goal taken off the field ("there are NO pins in ANY goal"). The full field starts
//     with a yellow pin on each of its 5 neutral goals and nothing on the alliance goals. In Start, not Awake:
//     the goal finds its pins with a physics query (GoalStack.SeatedPieces), and by Start every collider in the
//     scene is in the physics world, while no physics step has run yet. Each pin is switched off at once, so
//     nothing ever touches it, and then destroyed.
// Nothing else is changed here: the clock (MatchClock), the loads (MatchLoadSupply) and the score
// (MatchScoreboard) each play Skills themselves.
public sealed class SkillsSetup : MonoBehaviour
{
    // The pins it took off the goals, by name; and how many AI spawners it switched off.
    public IReadOnlyList<string> PinsTaken => pinsTaken;
    public int AiSpawnersOff { get; private set; }
    public bool Done { get; private set; }

    private readonly List<string> pinsTaken = new List<string>();

    void Awake() => AiSpawnersOff = SwitchOffAiRobots(gameObject.scene);

    void Start()
    {
        TakeGoalPins(gameObject.scene, pinsTaken);
        Done = true;
        Debug.Log($"SkillsSetup: took {pinsTaken.Count} pin(s) off the goals ({string.Join(", ", pinsTaken)}); " +
                  $"{AiSpawnersOff} AI robot spawner(s) switched off.", this);
    }

    // Switches off every AI robot spawner in `scene` that is on. One switched off before its Start never spawns.
    public static int SwitchOffAiRobots(Scene scene)
    {
        int off = 0;
        foreach (AiRobotSpawner spawner in FindObjectsByType<AiRobotSpawner>(FindObjectsInactive.Exclude))
        {
            if (spawner.gameObject.scene != scene || !spawner.enabled) continue;
            spawner.enabled = false;
            off++;
        }
        return off;
    }

    // Takes every pin in its place on a goal in `scene` off the field, adding each one's name to `taken`. In Play
    // each is switched off and destroyed; in edit mode (a validator) only switched off, so the scene can be
    // reopened as it was.
    public static void TakeGoalPins(Scene scene, List<string> taken)
    {
        Physics.SyncTransforms();
        var seated = new List<Rigidbody>();
        var pins = new List<Rigidbody>();
        foreach (GoalStack goal in FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude))
        {
            if (goal.gameObject.scene != scene) continue;
            goal.SeatedPieces(seated);
            foreach (Rigidbody piece in seated)
                if (GoalStack.KindOf(piece) == GoalStack.Kind.Pin && !pins.Contains(piece)) pins.Add(piece);
        }
        foreach (Rigidbody pin in pins)
        {
            GoalStack.ReleaseIfHeld(pin);
            taken.Add(pin.name);
            pin.gameObject.SetActive(false);
            if (Application.isPlaying) Destroy(pin.gameObject);
        }
    }
}
