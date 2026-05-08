using System.Collections;
using MagicDoor.Door.Core;
using Oculus.Interaction;
using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Door.Core
{
    /// <summary>
    /// Abstract base class for all snap anchor points in the door system.
    ///
    /// Owns the full snap contract:
    ///   1. Proximity detection — checks each frame whether an unsnapped
    ///      <see cref="GrabbableItem"/> is within <see cref="snapRadius"/> of
    ///      <see cref="snapPoint"/>.
    ///   2. Acceptance — delegates to <see cref="CanAccept"/> (implemented by subclasses).
    ///   3. Snap — disables the item's <see cref="Grabbable"/>, parents it to
    ///      <see cref="snapPoint"/>, and lerps it into place.
    ///   4. Removal — if <see cref="allowRemoval"/> is true and the player grabs
    ///      the snapped item, it is unparented and its Grabbable re-enabled.
    ///   5. Events — fires <see cref="OnItemPlaced"/> and <see cref="OnItemRemoved"/>
    ///      for downstream listeners.
    ///
    /// Subclasses define only <see cref="CanAccept"/> and any post-snap logic.
    /// No <c>Find</c>, <c>FindObjectOfType</c>, or tag lookups are used.
    /// </summary>
    public abstract class BaseAnchor : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Snap Configuration")]
        [Tooltip("The world-space point to which accepted items snap.")]
        [SerializeField] private Transform snapPoint;

        [Tooltip("Radius around snapPoint in which proximity is detected.")]
        [SerializeField] private float snapRadius = 0.15f;

        [Tooltip("How long (seconds) the lerp-to-snap animation takes.")]
        [SerializeField] private float snapDuration = 0.15f;

        [Tooltip("If true, the player can re-grab a snapped item to remove it.")]
        [SerializeField] protected bool allowRemoval = false;

        [Tooltip("Seconds to wait after snapping before the player can re-grab and remove the item. " +
                 "Prevents the grip button being held through snap from immediately triggering removal.")]
        [SerializeField] private float removalCooldown = 0.6f;

        [Tooltip("Seconds after releasing a snapped item before proximity detection resumes. " +
                 "Prevents the item from immediately re-snapping while the player is still holding it " +
                 "inside the snap radius.")]
        [SerializeField] private float postReleaseCooldown = 0.8f;

        [Header("Candidate Source")]
        [Tooltip("All GrabbableItems in the scene that this anchor should check for proximity. " +
                 "Assign in the Inspector — no FindObjectsOfType used at runtime.")]
        [SerializeField] private GrabbableItem[] candidates;

        // ── Public Events ──────────────────────────────────────────────────────

        [Header("Events")]
        [Tooltip("Fired after an item successfully snaps to this anchor.")]
        public UnityEvent<GrabbableItem> OnItemPlaced;

        [Tooltip("Fired after a snapped item is removed from this anchor.")]
        public UnityEvent<GrabbableItem> OnItemRemoved;

        // ── Private State ──────────────────────────────────────────────────────

        private GrabbableItem _snappedItem;
        private bool _isSnapping;

        // After snapping with allowRemoval=true, we wait removalCooldown seconds before
        // subscribing to the item's grab event. This ensures the grip button the player
        // used to carry the key has been physically released before we listen for
        // intentional removal — preventing the held grip from triggering a removal loop.
        private float _removalCooldownTimer;

        // After releasing a snapped item, we block proximity detection for postReleaseCooldown
        // seconds. Without this, the very next Update() would re-snap the item because the
        // player's grip is still held and the key hasn't moved away yet.
        private float _postReleaseCooldownTimer;

        // Tracks whether we currently have an active removal subscription on the snapped item's
        // Grabbable. Used by SetRemovalAllowed to correctly re-subscribe when needed.
        private bool _removalSubscribed;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        protected virtual void Awake() { }

        protected virtual void OnDestroy()
        {
            // Clean up any pending removal subscription so we don't get
            // callbacks after the anchor is destroyed.
            if (_snappedItem != null)
                _snappedItem.Grabbable.WhenPointerEventRaised -= HandleSnappedItemGrabEvent;
        }

        private void Update()
        {
            // ── Post-release cooldown ──────────────────────────────────────────
            // Block proximity detection briefly after releasing an item so it
            // cannot immediately re-snap while the player's grip is still held.
            if (_postReleaseCooldownTimer > 0f)
            {
                _postReleaseCooldownTimer -= Time.deltaTime;
                return;
            }

            // ── Removal cooldown tick ──────────────────────────────────────────
            // Once the timer expires, subscribe to the item's grab event so only
            // a fresh grip (after the player has released the carry grip) triggers removal.
            if (_removalCooldownTimer > 0f)
            {
                _removalCooldownTimer -= Time.deltaTime;
                if (_removalCooldownTimer <= 0f)
                    EnableRemoval();
            }

            // ── Snap path: proximity check on candidates ───────────────────────
            if (_snappedItem != null || _isSnapping) return;

            foreach (var candidate in candidates)
            {
                if (candidate == null) continue;
                if (!candidate.IsGrabbed) continue; // only try to snap while held
                if (!CanAccept(candidate)) continue;

                float dist = Vector3.Distance(candidate.transform.position, snapPoint.position);
                if (dist <= snapRadius)
                {
                    StartCoroutine(SnapItem(candidate));
                    break;
                }
            }
        }

        // ── Abstract ───────────────────────────────────────────────────────────

        /// <summary>
        /// Subclasses return true if <paramref name="item"/> is a valid item for this anchor.
        /// Called only while the item is held and inside <see cref="snapRadius"/>.
        /// </summary>
        protected abstract bool CanAccept(GrabbableItem item);

        // ── Snap / Release ─────────────────────────────────────────────────────

        private IEnumerator SnapItem(GrabbableItem item)
        {
            _isSnapping = true;
            _snappedItem = item;
            _removalSubscribed = false;

            // Unsubscribe from any lingering removal handler from a prior snap cycle.
            item.Grabbable.WhenPointerEventRaised -= HandleSnappedItemGrabEvent;

            // Disable grabbing during the lerp. This fires Unselect on the Grabbable,
            // setting item.IsGrabbed = false via WhenPointerEventRaised.
            item.Grabbable.enabled = false;

            Vector3 startPos = item.transform.position;
            Quaternion startRot = item.transform.rotation;
            float elapsed = 0f;

            while (elapsed < snapDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.SmoothStep(0f, 1f, elapsed / snapDuration);
                item.transform.position = Vector3.Lerp(startPos, snapPoint.position, t);
                item.transform.rotation = Quaternion.Lerp(startRot, snapPoint.rotation, t);
                yield return null;
            }

            // Final placement
            item.transform.SetParent(snapPoint, worldPositionStays: true);
            item.transform.localPosition = Vector3.zero;
            item.transform.localRotation = Quaternion.identity;

            // Do NOT re-enable Grabbable here immediately.
            // Start the cooldown timer — EnableRemoval() will subscribe to
            // WhenPointerEventRaised once the player has had time to release the grip button.
            if (allowRemoval)
                _removalCooldownTimer = removalCooldown;

            item.PlayAttachFeedback();
            _isSnapping = false;

            OnItemPlaced?.Invoke(item);
        }

        /// <summary>
        /// Called once the removal cooldown expires. Re-enables the item's Grabbable
        /// and subscribes to its grab event — so only a FRESH grip triggers removal.
        /// Safe to call multiple times; guards against double-subscription.
        /// </summary>
        private void EnableRemoval()
        {
            if (!allowRemoval || _snappedItem == null) return;
            if (_removalSubscribed) return; // already subscribed, don't double-subscribe

            _snappedItem.Grabbable.enabled = true;
            _snappedItem.Grabbable.WhenPointerEventRaised += HandleSnappedItemGrabEvent;
            _removalSubscribed = true;
        }

        /// <summary>
        /// Invoked by the snapped item's Grabbable when a new Select event fires.
        /// Only a deliberate re-grab (after the cooldown) reaches this handler.
        /// </summary>
        private void HandleSnappedItemGrabEvent(PointerEvent evt)
        {
            if (evt.Type != PointerEventType.Select) return;

            // Unsubscribe immediately so we don't receive further events during teardown.
            _snappedItem.Grabbable.WhenPointerEventRaised -= HandleSnappedItemGrabEvent;
            _removalSubscribed = false;
            ReleaseSnappedItem();
        }

        private void ReleaseSnappedItem()
        {
            var item = _snappedItem;
            _snappedItem = null;
            _removalCooldownTimer = 0f;
            _removalSubscribed = false;

            // Block proximity detection so the item cannot re-snap on the next frame
            // while the player's grip is still held inside the snap radius.
            _postReleaseCooldownTimer = postReleaseCooldown;

            // Ensure the subscription is always cleaned up.
            item.Grabbable.WhenPointerEventRaised -= HandleSnappedItemGrabEvent;

            item.transform.SetParent(null, worldPositionStays: true);
            OnItemRemoved?.Invoke(item);
        }

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>
        /// Called by external controllers (e.g. DoorController) to gate whether the
        /// currently snapped item can be removed by the player.
        ///
        /// Disabling: immediately disables the Grabbable so the player can't even
        /// begin a grab attempt, and removes the removal subscription.
        ///
        /// Re-enabling: re-enables the Grabbable and re-subscribes the grab handler
        /// if an item is snapped. Uses a short cooldown so a grip that was active
        /// at the moment of re-enable doesn't immediately count as a removal grab.
        /// </summary>
        public void SetRemovalAllowed(bool allowed)
        {
            allowRemoval = allowed;

            if (!allowed)
            {
                // Lock the key in immediately.
                if (_snappedItem != null && _removalSubscribed)
                {
                    _snappedItem.Grabbable.WhenPointerEventRaised -= HandleSnappedItemGrabEvent;
                    _removalSubscribed = false;
                }
                if (_snappedItem != null)
                    _snappedItem.Grabbable.enabled = false;

                // Discard any pending cooldown — we don't want EnableRemoval() firing
                // after the door has started opening.
                _removalCooldownTimer = 0f;
            }
            else
            {
                // Re-enable removal. Use the removalCooldown so that if the player's hand
                // happens to still be inside the collider when the door closes, the grip
                // they are holding doesn't immediately trigger a removal.
                if (_snappedItem != null && !_removalSubscribed)
                    _removalCooldownTimer = removalCooldown;
            }
        }

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>The item currently snapped to this anchor, or null if empty.</summary>
        public GrabbableItem SnappedItem => _snappedItem;

        /// <summary>True if an item is currently snapped to this anchor.</summary>
        public bool HasItem => _snappedItem != null;
    }
}
