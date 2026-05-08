using MagicDoor.Door.Door;
using UnityEngine;

namespace MagicDoor.Door.Feedback
{
    /// <summary>
    /// Persistent lock-state indicator for the door knob.
    ///
    /// Canvas behaviour (always visible, reflects current state):
    ///   Locked   → lockedCanvas is shown, unlockedCanvas is hidden.
    ///   Unlocked → unlockedCanvas is shown, lockedCanvas is hidden.
    ///
    ///   Lock state is polled from DoorController.KeyInserted every frame, so the
    ///   canvas stays correct regardless of Inspector event wiring. The public
    ///   HandleLocked / HandleUnlocked methods are kept as an optional fast-path
    ///   if you want to wire DoorController events in the Inspector as well.
    ///
    /// Audio (trigger only):
    ///   The locked sound plays once when a hand/controller enters the knob's sphere
    ///   trigger while the door is locked. It never plays when the door is unlocked.
    ///   A cooldown prevents spam if the hand lingers inside the trigger volume.
    ///
    /// Inspector wiring required:
    ///   doorController  → DoorController on this door
    ///   lockedCanvas    → World-Space Canvas with a locked-padlock icon
    ///   unlockedCanvas  → World-Space Canvas with an unlocked-padlock icon (optional)
    ///   lockedSound     → AudioClip to play when the knob is reached for while locked
    ///   audioSource     → AudioSource on this knob
    ///
    /// Physics setup required:
    ///   • The sphere collider on the Door Knob must have "Is Trigger" checked.
    ///   • The knob's layer must overlap with the OVR hand/controller physics layers
    ///     in Edit → Project Settings → Physics (Layer Collision Matrix).
    ///
    /// Note: Making the collider a trigger does not break Meta SDK grab detection.
    /// GrabInteractable uses its own proximity/raycast system, not OnTriggerEnter.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class LockedKnobFeedback : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Door Reference")]
        [Tooltip("The DoorController that owns this knob. Polled every frame to keep the " +
                 "canvas in sync with the actual locked state.")]
        [SerializeField] private DoorController doorController;

        [Header("UI Canvases")]
        [Tooltip("World-Space Canvas shown while the door is locked (locked-padlock icon).")]
        [SerializeField] private GameObject lockedCanvas;

        [Tooltip("World-Space Canvas shown while the door is unlocked (unlocked-padlock icon). Optional.")]
        [SerializeField] private GameObject unlockedCanvas;

        [Header("Audio")]
        [Tooltip("One-shot clip played when the player reaches for the knob while the door is locked.")]
        [SerializeField] private AudioClip lockedSound;

        [Tooltip("AudioSource used to play the locked sound. " +
                 "Can be shared with the GrabbableItem AudioSource on the knob.")]
        [SerializeField] private AudioSource audioSource;

        [Header("Cooldown")]
        [Tooltip("Minimum seconds between repeated locked-sound plays. Prevents audio spam " +
                 "when the hand re-enters the trigger volume quickly.")]
        [SerializeField] private float soundCooldown = 1.5f;

        // ── Private State ──────────────────────────────────────────────────────

        private bool _isLocked = true;
        private float _lastPlayTime = -99f;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        private void Awake()
        {
            if (audioSource == null)
                audioSource = GetComponent<AudioSource>();
        }

        private void Start()
        {
            // ── Diagnostic: catch missing Inspector wiring immediately ─────────
            if (doorController == null)
                Debug.LogError(
                    $"[LockedKnobFeedback] 'Door Controller' is NOT assigned on '{gameObject.name}'. " +
                    "The canvas will be permanently locked. " +
                    "Drag the DoorController component into the Door Controller field in the Inspector.",
                    this);

            if (lockedCanvas == null)
                Debug.LogWarning(
                    $"[LockedKnobFeedback] 'Locked Canvas' is not assigned on '{gameObject.name}'.", this);

            // Initialise canvas state immediately so there is no one-frame flicker.
            SyncLockedState();
        }

        private void Update()
        {
            // Poll DoorController.KeyInserted every frame so the canvas always
            // reflects the true locked state — no Inspector event wiring required.
            // ApplyLockedState is only called when the state actually changes,
            // so there is no per-frame cost beyond a single bool comparison.
            SyncLockedState();
        }

        /// <summary>
        /// Reads the current locked state from DoorController and applies it if
        /// it differs from the cached value. Safe to call every frame.
        /// </summary>
        private void SyncLockedState()
        {
            // If doorController is null this always evaluates to true (permanently locked).
            // The Start() warning above will flag this case.
            bool locked = doorController == null || !doorController.KeyInserted;

            if (locked != _isLocked)
            {
                Debug.Log(
                    $"[LockedKnobFeedback] State changed on '{gameObject.name}': " +
                    $"{(_isLocked ? "LOCKED" : "UNLOCKED")} → {(locked ? "LOCKED" : "UNLOCKED")} " +
                    $"(KeyInserted={doorController?.KeyInserted})",
                    this);
                ApplyLockedState(locked);
            }
        }

        // ── Public Handlers (wire from DoorController events in Inspector) ─────

        /// <summary>
        /// Call from DoorController.OnKeyPlaced (via UnityEvent in the Inspector).
        /// Switches the canvas to the unlocked icon.
        /// The KeyType argument from OnKeyPlaced is ignored — use the overload below
        /// if you wire via a dynamic event; for a static/void binding use HandleUnlocked().
        /// </summary>
        public void HandleUnlocked()
        {
            ApplyLockedState(false);
        }

        /// <summary>
        /// Overload that accepts the KeyType parameter emitted by OnKeyPlaced,
        /// so it can be used as a dynamic UnityEvent<KeyType> target directly.
        /// </summary>
        public void HandleUnlocked(Keys.KeyType _)
        {
            ApplyLockedState(false);
        }

        /// <summary>
        /// Call from DoorController.OnKeyRemoved (via UnityEvent in the Inspector).
        /// Switches the canvas back to the locked icon.
        /// </summary>
        public void HandleLocked()
        {
            ApplyLockedState(true);
        }

        // ── Trigger Detection (audio only) ─────────────────────────────────────

        private void OnTriggerEnter(Collider other)
        {
            // Play the locked sound only when the user reaches for the knob while locked.
            // Canvas state is unaffected — it always reflects the current lock state.
            if (_isLocked)
                TryPlayLockedSound();
        }

        // ── Helpers ────────────────────────────────────────────────────────────

        /// <summary>
        /// Applies locked/unlocked state to both canvases and caches the flag.
        /// </summary>
        private void ApplyLockedState(bool locked)
        {
            _isLocked = locked;
            SetCanvas(lockedCanvas,   locked);
            SetCanvas(unlockedCanvas, !locked);
        }

        /// <summary>
        /// Plays the locked sound once, guarded by a cooldown so rapid trigger
        /// re-entries don't stack audio calls.
        /// </summary>
        private void TryPlayLockedSound()
        {
            if (lockedSound == null || audioSource == null) return;
            if (Time.time - _lastPlayTime < soundCooldown) return;

            audioSource.PlayOneShot(lockedSound);
            _lastPlayTime = Time.time;
        }

        private static void SetCanvas(GameObject canvas, bool active)
        {
            if (canvas != null)
                canvas.SetActive(active);
        }
    }
}
