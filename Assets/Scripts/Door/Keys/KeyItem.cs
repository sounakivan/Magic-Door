using MagicDoor.Door.Core;
using UnityEngine;

namespace MagicDoor.Door.Keys
{
    /// <summary>
    /// A key that the player can grab and insert into a <see cref="MagicDoor.Door.Anchors.KeyAnchor"/>.
    ///
    /// Extends <see cref="GrabbableItem"/>. Adds:
    ///   - A <see cref="KeyType"/> property used by the anchor for acceptance validation.
    ///   - A <see cref="PlayInsertAnimation"/> coroutine that animates the key
    ///     nudging forward and rotating slightly when placed, giving tactile feedback.
    ///
    /// Prefab variant pattern:
    ///   KeyItem_Base  — base prefab (this script, mesh, AudioSource, Grabbable rig)
    ///   KeyItem_Gold  — variant: keyType = Gold, gold material
    ///   KeyItem_Silver — variant: keyType = Silver, silver material
    /// </summary>
    public class KeyItem : GrabbableItem
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Key Identity")]
        [Tooltip("Which type this key is. Set per prefab variant.")]
        [SerializeField] private KeyType keyType;

        // ── Public Property ────────────────────────────────────────────────────

        /// <summary>The type of this key. Used by KeyAnchor to validate acceptance.</summary>
        public KeyType KeyType => keyType;

        // ── GrabbableItem Overrides ────────────────────────────────────────────

        protected override void OnGrabBegin()
        {
            // Base class already played grab audio/haptics.
            // Additional key-specific grab VFX could be triggered here.
        }

        protected override void OnGrabEnd()
        {
            // Explicitly overridden — releasing a key must NOT trigger anchor snapping.
            // Snapping is driven entirely by BaseAnchor's proximity check.
        }
    }
}
