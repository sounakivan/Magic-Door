using Oculus.Interaction;
using UnityEngine;

namespace MagicDoor.Wrench
{
    /// <summary>
    /// Two-hand <see cref="ITransformer"/> that models the calibration adjustment of a
    /// click-type torque wrench: the grip screws along the threaded shaft to set the
    /// target torque.
    ///
    /// Assign this as the Two Grab Transformer on the wrench root's <see cref="Grabbable"/>,
    /// with a stock <see cref="OneGrabFreeTransformer"/> as the One Grab Transformer. The
    /// Grabbable then switches between them automatically by live grab count:
    ///
    ///   1 grab point  → OneGrabFreeTransformer — either hand alone carries the wrench.
    ///   2 grab points → this transformer       — socket hand carries, handle hand twists.
    ///
    /// The swap happens mid-grip with no re-squeeze, because Grabbable.ProcessPointerEvent
    /// calls EndTransform() then BeginTransform() on every Select and Unselect, and
    /// BeginTransform() picks the transformer from SelectingPointsCount.
    ///
    /// While both ends are held:
    ///   • The wrench root follows the socket hand with full 6-DOF, so rolling the socket
    ///     wrist turns the whole wrench. The twist is measured in body space, so carrying
    ///     the wrench never leaks into the torque value.
    ///   • The handle hand's roll about the shaft axis accumulates into <see cref="CurrentAngle"/>,
    ///     screwing the handle along the shaft — away from the socket raises the setting,
    ///     toward the socket lowers it.
    ///
    /// Unlike Meta's OneGrabRotateTransformer — which accumulates an unclamped angle and
    /// clamps only a copy of it — this clamps the accumulator in place. Over-twisting past
    /// a stop produces no wind-up, so reversing responds on the first degree back.
    ///
    /// Setup requirements:
    ///   • Handle and Handle Anchor must share the same parent (the wrench root); the screw
    ///     position is computed from the anchor's localPosition.
    ///   • Keep the wrench root at uniform scale 1 — the socket-hand follow does not
    ///     compensate for a scaled parent.
    ///   • The Grabbable's Transfer On Second Selection must be UNCHECKED, or grabbing with
    ///     the second hand force-cancels the first and two-grab state is never reached.
    /// </summary>
    public class TorqueScrewTransformer : MonoBehaviour, ITransformer
    {
        /// <summary>Which local axis of the wrench root the shaft runs along.</summary>
        public enum ShaftAxis
        {
            Right = 0,
            Up = 1,
            Forward = 2
        }

        /// <summary>How the handle hand's twist gesture is measured.</summary>
        public enum TwistInput
        {
            /// <summary>Wrist roll — the hand's rotation about the shaft axis. Natural for a thin grip.</summary>
            WristRoll = 0,

            /// <summary>Hand orbit — the hand's position swept around the shaft axis. Meta's approach; better for wide knobs.</summary>
            HandOrbit = 1
        }

        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Wrench Parts")]
        [Tooltip("The handle transform this script drives. Receives both the twist rotation and the " +
                 "screw translation. Must be a sibling of Handle Anchor under the wrench root. Any " +
                 "authored rotation on it is overwritten — put mesh orientation on a child instead.")]
        [SerializeField] private Transform handleTransform;

        [Tooltip("Empty reference transform marking the handle's zero position (minimum torque). " +
                 "Never moves. Must share a parent with Handle Transform.")]
        [SerializeField] private Transform handleAnchor;

        [Header("Geometry")]
        [Tooltip("Which local axis of the wrench root the shaft runs along, pointing from the socket " +
                 "head toward the handle. Forward (+Z) matches the supplied prefab layout.")]
        [SerializeField] private ShaftAxis shaftAxis = ShaftAxis.Forward;

        [Tooltip("How far the handle screws along the shaft, in metres, across the full torque range. " +
                 "Exaggerated versus a real ~1.25 mm/turn thread so the travel reads clearly in headset.")]
        [SerializeField] private float handleTravel = 0.06f;

        [Header("Twist Feel — expect to tune these on device")]
        [Tooltip("How the twist is measured. Wrist Roll suits a thin grip turned with the wrist; " +
                 "Hand Orbit suits a wide knob the hand sweeps around.")]
        [SerializeField] private TwistInput twistInput = TwistInput.WristRoll;

        [Tooltip("Total degrees of twist spanning the whole torque range. Comfortable wrist roll is " +
                 "about 180 degrees before re-gripping, so 540 is roughly three rolls end to end.")]
        [SerializeField, Min(1f)] private float degreesForFullRange = 540f;

        [Tooltip("Flips the twist direction. Note that at the bottom of the range a wrong direction " +
                 "looks like total failure rather than an inverted reading, because the angle is " +
                 "already clamped at zero and negative deltas are discarded.")]
        [SerializeField] private bool invertDirection = false;

