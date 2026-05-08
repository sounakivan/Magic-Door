using MagicDoor.Door.Core;
using MagicDoor.Door.Keys;
using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Door.Anchors
{
    /// <summary>
    /// Anchor point for keys. Extends <see cref="BaseAnchor"/>.
    ///
    /// Accepts any <see cref="KeyItem"/> regardless of type — the key type is forwarded
    /// via <see cref="OnCorrectKeyPlaced"/> and consumed by DoorController to determine
    /// which objects to reveal.
    ///
    /// Key removal is gated by <see cref="DoorController"/> via <see cref="SetRemovalAllowed"/>:
    ///   - While the door is closed (progress == 0), removal is enabled so the player can swap keys.
    ///   - While the door is even slightly open (progress > 0), removal is disabled.
    ///
    /// After a key snaps, fires <see cref="OnCorrectKeyPlaced"/> — wired to
    /// <see cref="MagicDoor.Door.Door.DoorController.HandleKeyPlaced"/> in the Inspector.
    ///
    /// When the snapped key is removed, fires <see cref="OnKeyRemoved"/> — wired to
    /// <see cref="MagicDoor.Door.Door.DoorController.HandleKeyRemoved"/> in the Inspector.
    /// </summary>
    public class KeyAnchor : BaseAnchor
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        // ── Public Events ──────────────────────────────────────────────────────

        [Header("Key Events")]
        [Tooltip("Fired after the correct key has snapped into the anchor. "
               + "Wire to DoorController.HandleKeyPlaced() in the Inspector.")]
        public UnityEvent<KeyType> OnCorrectKeyPlaced;

        [Tooltip("Fired after a snapped key is removed by the player. "
               + "Wire to DoorController.HandleKeyRemoved() in the Inspector.")]
        public UnityEvent OnKeyRemoved;

        // ── Lifecycle ──────────────────────────────────────────────────────────

        protected override void Awake()
        {
            base.Awake();
            allowRemoval = true; // Keys are always removable so the player can swap

            OnItemPlaced.AddListener(HandleItemPlaced);
            OnItemRemoved.AddListener(HandleItemRemoved);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            OnItemPlaced.RemoveListener(HandleItemPlaced);
            OnItemRemoved.RemoveListener(HandleItemRemoved);
        }

        // ── BaseAnchor Override ────────────────────────────────────────────────

        protected override bool CanAccept(GrabbableItem item)
        {
            // Accept any KeyItem — the type is forwarded via OnCorrectKeyPlaced
            // and used by DoorController to choose the reveal set.
            return item is KeyItem;
        }

        // ── Private Handlers ───────────────────────────────────────────────────

        private void HandleItemPlaced(GrabbableItem item)
        {
            if (item is not KeyItem key) return;

            // Attach sound is already played by BaseAnchor.PlayAttachFeedback().
            // Broadcast that the correct key is now in the hole.
            OnCorrectKeyPlaced?.Invoke(key.KeyType);
        }

        private void HandleItemRemoved(GrabbableItem item)
        {
            OnKeyRemoved?.Invoke();
        }

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>
        /// Called by DoorController each frame to gate whether the player can remove
        /// the snapped key. When <paramref name="allowed"/> is false, the snapped
        /// item's Grabbable is also immediately disabled so the player cannot even
        /// begin a grab while the door is open.
        /// </summary>
        public void SetRemovalAllowed(bool allowed)
        {
            allowRemoval = allowed;

            if (!allowed && SnappedItem != null)
                SnappedItem.Grabbable.enabled = false;
            // When re-enabling, BaseAnchor's cooldown-based EnableRemoval() handles
            // re-enabling the Grabbable — we only flip the flag here.
        }
    }
}
