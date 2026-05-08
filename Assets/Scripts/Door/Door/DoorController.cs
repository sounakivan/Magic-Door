using MagicDoor.Door.Anchors;
using MagicDoor.Door.Keys;
using Oculus.Interaction;
using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Door.Door
{
    /// <summary>
    /// Unified door controller and state machine.
    ///
    /// Reads rotation progress from the door hinge transform each frame, mapping
    /// the hinge's current local Y angle against the min/max angles defined on the
    /// OneGrabRotateTransformer. Does NOT drive the hinge — the Meta SDK transformer
    /// owns all physical rotation.
    ///
    /// Listens to KeyAnchor events to know which key (if any) is currently inserted,
    /// and uses that to select which set of objects to reveal when the door opens.
    ///
    /// Gates key removal: while the door is even slightly open (rotationProgress > 0),
    /// the key is locked in the anchor. When the door fully returns to closed
    /// (rotationProgress == 0), the key becomes removable again.
    ///
    /// Locked / Unlocked: disables the GrabInteractable and HandGrabInteractable on the
    /// Door Knob so the player cannot initiate a grab. The Grabbable and
    /// OneGrabRotateTransformer on DoorMesh are left permanently enabled to prevent
    /// the transformer from resetting the DoorMesh transform when toggled.
    ///
    /// Inspector wiring required:
    ///   KeyAnchor.OnCorrectKeyPlaced  →  DoorController.HandleKeyPlaced(KeyType)
    ///   KeyAnchor.OnKeyRemoved        →  DoorController.HandleKeyRemoved()
    /// </summary>
    public class DoorController : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Door Hinge")]
        [Tooltip("The Transform that the OneGrabRotateTransformer physically rotates (the door pivot).")]
        [SerializeField] private Transform hingeTransform;

        [Tooltip("The OneGrabRotateTransformer on the door. Used to read MinAngle and MaxAngle constraint values.")]
        [SerializeField] private OneGrabRotateTransformer rotateTransformer;

        [Tooltip("The GrabInteractable and HandGrabInteractable components on the Door Knob ISDK child. " +
                 "These are disabled when the door is locked so the player cannot initiate a grab. " +
                 "The Grabbable and OneGrabRotateTransformer on DoorMesh are intentionally left untouched " +
                 "to prevent the transformer resetting the DoorMesh local transform on enable/disable.")]
        [SerializeField] private Behaviour[] doorInteractables;

        [Header("Thresholds")]
        [Tooltip("Rotation progress (0–1) at which OnDoorFullyOpen fires and reveal objects activate.")]
        [SerializeField] private float openThreshold = 0.95f;

        [Tooltip("Rotation progress (0–1) at which OnDoorFullyClosed fires and reveal objects deactivate.")]
        [SerializeField] private float closeThreshold = 0.05f;

        [Header("Key Anchor")]
        [Tooltip("The KeyAnchor on this door. Used to gate removal based on door open state.")]
        [SerializeField] private KeyAnchor keyAnchor;

        [Header("Reveal Sets")]
        [Tooltip("GameObjects to activate when the door opens with the Gold key. All must start inactive.")]
        [SerializeField] private GameObject[] goldKeyRevealObjects;

        [Tooltip("GameObjects to activate when the door opens with the Silver key. All must start inactive.")]
        [SerializeField] private GameObject[] silverKeyRevealObjects;

        // ── Public Events (optional — wire to debug/UI listeners if needed) ──

        [Header("Events")]
        [Tooltip("Fired every frame while the door is moving. Value is 0–1 rotation progress.")]
        public UnityEvent<float> OnSwingProgressChanged;

        [Tooltip("Fired once when rotation progress first crosses the open threshold.")]
        public UnityEvent OnDoorFullyOpen;

        [Tooltip("Fired once when rotation progress first drops back below the close threshold.")]
        public UnityEvent OnDoorFullyClosed;

        [Tooltip("Fired when a key is placed in the anchor. Carries the key type.")]
        public UnityEvent<KeyType> OnKeyPlaced;

        [Tooltip("Fired when the placed key is removed from the anchor.")]
        public UnityEvent OnKeyRemoved;

        // ── Private State ──────────────────────────────────────────────────────

        private KeyType _currentKeyType;
        private bool _keyInserted;
        private float _rotationProgress;

        // One-shot threshold guards so events fire exactly once per crossing.
        private bool _openFired;
        private bool _closedFired = true; // begins closed

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        private void Awake()
        {
            SetAllRevealObjectsActive(false);
            SetDoorLocked(true); // Door always starts locked — requires a key to open.
        }

        private void Update()
        {
            if (hingeTransform == null || rotateTransformer == null) return;

            // ── Read current angle from the hinge transform (local Y) ──────────
            float rawAngle = hingeTransform.localEulerAngles.y;

            // localEulerAngles returns 0–360; convert to signed range so negative
            // angles (e.g. -90 swing) are handled correctly.
            if (rawAngle > 180f) rawAngle -= 360f;

            // ── Read constraint bounds from the transformer ────────────────────
            var constraints = rotateTransformer.Constraints;
            float minAngle = constraints.MinAngle.Constrain ? constraints.MinAngle.Value : 0f;
            float maxAngle = constraints.MaxAngle.Constrain ? constraints.MaxAngle.Value : 90f;

            // Guard against a degenerate range
            if (Mathf.Approximately(minAngle, maxAngle)) return;

            _rotationProgress = Mathf.Clamp01(Mathf.InverseLerp(minAngle, maxAngle, rawAngle));

            OnSwingProgressChanged?.Invoke(_rotationProgress);

            // ── Gate key removal based on door state ──────────────────────────
            // As soon as the door moves away from closed, lock the key in.
            // When it returns to fully closed, unlock it.
            if (keyAnchor != null)
            {
                bool doorIsClosed = _rotationProgress <= closeThreshold;
                keyAnchor.SetRemovalAllowed(doorIsClosed);
            }

            // ── Threshold events ──────────────────────────────────────────────
            if (_rotationProgress >= openThreshold && !_openFired)
            {
                _openFired = true;
                _closedFired = false;
                ActivateRevealObjects(_currentKeyType);
                OnDoorFullyOpen?.Invoke();
            }

            if (_rotationProgress <= closeThreshold && !_closedFired)
            {
                _closedFired = true;
                _openFired = false;
                SetAllRevealObjectsActive(false);
                OnDoorFullyClosed?.Invoke();
            }
        }

        // ── Public Handlers (wire from KeyAnchor events in Inspector) ──────────

        /// <summary>
        /// Called by KeyAnchor.OnCorrectKeyPlaced. Stores which key type is inserted.
        /// </summary>
        public void HandleKeyPlaced(KeyType keyType)
        {
            _currentKeyType = keyType;
            _keyInserted = true;
            SetDoorLocked(false); // Key inserted — unlock the door.
            OnKeyPlaced?.Invoke(keyType);
        }

        /// <summary>
        /// Called by KeyAnchor.OnKeyRemoved. Clears key state and deactivates any reveal objects.
        /// </summary>
        public void HandleKeyRemoved()
        {
            _keyInserted = false;
            SetDoorLocked(true); // Key removed — re-lock the door.
            SetAllRevealObjectsActive(false);

            // Reset threshold guards so a new key can trigger reveals from scratch.
            _openFired = false;
            _closedFired = true;

            OnKeyRemoved?.Invoke();
        }

        // ── Reveal Logic ───────────────────────────────────────────────────────

        private void ActivateRevealObjects(KeyType keyType)
        {
            // Clear both sets, then activate the correct one.
            SetRevealSetActive(goldKeyRevealObjects, false);
            SetRevealSetActive(silverKeyRevealObjects, false);

            switch (keyType)
            {
                case KeyType.Gold:
                    SetRevealSetActive(goldKeyRevealObjects, true);
                    break;
                case KeyType.Silver:
                    SetRevealSetActive(silverKeyRevealObjects, true);
                    break;
            }
        }

        private void SetAllRevealObjectsActive(bool active)
        {
            SetRevealSetActive(goldKeyRevealObjects, active);
            SetRevealSetActive(silverKeyRevealObjects, active);
        }

        private void SetRevealSetActive(GameObject[] set, bool active)
        {
            if (set == null) return;
            foreach (var obj in set)
            {
                if (obj != null)
                    obj.SetActive(active);
            }
        }

        // ── Helpers ────────────────────────────────────────────────────────────

        /// <summary>
        /// Enables or disables the interactable components on the Door Knob to enforce
        /// locked/unlocked state. Targets the GrabInteractable and HandGrabInteractable
        /// so the ISDK cannot detect a grab attempt. The Grabbable and
        /// OneGrabRotateTransformer on DoorMesh are intentionally left enabled at all
        /// times to avoid the transformer resetting the DoorMesh local transform.
        /// </summary>
        private void SetDoorLocked(bool locked)
        {
            if (doorInteractables == null) return;
            foreach (var interactable in doorInteractables)
            {
                if (interactable != null)
                    interactable.enabled = !locked;
            }
        }

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>Current 0–1 rotation progress of the door hinge.</summary>
        public float RotationProgress => _rotationProgress;

        /// <summary>Whether a key is currently inserted in the anchor.</summary>
        public bool KeyInserted => _keyInserted;
    }
}