        [Tooltip("Largest twist accepted from a single update, in degrees. Absorbs the pose spikes the " +
                 "Interaction SDK produces while its half-second grab tween settles. A real wrist never " +
                 "approaches this, so it filters artefacts without affecting normal twisting.")]
        [SerializeField, Min(0.1f)] private float maxDegreesPerUpdate = 15f;

        [Header("Two-Hand Alignment")]
        [Tooltip("When on, the wrench spans the two hands: its shaft axis runs from the socket hand to " +
                 "the handle hand, so the twist axis is always the line between your hands rather than " +
                 "whatever orientation the wrench happened to be grabbed in. Turn off to fall back to " +
                 "riding the socket hand six-degree-of-freedom.")]
        [SerializeField] private bool alignToHandSpan = true;

        [Tooltip("How long the wrench takes to swing into alignment when the second hand lands, in " +
                 "seconds. Twist is suppressed for the duration, since the reference frame is moving.")]
        [SerializeField, Min(0f)] private float alignDuration = 0.12f;

        [Header("Diagnostics")]
        [Tooltip("Logs which hand was identified at each end, the per-frame twist delta, and the " +
                 "accumulated angle. Turn off once the wrench is behaving.")]
        [SerializeField] private bool logTwistDiagnostics = false;

        // ── Private State ──────────────────────────────────────────────────────

        private IGrabbable _grabbable;

        /// <summary>Accumulated twist, clamped in place to [0, degreesForFullRange]. Persists across grabs.</summary>
        private float _angle;

        private int _socketIndex;
        private int _handleIndex;

        private Vector3 _targetPositionInSocketSpace;
        private Quaternion _targetRotationInSocketSpace;

        private float _previousRoll;
        private Vector3 _previousOrbitVector;

        /// <summary>
        /// False until the twist reference has been captured in the same body frame the next
        /// measurement will use. Seeding in BeginTransform is not good enough — UpdateTransform
        /// re-writes the body rotation before measuring, so a reference taken earlier belongs to a
        /// stale frame and yields a spurious delta.
        /// </summary>
        private bool _twistReferenceValid;

        private int _diagnosticFrame;

        // Alignment blend, so the wrench swings into the hand span instead of snapping to it. Timed
        // from an absolute timestamp rather than accumulated deltaTime because UpdateTransform runs
        // once per interactor — twice per frame with two hands on.
        private float _alignStartTime;
        private Vector3 _entryPosition;
        private Quaternion _entryRotation;
        private Vector3 _socketGrabInWrenchSpace;

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>Current twist in degrees, from 0 at minimum torque to Degrees For Full Range at maximum.</summary>
        public float CurrentAngle => _angle;

        /// <summary>Current twist as 0–1 across the full range. Drives the torque readout.</summary>
        public float NormalizedValue => degreesForFullRange <= 0f ? 0f : _angle / degreesForFullRange;

        // ── ITransformer ───────────────────────────────────────────────────────

        /// <summary>
        /// Implementation of <see cref="ITransformer.Initialize"/>. Also seats the handle at the
        /// pose implied by the starting angle, so the wrench reads correctly before it is ever grabbed.
        /// </summary>
        public void Initialize(IGrabbable grabbable)
        {
            _grabbable = grabbable;
            ApplyHandlePose();
        }

        /// <summary>
        /// Implementation of <see cref="ITransformer.BeginTransform"/>. Works out which grab point
        /// is which hand, then captures the reference poses the per-frame deltas are measured against.
        /// </summary>
        public void BeginTransform()
        {
            if (_grabbable == null || _grabbable.GrabPoints.Count < 2) return;

            Transform target = _grabbable.Transform;
            Vector3 axis = LocalAxis();

            // The two grab points arrive in selection order, not socket-then-handle order, so
            // identify them geometrically: projected along the shaft, the handle end sits further out.
            float projection0 = Vector3.Dot(target.InverseTransformPoint(_grabbable.GrabPoints[0].position), axis);
            float projection1 = Vector3.Dot(target.InverseTransformPoint(_grabbable.GrabPoints[1].position), axis);
            _handleIndex = projection1 > projection0 ? 1 : 0;
            _socketIndex = 1 - _handleIndex;

            // Capture the wrench's pose relative to the socket hand so it can be reconstructed each frame.
            Pose socket = _grabbable.GrabPoints[_socketIndex];
            Quaternion inverseSocket = Quaternion.Inverse(socket.rotation);
            _targetPositionInSocketSpace = inverseSocket * (target.position - socket.position);
            _targetRotationInSocketSpace = inverseSocket * target.rotation;

            // Where on the wrench the socket hand took hold. The span alignment pins this point under
            // that hand, so the wrench does not slide through the grip as it swings into line.
            _socketGrabInWrenchSpace = Quaternion.Inverse(target.rotation) * (socket.position - target.position);

            // Entry pose for the alignment blend, and the clock it runs against.
            _entryPosition = target.position;
            _entryRotation = target.rotation;
            _alignStartTime = Time.time;

            // Deliberately not seeding the twist reference here. UpdateTransform moves the body
            // before it measures, so anything captured now belongs to the wrong body frame. Defer
            // the seed to the first UpdateTransform instead.
            _twistReferenceValid = false;

            if (logTwistDiagnostics)
            {
                Debug.Log($"[TorqueWrench] Two-grab begin. " +
                          $"Socket hand = GrabPoints[{_socketIndex}] at shaft depth {(_socketIndex == 0 ? projection0 : projection1):F3}m, " +
                          $"handle hand = GrabPoints[{_handleIndex}] at {(_handleIndex == 0 ? projection0 : projection1):F3}m. " +
                          $"Handle depth must be the larger of the two.", this);
            }
        }

