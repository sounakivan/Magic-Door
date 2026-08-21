using Oculus.Interaction;
using UnityEngine;

namespace MagicDoor.Wrench
{
    /// <summary>
    /// The wrench's one-grab <see cref="ITransformer"/>. Two behaviours in one component, chosen by
    /// whether the socket is seated on a bolt:
    ///
    ///   Free    — 1:1 six-degree-of-freedom carry, from whichever end the hand grabbed.
    ///   Bolted  — the wrench is pinned to the fastener and the hand sweeps it about the bolt axis.
    ///
    /// Branching internally rather than swapping components is deliberate. Swapping would mean
    /// re-injecting a transformer at runtime and hand-calling Initialize, and the replacement would
    /// never receive BeginTransform because Grabbable only raises that on Select and Unselect. One
    /// component that reads the state each frame avoids all of it.
    ///
    /// Assign this as the One Grab Transformer on the wrench root's Grabbable, replacing the stock
    /// OneGrabFreeTransformer (which is in any case marked obsolete in SDK v201).
    ///
    /// While bolted, the controller sets Grabbable.MaxGrabPoints to 1, so a second hand still
    /// resolves here rather than handing control to the torque-setting transformer and dragging the
    /// wrench off the fastener.
    ///
    /// Bolt rotation is measured as hand orbit about the axis, not wrist roll. The hand sweeps a wide
    /// arc on the end of a lever, which is exactly the case orbit measures well and roll measures
    /// badly — the opposite of the thin grip used for setting torque.
    /// </summary>
    public class WrenchGrabTransformer : MonoBehaviour, ITransformer
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("References")]
        [Tooltip("The socket attachment component. Supplies the bolt axis and receives the rotation " +
                 "this transformer produces. Leave empty to search this object.")]
        [SerializeField] private WrenchSocketAttach socketAttach;

        [Header("Geometry")]
        [Tooltip("Which local axis of the wrench root the shaft runs along, pointing from the socket " +
                 "head toward the handle. Used to pick the handle-end grab point when more than one " +
                 "hand is on the wrench.")]
        [SerializeField] private LocalAxis shaftAxis = LocalAxis.Forward;

        [Header("Bolt Rotation")]
        [Tooltip("Hard stop on how far the wrench can be swept about the bolt, in degrees. Must sit " +
                 "comfortably above the largest click arc or the wrench will bind before it clicks.")]
        [SerializeField, Min(1f)] private float maxBoltAngle = 110f;

        [Tooltip("Flips which sweep direction counts as tightening. Depends on which way the bolt " +
                 "anchor's axis points, so expect to set this per scene rather than per wrench.")]
        [SerializeField] private bool invertRotation = false;

        [Tooltip("Largest sweep accepted from a single update, in degrees. Absorbs the pose spikes the " +
                 "Interaction SDK produces while its half-second grab tween settles.")]
        [SerializeField, Min(0.1f)] private float maxDegreesPerUpdate = 15f;

        [Header("Diagnostics")]
        [Tooltip("Logs the active branch and the sweep being applied. Turn off once behaving.")]
        [SerializeField] private bool logDiagnostics = false;

        // ── Private State ──────────────────────────────────────────────────────

        private IGrabbable _grabbable;

        // Free-carry reference: the wrench pose held in the grabbing hand's frame.
        private Vector3 _targetPositionInGrabSpace;
        private Quaternion _targetRotationInGrabSpace;

        // Bolted reference: the hand's bearing about the bolt axis, in the seat's frame.
        private Vector3 _previousOrbitVector;
        private bool _orbitReferenceValid;

        // Where on the wrench the hand took hold, so a pull can be measured against it.
        private Vector3 _grabPointInWrenchSpace;
        private float _pullDistance;

        private int _diagnosticFrame;

        /// <summary>
        /// Which branch ran last, so a flip can be detected. Attaching and detaching both happen while
        /// the handle is still held, so the branch changes mid-grab and every reference captured for
        /// the outgoing branch is stale the moment it does.
        /// </summary>
        private bool _wasDrivingBolt;

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>Whether the bolted branch is the one currently running.</summary>
        public bool IsDrivingBolt => socketAttach != null && socketAttach.IsAttached;

        /// <summary>Current sweep about the bolt axis, in degrees. Zero when not bolted.</summary>
        public float BoltAngle => socketAttach != null ? socketAttach.BoltAngle : 0f;

        /// <summary>The hard stop on bolt sweep, so the controller can scale arcs against it.</summary>
        public float MaxBoltAngle => maxBoltAngle;

        /// <summary>
        /// How far the hand has strayed from the point on the wrench it grabbed, in metres. Only
        /// meaningful while bolted, where the wrench cannot follow the hand freely. The controller
        /// uses this to decide when a pull should break the attachment.
        /// </summary>
        public float PullDistance => _pullDistance;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        private void Awake()
        {
            if (socketAttach == null)
                socketAttach = GetComponent<WrenchSocketAttach>();
        }

        // ── ITransformer ───────────────────────────────────────────────────────

        /// <summary>Implementation of <see cref="ITransformer.Initialize"/>.</summary>
        public void Initialize(IGrabbable grabbable)
        {
            _grabbable = grabbable;

            // The attachment component writes the wrench pose directly while bolted. If it is
            // pointed at a different transform than the one this transformer owns, the two will
            // fight and the wrench will jitter between them.
            if (socketAttach != null && socketAttach.WrenchRoot != grabbable.Transform)
            {
                Debug.LogWarning(
                    "[TorqueWrench] WrenchSocketAttach.WrenchRoot is not the Grabbable's target " +
                    "transform. Both write the wrench pose while bolted, so they must agree.", this);
            }
        }

        /// <summary>
        /// Implementation of <see cref="ITransformer.BeginTransform"/>. Captures whichever reference
        /// the active branch needs.
        /// </summary>
        public void BeginTransform()
        {
            if (_grabbable == null || _grabbable.GrabPoints.Count == 0) return;

            Transform target = _grabbable.Transform;
            Pose grab = ActiveGrabPose();

            // Free carry reconstructs the wrench from the hand every frame, so the offset between
            // them is all that needs storing.
            Quaternion inverseGrab = Quaternion.Inverse(grab.rotation);
            _targetPositionInGrabSpace = inverseGrab * (target.position - grab.position);
            _targetRotationInGrabSpace = inverseGrab * target.rotation;

            // Where the hand took hold, for the pull measurement.
            _grabPointInWrenchSpace = Quaternion.Inverse(target.rotation) * (grab.position - target.position);
            _pullDistance = 0f;

            // Seeded on the first UpdateTransform instead, for the same reason as the screw
            // transformer: the wrench pose is rewritten before the measurement is taken, so a
            // reference captured now belongs to a stale frame.
            _orbitReferenceValid = false;
            _wasDrivingBolt = IsDrivingBolt;

            if (logDiagnostics)
            {
                Debug.Log($"[TorqueWrench] One-grab begin, branch = " +
                          $"{(IsDrivingBolt ? "Bolted" : "Free")}.", this);
            }
        }

        /// <summary>Implementation of <see cref="ITransformer.UpdateTransform"/>.</summary>
        public void UpdateTransform()
        {
            if (_grabbable == null || _grabbable.GrabPoints.Count == 0) return;

            bool bolted = IsDrivingBolt;

            // Seating and unseating both move the wrench underneath a hand that never let go, so the
            // outgoing branch's references no longer describe reality. Without this, detaching makes
            // the wrench jump to a pose captured before it was ever on the bolt, and attaching makes
            // the pull measurement read the snap itself as the user yanking — which for any noticeable
            // tilt correction is enough to trip the detach threshold on the very first frame.
            if (bolted != _wasDrivingBolt)
            {
                _wasDrivingBolt = bolted;
                RecaptureReferences();
            }

            if (bolted) UpdateBolted();
            else UpdateFree();
        }

        /// <summary>
        /// Re-derives every grab-relative reference from the wrench's current pose. Called when the
        /// branch flips mid-grab, so the incoming branch starts from where things actually are.
        /// </summary>
        private void RecaptureReferences()
        {
            Transform target = _grabbable.Transform;
            Pose grab = ActiveGrabPose();

            Quaternion inverseGrab = Quaternion.Inverse(grab.rotation);
            _targetPositionInGrabSpace = inverseGrab * (target.position - grab.position);
            _targetRotationInGrabSpace = inverseGrab * target.rotation;

            _grabPointInWrenchSpace = Quaternion.Inverse(target.rotation) * (grab.position - target.position);

            _orbitReferenceValid = false;
            _pullDistance = 0f;
        }

        /// <summary>
        /// Implementation of <see cref="ITransformer.EndTransform"/>. The bolt angle is left alone —
        /// the controller decides what happens on release, which under the applied-force model means
        /// easing it back to rest rather than dropping it instantly.
        /// </summary>
        public void EndTransform()
        {
            _orbitReferenceValid = false;
            _pullDistance = 0f;
        }

        // ── Free Carry ─────────────────────────────────────────────────────────

        /// <summary>
        /// 1:1 carry. Equivalent to the stock free transformer's behaviour with no constraints
        /// configured, expressed directly rather than through the constraint helpers.
        /// </summary>
        private void UpdateFree()
        {
            Transform target = _grabbable.Transform;
            Pose grab = ActiveGrabPose();

            target.SetPositionAndRotation(
                grab.position + grab.rotation * _targetPositionInGrabSpace,
                grab.rotation * _targetRotationInGrabSpace);

            _pullDistance = 0f;
        }

        // ── Bolted Rotation ────────────────────────────────────────────────────

        /// <summary>
        /// Sweeps the wrench about the fastener. The wrench pose itself is written by
        /// <see cref="WrenchSocketAttach.SetBoltAngle"/> so that the seated pose has exactly one owner.
        /// </summary>
        private void UpdateBolted()
        {
            BoltAnchor anchor = socketAttach.Anchor;
            if (anchor == null) return;

            Transform seat = anchor.Seat;
            Vector3 axis = anchor.AxisWorld;
            Pose grab = ActiveGrabPose();

            Vector3 orbit = OrbitVector(grab.position, seat.position, axis);

            // First update of this grab: capture the bearing and sweep nothing.
            if (!_orbitReferenceValid)
            {
                _previousOrbitVector = orbit;
                _orbitReferenceValid = true;
                MeasurePull();
                return;
            }

            float delta = 0f;
            if (orbit.sqrMagnitude > 1e-8f && _previousOrbitVector.sqrMagnitude > 1e-8f)
            {
                delta = Vector3.SignedAngle(_previousOrbitVector, orbit, axis);
                _previousOrbitVector = orbit;
            }

            if (invertRotation) delta = -delta;
            delta = Mathf.Clamp(delta, -maxDegreesPerUpdate, maxDegreesPerUpdate);

            // Clamped in place, so over-sweeping the hard stop produces no wind-up and easing off
            // responds on the first degree back. Same discipline as the screw transformer.
            float angle = Mathf.Clamp(socketAttach.BoltAngle + delta, 0f, maxBoltAngle);
            socketAttach.SetBoltAngle(angle);

            MeasurePull();

            if (logDiagnostics && ++_diagnosticFrame % 15 == 0)
            {
                Debug.Log($"[TorqueWrench] bolt sweep {delta:F2}° | angle {angle:F1}° / {maxBoltAngle:F0}° | " +
                          $"pull {_pullDistance:F3}m", this);
            }
        }

        /// <summary>
        /// Records how far the hand has drifted from the point on the wrench it grabbed. While bolted
        /// the wrench cannot follow the hand off-axis, so this grows as the user pulls away.
        /// </summary>
        private void MeasurePull()
        {
            Transform target = _grabbable.Transform;
            Vector3 heldPoint = target.position + target.rotation * _grabPointInWrenchSpace;
            _pullDistance = Vector3.Distance(ActiveGrabPose().position, heldPoint);
        }

        // ── Helpers ────────────────────────────────────────────────────────────

        /// <summary>
        /// The grab pose driving the wrench. With one hand on, that is the only point. With two hands
        /// on while bolted — possible because MaxGrabPoints caps the count rather than blocking the
        /// grab — the handle-end hand wins, since that is the one on the lever.
        /// </summary>
        private Pose ActiveGrabPose()
        {
            var points = _grabbable.GrabPoints;
            if (points.Count == 1) return points[0];

            Transform target = _grabbable.Transform;
            Vector3 axis = shaftAxis.ToVector();

            int best = 0;
            float bestDepth = float.NegativeInfinity;

            for (int i = 0; i < points.Count; i++)
            {
                float depth = Vector3.Dot(target.InverseTransformPoint(points[i].position), axis);
                if (depth <= bestDepth) continue;

                bestDepth = depth;
                best = i;
            }

            return points[best];
        }

        /// <summary>The hand's bearing about an axis: its offset from the pivot, flattened onto the sweep plane.</summary>
        private static Vector3 OrbitVector(Vector3 handPosition, Vector3 pivot, Vector3 axis)
        {
            return Vector3.ProjectOnPlane(handPosition - pivot, axis);
        }
    }
}
