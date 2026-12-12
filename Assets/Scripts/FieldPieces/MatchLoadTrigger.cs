using UnityEngine;

public class MatchLoadTrigger : MonoBehaviour
{
    [Header("Link to Main Match Loader")]
    [SerializeField] private MatchLoaderController mainController;

    // The loader this tape belongs to: whose Load Zone it marks (the AI's block task keeps out of an
    // opponent's, SG13).
    public MatchLoaderController Loader => mainController;

    private void OnTriggerEnter(Collider other)
    {
        if (mainController != null)
        {
            mainController.OnTapeEntered(other);
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (mainController != null)
        {
            mainController.OnTapeExited(other);
        }
    }
}