        /// <summary>
        /// Implementation of <see cref="ITransformer.UpdateTransform"/>. Moves the body with the
        /// socket hand first, then measures the handle hand's twist against that updated body frame.
        /// </summary>
        public void UpdateTransform()
        {
            if (_grabbable == null || _grabbable.GrabPoints.Count < 2) return;

            Transform target = _grabbable.Transform;
            Vector3 axis = LocalAxis();

            // 1. Place the wrench body. Either spanning the two hands, or riding the socket hand.
            Pose socket = _grabbable.GrabPoints[_socketIndex];
            Pose handle = _grabbable.GrabPoints[_handleIndex];
            bool aligning = ApplyBodyPose(target, socket, handle, axis);

            // 2. On the first update of a two-hand session — and throughout the alignment swing, whose
            //    moving reference frame would otherwise register as twist — capture the reference
            //    against the body frame just written and contribute nothing. The retained angle is
            //    re-applied unchanged, which is what makes the setting survive a release and re-grab.
            if (!_twistReferenceValid || aligning)
            {
                _previousRoll = MeasureRoll(handle, target, axis);
                _previousOrbitVector = MeasureOrbitVector(handle, target, axis);
                _twistReferenceValid = true;
                ApplyHandlePose();
                return;
            }

            // 3. Measure the twist after the body has moved. Both the stored reference and the new
            //    reading are expressed in body space, so carrying the wrench contributes nothing.
            float delta = twistInput == TwistInput.WristRoll
                ? ConsumeRollDelta(handle, target, axis)
                : ConsumeOrbitDelta(handle, target, axis);

            if (invertDirection) delta = -delta;

            // Reject implausible jumps. The reference is always refreshed by the Consume call above,
            // so a discarded spike costs nothing beyond that one update.
            delta = Mathf.Clamp(delta, -maxDegreesPerUpdate, maxDegreesPerUpdate);

            // 4. Clamp the accumulator itself — this is what prevents over-twist wind-up.
            _angle = Mathf.Clamp(_angle + delta, 0f, degreesForFullRange);

            ApplyHandlePose();

            if (logTwistDiagnostics && ++_diagnosticFrame % 15 == 0)
            {
                // A delta near zero means the gesture is not being detected at all. A delta with a
                // consistent sign that leaves the angle pinned at 0 or at the maximum means the
                // gesture is detected but pointing the wrong way — tick Invert Direction.
                Debug.Log($"[TorqueWrench] delta {delta:F3}° | angle {_angle:F1}° / {degreesForFullRange:F0}° | " +
                          $"normalized {NormalizedValue:F3}", this);
            }
        }

        /// <summary>
        /// Implementation of <see cref="ITransformer.EndTransform"/>. The twist angle deliberately
        /// persists so the wrench keeps its setting after a hand lets go; only the frame-to-frame
        /// reference is dropped, since it belongs to a body frame that no longer applies.
        /// </summary>
        public void EndTransform()
        {
            _twistReferenceValid = false;
        }

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>
        /// Forces the wrench to a given 0–1 setting and re-seats the handle — useful for resetting
        /// a demo between runs. Applies immediately even mid-twist; the next frame's delta simply
        /// continues from the new value.
        /// </summary>
        public void SetNormalizedValue(float value)
        {
            _angle = Mathf.Clamp01(value) * degreesForFullRange;
            ApplyHandlePose();
        }

        // ── Twist Measurement ──────────────────────────────────────────────────

        /// <summary>Signed angle of the hand's roll about the shaft axis, expressed in the wrench's local space.</summary>
        private static float MeasureRoll(Pose hand, Transform target, Vector3 axis)
        {
            Quaternion handInBodySpace = Quaternion.Inverse(target.rotation) * hand.rotation;
            return WrenchMath.TwistAngleAbout(handInBodySpace, axis);
        }

