using UnityEngine;

namespace MagicDoor.Door.Feedback
{
    /// <summary>
    /// Drives a looping creak AudioSource in response to door swing progress.
    ///
    /// Wire DoorController.OnSwingProgressChanged (float) → DoorCreakAudio.SetSwingProgress(float)
    /// in the Inspector. No code changes to DoorController are needed.
    ///
    /// The volume and pitch at each swing position are controlled by AnimationCurves,
    /// so the creak character can be tuned entirely in the Inspector without touching code.
    ///
    /// Playback rules:
    ///   • Starts playing the looping clip as soon as progress moves above movementThreshold.
    ///   • Stops when progress drops back to or below movementThreshold.
    ///   • Volume and pitch are re-evaluated every call via their respective curves.
    ///
    /// Inspector wiring required:
    ///   creakSource     → AudioSource on the door with the creak clip assigned,
    ///                     Loop = true, Play On Awake = false, Volume = 0.
    ///   volumeCurve     → Shape the creak loudness over swing progress (0 = closed, 1 = fully open).
    ///   pitchCurve      → Optional pitch variation over swing progress for a more natural creak.
    ///   movementThreshold → Progress value (0–1) below which the door is considered stationary.
    /// </summary>
    public class DoorCreakAudio : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Audio Source")]
        [Tooltip("AudioSource on the door. Assign a looping creak clip. " +
                 "Set Loop = true, Play On Awake = false.")]
        [SerializeField] private AudioSource creakSource;

        [Header("Volume")]
        [Tooltip("Maps swing progress (X: 0–1) to AudioSource volume (Y: 0–1). " +
                 "A bell-curve shape peaks the creak mid-swing and fades at full open/closed.")]
        [SerializeField] private AnimationCurve volumeCurve = new AnimationCurve(
            new Keyframe(0f, 0f),
            new Keyframe(0.15f, 1f),
            new Keyframe(0.85f, 1f),
            new Keyframe(1f, 0f));

        [Header("Pitch")]
        [Tooltip("Maps swing progress (X: 0–1) to AudioSource pitch (Y). " +
                 "Default is flat (1.0 across all progress). Tune for a more natural creak character.")]
        [SerializeField] private AnimationCurve pitchCurve = new AnimationCurve(
            new Keyframe(0f, 1f),
            new Keyframe(1f, 1f));

        [Header("Threshold")]
        [Tooltip("Swing progress (0–1) at or below which the door is treated as stationary " +
                 "and the creak AudioSource is stopped.")]
        [SerializeField] [Range(0f, 0.1f)] private float movementThreshold = 0.01f;

        // ── Public API (wire from DoorController.OnSwingProgressChanged) ───────

        /// <summary>
        /// Called every frame by DoorController.OnSwingProgressChanged.
        /// Drives volume, pitch, and play/stop state of the creak AudioSource.
        /// </summary>
        /// <param name="progress">0–1 rotation progress of the door hinge.</param>
        public void SetSwingProgress(float progress)
        {
            if (creakSource == null) return;

            if (progress <= movementThreshold)
            {
                // Door is effectively closed / stationary — silence and stop.
                creakSource.volume = 0f;
                if (creakSource.isPlaying)
                    creakSource.Stop();
                return;
            }

            // Door is moving — ensure playback and update volume/pitch.
            if (!creakSource.isPlaying)
                creakSource.Play();

            creakSource.volume = volumeCurve.Evaluate(progress);
            creakSource.pitch  = pitchCurve.Evaluate(progress);
        }
    }
}
