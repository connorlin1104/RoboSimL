using UnityEngine;
using UnityEngine.UI;

// The field scene's camera button: steps through the three views, the free-look field camera, the
// robot follow camera and the driver's view (Connor 12-26), then back to the first. It wears a camera
// icon (Build Drive Controls); the view itself shows which one is on.
//
// The onClick listener is added at runtime, so the scene builder never stacks persistent listeners
// (same rationale as MatchLoadButton). Created and wired by
// Tools > RoboSim > Scenes > Build Drive Controls.
[RequireComponent(typeof(Button))]
public class CameraViewToggle : MonoBehaviour
{
    [Tooltip("The free-look field camera (carries TouchCameraController).")]
    [SerializeField] private Camera freeCamera;

    [Tooltip("The robot follow camera (carries RobotChaseCamera).")]
    [SerializeField] private Camera chaseCamera;

    [Tooltip("The driver's view from behind the wall (carries DriverViewCamera). A scene built before it " +
             "has none, and the button then steps through the other two.")]
    [SerializeField] private Camera driverCamera;

    // The view on screen now.
    public CameraView Showing { get; private set; }

    // Applied in Awake, not Start, so the saved view is live before the first frame renders —
    // starting in follow view must not flash a frame of the field overview.
    void Awake()
    {
        GetComponent<Button>().onClick.AddListener(Step);

        if (chaseCamera == null || freeCamera == null)
        {
            // An older field scene that predates the follow camera: hide the button rather than
            // offer a switch that would blank the screen.
            Debug.LogWarning("CameraViewToggle: camera references are not wired — run " +
                             "Tools > RoboSim > Scenes > Build Drive Controls. Hiding the button.", this);
            gameObject.SetActive(false);
            return;
        }

        ApplyView(Usable(CameraViewSettings.View));
    }

    private void Step()
    {
        CameraView next = Usable(CameraViewSettings.Next(Showing));
        CameraViewSettings.View = next;
        ApplyView(next);
    }

    // The driver's view only where the scene has its camera.
    private CameraView Usable(CameraView view) =>
        view == CameraView.Driver && driverCamera == null ? CameraViewSettings.Next(view) : view;

    private void ApplyView(CameraView view)
    {
        Showing = view;
        // Switch the CAMERA COMPONENTS, not the GameObjects: the free camera's object carries the
        // scene's only AudioListener, and deactivating it would take the audio with it. Each view's
        // controller is switched alongside its camera so the idle view stops claiming drags — two
        // live arbiters would both consume the same finger.
        Switch(freeCamera, view == CameraView.Free, freeCamera.GetComponent<TouchCameraController>());
        Switch(chaseCamera, view == CameraView.Follow, chaseCamera.GetComponent<RobotChaseCamera>());
        if (driverCamera != null) Switch(driverCamera, view == CameraView.Driver, driverCamera.GetComponent<DriverViewCamera>());
    }

    private static void Switch(Camera cam, bool on, Behaviour controller)
    {
        cam.enabled = on;
        if (controller != null) controller.enabled = on;
    }
}
