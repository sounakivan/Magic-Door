using UnityEngine;

namespace MagicDoor.Door.Feedback
{
    /// <summary>
    /// Per-object feedback data asset. Assign one instance per grabbable prefab via the Inspector.
    /// No global audio manager or singleton — each object reads its own asset.
    /// </summary>
    [CreateAssetMenu(fileName = "GrabbableFeedbackData", menuName = "Magic Door/Grabbable Feedback Data")]
    public class GrabbableFeedbackData : ScriptableObject
    {
        [Header("Audio — Hover")]
        [Tooltip("Played when the player's hand enters proximity range.")]
        public AudioClip hoverSound;

        [Header("Audio — Grab")]
        [Tooltip("Played the moment the player grabs this object.")]
        public AudioClip grabSound;

        [Header("Audio — Attach")]
        [Tooltip("Played when the object snaps into an anchor point.")]
        public AudioClip attachSound;

        [Header("Haptic — Hover")]
        [Range(0f, 1f)]
        [Tooltip("Controller vibration amplitude on hover.")]
        public float hoverHapticAmplitude = 0.1f;

        [Tooltip("Duration in seconds of the hover haptic pulse.")]
        public float hoverHapticDuration = 0.05f;

        [Header("Haptic — Grab")]
        [Range(0f, 1f)]
        [Tooltip("Controller vibration amplitude on grab.")]
        public float grabHapticAmplitude = 0.5f;

        [Tooltip("Duration in seconds of the grab haptic pulse.")]
        public float grabHapticDuration = 0.1f;

        [Header("Haptic — Attach")]
        [Range(0f, 1f)]
        [Tooltip("Controller vibration amplitude on anchor attach.")]
        public float attachHapticAmplitude = 0.8f;

        [Tooltip("Duration in seconds of the attach haptic pulse.")]
        public float attachHapticDuration = 0.15f;
    }
}
