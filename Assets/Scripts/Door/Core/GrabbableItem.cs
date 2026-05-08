using System.Collections;
using MagicDoor.Door.Feedback;
using Oculus.Interaction;
using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Door.Core
{
    /// <summary>
    /// Abstract base class for all interactive grabbable objects in the door system.
    ///
    /// Uses composition with the Meta Interaction SDK v201 <see cref="Grabbable"/> building block.
    /// Subscribes to <see cref="Grabbable.WhenPointerEventRaised"/> to detect grab and release,
    /// then plays per-object audio and haptic feedback defined in the injected
    /// <see cref="GrabbableFeedbackData"/> ScriptableObject.
    ///
    /// Subclasses override <see cref="OnGrabBegin"/> and <see cref="OnGrabEnd"/> to add
    /// object-specific behaviour without re-implementing feedback logic.
    /// </summary>
    [RequireComponent(typeof(Grabbable))]
    [RequireComponent(typeof(AudioSource))]
    public abstract class GrabbableItem : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Feedback")]
        [Tooltip("Per-object ScriptableObject that defines audio clips and haptic values.")]
        [SerializeField] private GrabbableFeedbackData feedbackData;

        [Tooltip("AudioSource used to play all grab feedback clips. Auto-populated from RequireComponent.")]
        [SerializeField] private AudioSource audioSource;

        // ── Public Events ──────────────────────────────────────────────────────

        [Header("Events")]
        [Tooltip("Fired the moment this object is grabbed.")]
        public UnityEvent OnGrabbed;

        [Tooltip("Fired the moment this object is released.")]
        public UnityEvent OnReleased;

        // ── Private State ──────────────────────────────────────────────────────

        private Grabbable _grabbable;
        private bool _isGrabbed;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        protected virtual void Awake()
        {
            _grabbable = GetComponent<Grabbable>();
            if (audioSource == null)
                audioSource = GetComponent<AudioSource>();

            _grabbable.WhenPointerEventRaised += HandlePointerEvent;
        }

        protected virtual void OnDestroy()
        {
            if (_grabbable != null)
                _grabbable.WhenPointerEventRaised -= HandlePointerEvent;
        }

        // ── Event Handling ─────────────────────────────────────────────────────

        private void HandlePointerEvent(PointerEvent args)
        {
            switch (args.Type)
            {
                case PointerEventType.Select:
                    if (_isGrabbed) return;
                    _isGrabbed = true;
                    PlayAudio(feedbackData != null ? feedbackData.grabSound : null);
                    TriggerHaptic(
                        feedbackData != null ? feedbackData.grabHapticAmplitude : 0f,
                        feedbackData != null ? feedbackData.grabHapticDuration : 0f);
                    OnGrabbed?.Invoke();
                    OnGrabBegin();
                    break;

                case PointerEventType.Unselect:
                    if (!_isGrabbed) return;
                    _isGrabbed = false;
                    OnReleased?.Invoke();
                    OnGrabEnd();
                    break;

                case PointerEventType.Hover:
                    PlayAudio(feedbackData != null ? feedbackData.hoverSound : null);
                    TriggerHaptic(
                        feedbackData != null ? feedbackData.hoverHapticAmplitude : 0f,
                        feedbackData != null ? feedbackData.hoverHapticDuration : 0f);
                    break;
            }
        }

        // ── Subclass Hooks ─────────────────────────────────────────────────────

        /// <summary>Called once when a grab begins. Override for object-specific grab behaviour.</summary>
        protected virtual void OnGrabBegin() { }

        /// <summary>Called once when a grab ends. Override for object-specific release behaviour.</summary>
        protected virtual void OnGrabEnd() { }

        // ── Feedback Helpers ───────────────────────────────────────────────────

        /// <summary>
        /// Plays a one-shot audio clip on the object's AudioSource.
        /// Safe to call with a null clip.
        /// </summary>
        protected void PlayAudio(AudioClip clip)
        {
            if (clip == null || audioSource == null) return;
            audioSource.PlayOneShot(clip);
        }

        /// <summary>
        /// Triggers a haptic pulse on both controllers for <paramref name="duration"/> seconds,
        /// then stops. Uses <see cref="OVRInput.SetControllerVibration"/>.
        /// </summary>
        protected void TriggerHaptic(float amplitude, float duration)
        {
            if (amplitude <= 0f || duration <= 0f) return;
            StartCoroutine(HapticCoroutine(amplitude, duration));
        }

        /// <summary>Plays attach feedback — call from subclass after snapping to anchor.</summary>
        public void PlayAttachFeedback()
        {
            PlayAudio(feedbackData != null ? feedbackData.attachSound : null);
            TriggerHaptic(
                feedbackData != null ? feedbackData.attachHapticAmplitude : 0f,
                feedbackData != null ? feedbackData.attachHapticDuration : 0f);
        }

        private IEnumerator HapticCoroutine(float amplitude, float duration)
        {
            OVRInput.SetControllerVibration(1f, amplitude, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(1f, amplitude, OVRInput.Controller.LTouch);
            yield return new WaitForSeconds(duration);
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.LTouch);
        }

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>Whether this item is currently being held by the player.</summary>
        public bool IsGrabbed => _isGrabbed;

        /// <summary>The underlying Interaction SDK Grabbable component.</summary>
        public Grabbable Grabbable => _grabbable;
    }
}