        /// <summary>The hand's offset from the shaft, flattened onto the plane the twist sweeps through.</summary>
        private static Vector3 MeasureOrbitVector(Pose hand, Transform target, Vector3 axis)
        {
            Vector3 offset = target.InverseTransformPoint(hand.position);
            return Vector3.ProjectOnPlane(offset, axis);
        }

        // ── Body Placement ─────────────────────────────────────────────────────

        /// <summary>
        /// Positions the wrench for this update and reports whether the alignment swing is still in
        /// progress, which the caller uses to suppress twist while the reference frame is moving.
        ///
        /// In span mode the wrench becomes a rigid rod between the hands: its shaft axis points from
        /// the socket hand to the handle hand, and the point the socket hand grabbed stays pinned under
        /// that hand. Roll still comes from the socket hand, so rolling that wrist rolls the wrench and
        /// the handle's roll relative to the wrench remains the twist — the same relationship as
        /// socket-follow mode, just with the shaft direction no longer arbitrary.
        /// </summary>
        private bool ApplyBodyPose(Transform target, Pose socket, Pose handle, Vector3 axis)
        {
            if (!alignToHandSpan)
            {
                target.SetPositionAndRotation(
                    socket.position + socket.rotation * _targetPositionInSocketSpace,
                    socket.rotation * _targetRotationInSocketSpace);
                return false;
            }

            Vector3 span = handle.position - socket.position;

            // Hands coincident: there is no line to align to, so hold the socket-relative pose until
            // they separate again.
            if (span.sqrMagnitude < 1e-6f)
            {
                target.SetPositionAndRotation(
                    socket.position + socket.rotation * _targetPositionInSocketSpace,
                    socket.rotation * _targetRotationInSocketSpace);
                return false;
            }

            Vector3 shaftDirection = span.normalized;

            // Roll reference from the socket hand. Swap axes if it happens to lie along the shaft,
            // where it would give LookRotation nothing to work with.
            Vector3 rollReference = socket.rotation * Vector3.up;
            if (Mathf.Abs(Vector3.Dot(rollReference, shaftDirection)) > 0.99f)
                rollReference = socket.rotation * Vector3.right;

            // LookRotation maps local +Z onto the shaft; the correction re-maps it onto whichever local
            // axis this wrench actually uses for its shaft.
            Quaternion aimed = Quaternion.LookRotation(shaftDirection, rollReference)
                             * Quaternion.FromToRotation(axis, Vector3.forward);

            Vector3 aimedPosition = socket.position - aimed * _socketGrabInWrenchSpace;

            float blend = alignDuration <= 0f
                ? 1f
                : Mathf.Clamp01((Time.time - _alignStartTime) / alignDuration);

            if (blend >= 1f)
            {
                target.SetPositionAndRotation(aimedPosition, aimed);
                return false;
            }

            float eased = Mathf.SmoothStep(0f, 1f, blend);
            target.SetPositionAndRotation(
                Vector3.Lerp(_entryPosition, aimedPosition, eased),
                Quaternion.Slerp(_entryRotation, aimed, eased));
            return true;
        }

        // ── Twist Measurement ──────────────────────────────────────────────────

        private float ConsumeRollDelta(Pose hand, Transform target, Vector3 axis)
        {
            float roll = MeasureRoll(hand, target, axis);

            // Per-frame deltas are far below 180 degrees, so shortest-path wrapping is unambiguous
            // and the accumulated angle can exceed a full revolution without aliasing.
            float delta = Mathf.DeltaAngle(_previousRoll, roll);
            _previousRoll = roll;
            return delta;
        }

        private float ConsumeOrbitDelta(Pose hand, Transform target, Vector3 axis)
        {
            Vector3 orbit = MeasureOrbitVector(hand, target, axis);

            // A hand sitting on the axis has no meaningful bearing; skip until it moves off.
            if (orbit.sqrMagnitude < 1e-8f) return 0f;

            if (_previousOrbitVector.sqrMagnitude < 1e-8f)
            {
                _previousOrbitVector = orbit;
                return 0f;
            }

            float delta = Vector3.SignedAngle(_previousOrbitVector, orbit, axis);
            _previousOrbitVector = orbit;
            return delta;
        }

        // ── Handle Drive ───────────────────────────────────────────────────────

        /// <summary>Writes the current twist to the handle as rotation about, and travel along, the shaft.</summary>
        private void ApplyHandlePose()
        {
            if (handleTransform == null) return;

            Vector3 axis = LocalAxis();
            handleTransform.localRotation = Quaternion.AngleAxis(_angle, axis);

            if (handleAnchor != null)
            {
                handleTransform.localPosition =
                    handleAnchor.localPosition + axis * (NormalizedValue * handleTravel);
            }
        }

        private Vector3 LocalAxis()
        {
            Vector3 axis = Vector3.zero;
            axis[(int)shaftAxis] = 1f;
            return axis;
        }
    }
}
