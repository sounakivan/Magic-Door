using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Wrench
{
    /// <summary>
    /// A fastener the torque wrench can seat onto — a nut, a bolt head, a wheel stud.
    ///
    /// Owns three things: where the socket lands (<see cref="Seat"/>), which way the fastener
    /// turns (<see cref="AxisWorld"/>), and whether it is currently taken.
    ///
    /// The seat carries a full pose, not just a position. On attach the wrench is moved so its
    /// socket attach point matches this seat exactly in position *and* rotation — the same
    /// contract <c>BaseAnchor.SnapItem</c> uses in the door system. That is what makes the
    /// wrench's lever arm end up in the plane perpendicular to the bolt rather than pointing
    /// down into it.
    ///
    /// Occupancy is first-come. <see cref="TryOccupy"/> is the only way in, so two wrenches can
    /// never both believe they hold the same bolt.
    ///
    /// Setup:
    ///   • Seat's chosen Rotation Axis must point along the fastener's shaft (out of the hole).
    ///   • Seat's remaining axes decide where the wrench's shaft lies at rest angle. Point one of
    ///     them along the direction you want the handle to start in.
    /// </summary>
    public class BoltAnchor : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Seat")]
        [Tooltip("The pose the wrench's socket attach point is moved onto. Leave empty to use this " +
                 "object's own transform.")]
        [SerializeField] private Transform seat;

        [Tooltip("Which local axis of the Seat runs along the fastener's shaft. The wrench rotates " +
                 "about this axis, and its handle sweeps the plane perpendicular to it.")]
        [SerializeField] private LocalAxis rotationAxis = LocalAxis.Forward;

        [Header("Specification")]
        [Tooltip("The torque this fastener is specified to, in the gauge's units. Surfaced as data " +
                 "for listeners and readouts; it does not gate attachment or the click.")]
        [SerializeField] private float specTorque = 150f;

        [Tooltip("Uncheck to make this anchor refuse the wrench without having to remove it.")]
        [SerializeField] private bool acceptsWrench = true;

        // ── Public Events ──────────────────────────────────────────────────────

        [Header("Events")]
        [Tooltip("Fired when a wrench seats onto this anchor.")]
        public UnityEvent OnWrenchAttached;

        [Tooltip("Fired when the wrench leaves this anchor.")]
        public UnityEvent OnWrenchDetached;

        // ── Private State ──────────────────────────────────────────────────────

        private WrenchSocketAttach _occupant;

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>The pose the wrench's socket attach point is aligned to.</summary>
        public Transform Seat => seat != null ? seat : transform;

        /// <summary>The fastener's turning axis in world space.</summary>
        public Vector3 AxisWorld => rotationAxis.ToWorld(Seat);

        /// <summary>
        /// The fastener's turning axis in the seat's own space. Preferred when storing the wrench's
        /// attached pose, so a bolt that itself moves carries the wrench along with it.
        /// </summary>
        public Vector3 AxisLocal => rotationAxis.ToVector();

        /// <summary>The torque this fastener is specified to. Data only.</summary>
        public float SpecTorque => specTorque;

        /// <summary>Whether a wrench is currently seated here.</summary>
        public bool IsOccupied => _occupant != null;

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>Whether this anchor would accept <paramref name="socket"/> right now.</summary>
        public bool CanAccept(WrenchSocketAttach socket)
        {
            return acceptsWrench && socket != null && _occupant == null;
        }

        /// <summary>
        /// Claims this anchor for <paramref name="socket"/>. Returns false if it was already taken
        /// or is refusing wrenches, in which case the caller must not treat itself as attached.
        /// </summary>
        public bool TryOccupy(WrenchSocketAttach socket)
        {
            if (!CanAccept(socket)) return false;

            _occupant = socket;
            OnWrenchAttached?.Invoke();
            return true;
        }

        /// <summary>
        /// Releases this anchor. Ignores calls from anything that is not the current occupant, so a
        /// stale reference cannot free a bolt another wrench now holds.
        /// </summary>
        public void Release(WrenchSocketAttach socket)
        {
            if (_occupant != socket) return;

            _occupant = null;
            OnWrenchDetached?.Invoke();
        }

        /// <summary>Allows or refuses future attachment. Does not evict a wrench already seated.</summary>
        public void SetAcceptsWrench(bool accepts)
        {
            acceptsWrench = accepts;
        }

        // ── Editor ─────────────────────────────────────────────────────────────

        private void OnDrawGizmosSelected()
        {
            Transform s = Seat;
            Gizmos.color = Color.cyan;
            Gizmos.DrawRay(s.position, AxisWorld * 0.08f);
            Gizmos.DrawWireSphere(s.position, 0.01f);
        }
    }
}
