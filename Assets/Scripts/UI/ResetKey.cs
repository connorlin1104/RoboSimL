using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// A key that presses the field's Reset button: Tab (Connor 12-31: "Make tab restart"), by the same path as a tap,
// so it starts the match or Skills again.
//
// The key is the Restart action of RobotControls.inputactions, for keybinds to change later. It is in a map of its
// own, Match: MatchClock switches the robot's map (Gameplay) off in the pause and at the buzzer, and restarting has to
// work in both. A key held down presses once: it has to come up before it presses again, on the reloaded field too.
//
// Put on the Reset button by Tools > RoboSim > Scenes > Build Drive Controls.
[RequireComponent(typeof(Button))]
public class ResetKey : MonoBehaviour
{
    [Tooltip("RobotControls' Match/Restart action.")]
    [SerializeField] private InputActionReference restart;

    private Button button;

    void Awake() => button = GetComponent<Button>();

    void OnEnable()
    {
        if (restart != null) restart.action.Enable();
    }

    void OnDisable()
    {
        if (restart != null) restart.action.Disable();
    }

    void Update()
    {
        if (restart != null && button.interactable && restart.action.WasPressedThisFrame()) button.onClick.Invoke();
    }
}
