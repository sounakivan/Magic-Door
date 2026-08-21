using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Wrench
{
    /// <summary>
    /// The socket end's attachment mechanism. Seats the wrench onto a <see cref="BoltAnchor"/> and,
    /// while seated, owns the wrench's pose as a function of one number: <see cref="BoltAngle"/>.
    ///
    /// Deliberately passive — it has no Update. <see cref="TorqueWrenchController"/> decides when to
    /// look for anchors (only while the wrench is held by the handle end, so the socket is free) and
    /// when to let go. That keeps the dependency one-way: the controller and the grab transformer
    /// both call in here, and this component calls neither of them back.
    ///
    /// Two details worth knowing:
    ///
    /// The attached pose is stored seat-relative, not in world space, so a bolt on something that
    /// moves — a wheel, a hinged panel — carries the wrench with it instead of leaving it floating
    /// at stale world coordinates.
    ///
    /// Attachment preserves the spin already applied about the bolt axis. Aligning the socket to the
    /// seat pose outright would snap the handle round to the seat's rest direction, which reads as
    /// the wrench violently swinging on contact. Instead the entry spin is measured and folded into
    /// the stored base pose, so only the off-axis tilt and the position are corrected.
    ///
    /// Setup:
    ///   Attach Point must be a child of the wrench root positioned at the socket opening, with its
    ///   forward axis pointing out of the socket. For the supplied prefab that is the wrench's local
    ///   -Y, so a local rotation of (90, 0, 0) puts its +Z there.
    ///
    ///   Keep the wrench root at uniform scale 1; the offset maths does not compensate for scale.
    /// </summary>
    public class WrenchSocketAttach : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("References")]
        [Tooltip("The wrench root that gets moved onto the bolt. Leave empty to use this object's transform.")]
        [SerializeField] private Transform wrenchRoot;

        [Tooltip("Child transform at the socket opening. Its pose is what gets aligned to the anchor's " +
                 "seat, so its orientation determines how the wrench sits on the fastener.")]
        [SerializeField] private Transform attachPoint;

        [Tooltip("Anchors this wrench can seat onto. Assigned explicitly rather than discovered at " +
                 "runtime, matching the no-FindObjectsOfType convention used by the door anchors.")]
        [SerializeField] private BoltAnchor[] candidateAnchors;

        [Header("Attachment")]
        [Tooltip("How close the attach point must come to a seat before the wrench snaps on, in metres.")]
        [SerializeField, Min(0.001f)] private float attachRadius = 0.06f;

        [Tooltip("Multiple of the attach radius the socket must clear before it may re-seat on the " +
                 "anchor it just left. Without this the wrench re-attaches on the very next frame, " +
                 "because pulling away moves the hand while the wrench is still sitting on the seat.")]
        [SerializeField, Min(1f)] private float reattachHysteresis = 2.5f;

        // ── Public Events ──────────────────────────────────────────────────────

        [Header("Events")]
        [Tooltip("Fired when the wrench seats onto an anchor.")]
        public UnityEvent OnAttached;

        [Tooltip("Fired when the wrench leaves an anchor.")]
        public UnityEvent OnDetached;

        // ── Private State ──────────────────────────────────────────────────────

        private BoltAnchor _anchor;
        private float _boltAngle;

        /// <summary>
        /// The anchor most recently left, refused until the socket has genuinely cleared it. Detaching
        /// moves the hand, not the wrench — the wrench stays pinned at the seat until free carry takes
        /// over — so without this the next proximity scan finds it still in range and re-seats it.
        /// </summary>
        private BoltAnchor _blockedAnchor;

        // The zero-angle pose, held in the seat's frame rather than the world's.
        private Vector3 _baseOffsetInSeat;
        private Quaternion _baseRotationInSeat;

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>Whether the wrench is currently seated on a bolt.</summary>
        public bool IsAttached => _anchor != null;

        /// <summary>The anchor the wrench is seated on, or null.</summary>
        public BoltAnchor Anchor => _anchor;

        /// <summary>
        /// Degrees turned about the bolt axis from the pose at attach. Under the applied-force model
        /// this represents how hard the fastener is being turned right now, not how far it has moved.
        /// </summary>
        public float BoltAngle => _boltAngle;

        /// <summary>The transform aligned to the seat. Also used for proximity and gizmos.</summary>
        public Transform AttachPoint => attachPoint != null ? attachPoint : transform;

        /// <summary>The wrench root this component drives.</summary>
        public Transform WrenchRoot => wrenchRoot != null ? wrenchRoot : transform;

        /// <summary>
        /// The anchor currently refusing re-attachment, or null. Non-null immediately after a detach,
        /// until the socket clears it. Useful when diagnosing a wrench that will not come off.
        /// </summary>
        public BoltAnchor BlockedAnchor => _blockedAnchor;

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>
        /// Looks for the nearest acceptable anchor within the attach radius and seats onto it. Returns
        /// true if the wrench attached on this call. Safe to call every frame; does nothing when
        /// already attached.
        /// </summary>
        public bool TryAttachNearest()
        {
            if (IsAttached || candidateAnchors == null) return false;

            Vector3 socketPosition = AttachPoint.position;
            ReleaseBlockIfCleared(socketPosition);

            BoltAnchor best = null;
            float bestSqrDistance = attachRadius * attachRadius;

            foreach (BoltAnchor candidate in candidateAnchors)
            {
                if (candidate == null || candidate == _blockedAnchor) continue;
                if (!candidate.CanAccept(this)) continue;

                float sqrDistance = (candidate.Seat.position - socketPosition).sqrMagnitude;
                if (sqrDistance > bestSqrDistance) continue;

                bestSqrDistance = sqrDistance;
                best = candidate;
            }

            return best != null && Attach(best);
        }

        /// <summary>
        /// Seats the wrench onto a specific anchor. Returns false if the anchor refused the claim, in
        /// which case nothing has changed.
        /// </summary>
        public bool Attach(BoltAnchor anchor)
        {
            if (IsAttached || anchor == null) return false;
            if (!anchor.TryOccupy(this)) return false;

            _anchor = anchor;
            _boltAngle = 0f;
            CaptureBasePose(anchor);
            ApplyBoltAngle(0f);

            OnAttached?.Invoke();
            return true;
        }

        /// <summary>
        /// Releases the wrench from its anchor. The wrench is left exactly where it is, so whatever
        /// grabs it next takes over from that pose. Safe to call when not attached.
        /// </summary>
        public void Detach()
        {
            if (!IsAttached) return;

            BoltAnchor released = _anchor;
            _anchor = null;
            _boltAngle = 0f;

            _blockedAnchor = released;

            released.Release(this);
            OnDetached?.Invoke();
        }

        /// <summary>
        /// Lifts the re-attach block once the socket has moved clear of the anchor it left. Distance
        /// based rather than timed, so it cannot re-seat early just because a timer expired while the
        /// wrench was still sitting on the bolt.
        /// </summary>
        private void ReleaseBlockIfCleared(Vector3 socketPosition)
        {
            if (_blockedAnchor == null) return;

            float releaseRadius = attachRadius * reattachHysteresis;
            if ((_blockedAnchor.Seat.position - socketPosition).sqrMagnitude > releaseRadius * releaseRadius)
                _blockedAnchor = null;
        }

        /// <summary>
        /// Sets the bolt angle and moves the wrench to match, in one call so the stored value and the
        /// transform can never disagree. Ignored when not attached.
        /// </summary>
        public void SetBoltAngle(float degrees)
        {
            if (!IsAttached) return;

            _boltAngle = degrees;
            ApplyBoltAngle(degrees);
        }

        // ── Pose Maths ─────────────────────────────────────────────────────────

        /// <summary>
        /// Works out the zero-angle pose: the wrench pose that puts the attach point on the seat while
        /// keeping whatever spin about the bolt axis the wrench arrived with.
        /// </summary>
        private void CaptureBasePose(BoltAnchor anchor)
        {
            Transform root = WrenchRoot;
            Transform socket = AttachPoint;
            Transform seat = anchor.Seat;

            // Where the attach point sits within the root. Built from rotation rather than
            // InverseTransformPoint so a scaled parent cannot skew the offset.
            Quaternion inverseRoot = Quaternion.Inverse(root.rotation);
            Vector3 socketOffsetInRoot = inverseRoot * (socket.position - root.position);
            Quaternion socketRotationInRoot = inverseRoot * socket.rotation;

            // The root pose that lands the attach point exactly on the seat, rest angle included.
            Quaternion alignedRotation = seat.rotation * Quaternion.Inverse(socketRotationInRoot);

            // How far the wrench is already spun about the bolt axis relative to that aligned pose.
            // Folding this in is what stops the handle snapping round to the seat's rest direction.
            float entrySpin = WrenchMath.TwistAngleAbout(
                root.rotation * Quaternion.Inverse(alignedRotation), anchor.AxisWorld);

            Quaternion baseRotation = Quaternion.AngleAxis(entrySpin, anchor.AxisWorld) * alignedRotation;
            Vector3 basePosition = seat.position - baseRotation * socketOffsetInRoot;

            // Store in the seat's frame so a moving bolt carries the wrench.
            Quaternion inverseSeat = Quaternion.Inverse(seat.rotation);
            _baseOffsetInSeat = inverseSeat * (basePosition - seat.position);
            _baseRotationInSeat = inverseSeat * baseRotation;
        }

        /// <summary>Writes the wrench pose for a given bolt angle, rebuilt from the seat each call.</summary>
        private void ApplyBoltAngle(float degrees)
        {
            Transform seat = _anchor.Seat;
            Quaternion spin = Quaternion.AngleAxis(degrees, _anchor.AxisLocal);

            WrenchRoot.SetPositionAndRotation(
                seat.position + seat.rotation * (spin * _baseOffsetInSeat),
                seat.rotation * (spin * _baseRotationInSeat));
        }

        // ── Editor ─────────────────────────────────────────────────────────────

        private void OnDrawGizmosSelected()
        {
            Transform socket = AttachPoint;
            Gizmos.color = IsAttached ? Color.green : Color.yellow;
            Gizmos.DrawWireSphere(socket.position, attachRadius);
            Gizmos.DrawRay(socket.position, socket.forward * 0.05f);
        }
    }
}
