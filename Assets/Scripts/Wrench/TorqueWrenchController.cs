using System.Collections.Generic;
using Oculus.Interaction;
using UnityEngine;
using UnityEngine.Events;

namespace MagicDoor.Wrench
{
    /// <summary>Which end of the wrench a hand has hold of.</summary>
    public enum WrenchEnd
    {
        Socket = 0,
        Handle = 1
    }

    /// <summary>Which ends currently have a hand on them.</summary>
    public enum WrenchHeldEnd
    {
        None = 0,
        Socket = 1,
        Handle = 2,
        Both = 3
    }

    /// <summary>What the wrench is currently doing.</summary>
    public enum WrenchState
    {
        /// <summary>Loose in the world, carried by at most one hand.</summary>
        Free = 0,

        /// <summary>Held at both ends; the handle twist sets the torque value.</summary>
        SettingTorque = 1,

        /// <summary>Seated on a fastener with nobody on the handle.</summary>
        Attached = 2,

        /// <summary>Seated on a fastener and being swept by the handle hand.</summary>
        Torquing = 3
    }

    /// <summary>
    /// The wrench's brain. Owns the state machine and every policy decision; owns no transform maths.
    ///
    /// Dependencies run one way — this calls into <see cref="WrenchSocketAttach"/>,
    /// <see cref="WrenchGrabTransformer"/> and <see cref="WrenchFeedback"/>, and none of them call
    /// back. That keeps the state machine the single place where "what should happen now" is decided.
    ///
    /// Which end each hand holds is classified once, at Select, by projecting the grab pose along the
    /// shaft. Classifying at grab time rather than every frame keeps it stable, and the two grab
    /// volumes are around 5 cm apart so the decision is never marginal.
    ///
    /// Two structural tricks are worth knowing:
    ///
    /// Attaching sets Grabbable.MaxGrabPoints to 1. BeginTransform caps the count with
    /// Mathf.Min(count, maxGrabPoints), so a second hand landing on a seated wrench still resolves to
    /// the one-grab transformer instead of handing control to the torque-setting transformer, which
    /// would drag the wrench off the bolt.
    ///
    /// Attaching also disables the socket interactables, since the socket is now occupied by the
    /// fastener. This is only safe because attachment requires the socket to be un-held — disabling an
    /// interactable mid-grip force-releases it and, because selection is edge-driven off a queue, it
    /// cannot re-latch while the trigger is still down.
    ///
    /// Runs in LateUpdate, after the SDK's Update-driven interactors have applied this frame's motion.
    ///
    /// Inspector wiring required:
    ///   OnTorqueChanged        →  TorqueGaugeDisplay.SetValue(float)
    ///   OnBothEndsGrabbed      →  TorqueGaugeDisplay.Show()
    ///   OnEndsReleased         →  TorqueGaugeDisplay.Hide()
    ///   OnBoltProgressChanged  →  TorqueGaugeDisplay.SetBoltProgress(float)
    ///   OnTorqueReached        →  TorqueGaugeDisplay.ShowClicked()
    ///   OnOverTorque           →  TorqueGaugeDisplay.ShowOverTorque()
    ///   OnOverTorqueCleared    →  TorqueGaugeDisplay.ClearAlert()
    /// </summary>
    [RequireComponent(typeof(Grabbable))]
    public class TorqueWrenchController : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Wrench")]
        [Tooltip("The wrench root's Grabbable, carrying both the socket and handle grab points. " +
                 "Auto-populated from RequireComponent.")]
        [SerializeField] private Grabbable grabbable;

        [Tooltip("The Two Grab Transformer on this same Grabbable. Supplies the 0–1 twist value.")]
        [SerializeField] private TorqueScrewTransformer screwTransformer;

        [Tooltip("The One Grab Transformer on this same Grabbable. Supplies the bolt sweep and the " +
                 "pull distance used to break attachment.")]
        [SerializeField] private WrenchGrabTransformer grabTransformer;

        [Tooltip("The socket attachment component. Leave empty to search this object.")]
        [SerializeField] private WrenchSocketAttach socketAttach;

        [Tooltip("Audio and haptics router. Leave empty to search this object.")]
        [SerializeField] private WrenchFeedback feedback;

        [Header("Geometry")]
        [Tooltip("Which local axis of the wrench root the shaft runs along, from socket toward handle.")]
        [SerializeField] private LocalAxis shaftAxis = LocalAxis.Forward;

        [Tooltip("Distance along the shaft, in metres, past which a grab counts as the handle end. " +
                 "Should sit in the gap between the two grab volumes — around 0.16 for the supplied prefab.")]
        [SerializeField] private float handleEndThreshold = 0.16f;

        [Header("Torque Range")]
        [Tooltip("Reading when the handle is screwed fully toward the socket.")]
        [SerializeField] private float minTorque = 50f;

        [Tooltip("Reading when the handle is screwed fully away from the socket.")]
        [SerializeField] private float maxTorque = 220f;

        [Tooltip("Haptic detent spacing while setting torque, in the gauge's units. A tick fires each " +
                 "time the value crosses a multiple of this.")]
        [SerializeField, Min(0.1f)] private float torqueTickInterval = 5f;

        [Header("Click Arc")]
        [Tooltip("Sweep required to reach the click at minimum torque, in degrees.")]
        [SerializeField, Min(1f)] private float minClickArc = 20f;

        [Tooltip("Sweep required to reach the click at maximum torque, in degrees. Must stay below the " +
                 "grab transformer's Max Bolt Angle, with room for the over-torque grace on top.")]
        [SerializeField, Min(1f)] private float maxClickArc = 70f;

        [Tooltip("How far past the click the sweep must go before it counts as over-torque, in degrees.")]
        [SerializeField, Min(0f)] private float overTorqueGrace = 8f;

        [Tooltip("How far back below the click the sweep must fall before the click can fire again, in " +
                 "degrees. Stops the click chattering when held exactly on the boundary.")]
        [SerializeField, Min(0f)] private float reArmHysteresis = 3f;

        [Header("Attachment")]
        [Tooltip("The socket end's GrabInteractable and HandGrabInteractable. Disabled while seated on " +
                 "a fastener, because the socket is occupied. Do not list the Grabbable or any " +
                 "transformer here.")]
        [SerializeField] private Behaviour[] socketInteractables;

        [Tooltip("How far the hand may stray from the point it grabbed before the wrench pulls off the " +
                 "fastener, in metres. Only radial and axial drift counts — sweeping the handle round " +
                 "the bolt turns into rotation, not pull — so this is roughly how far you must lift " +
                 "straight off the fastener. Watch the live value with the grab transformer's " +
                 "Log Diagnostics before changing it.")]
        [SerializeField, Min(0.01f)] private float detachPullDistance = 0.15f;

        [Tooltip("How long the sweep takes to ease back to rest after the handle is released, in " +
                 "seconds. Under the applied-force model letting go means no force, so the wrench " +
                 "returns to its resting angle on the bolt.")]
        [SerializeField, Min(0.01f)] private float releaseReturnDuration = 0.25f;

        // ── Public Events ──────────────────────────────────────────────────────

        [Header("Events — Torque Setting")]
        [Tooltip("Fired every frame while the gauge is live, carrying the current torque setting.")]
        public UnityEvent<float> OnTorqueChanged;

        [Tooltip("Fired when the wrench becomes instrumented — both ends grabbed, or seated on a " +
                 "fastener. Drives the gauge's Show.")]
        public UnityEvent OnBothEndsGrabbed;

        [Tooltip("Fired when the wrench stops being instrumented. Drives the gauge's Hide.")]
        public UnityEvent OnEndsReleased;

        [Header("Events — Attachment")]
        [Tooltip("Fired when the socket seats onto a fastener.")]
        public UnityEvent OnAttached;

        [Tooltip("Fired when the wrench leaves a fastener.")]
        public UnityEvent OnDetached;

        [Header("Events — Torquing")]
        [Tooltip("Fired every frame while sweeping. Carries sweep divided by click arc, so 1 is the " +
                 "click point and above 1 is over-torque.")]
        public UnityEvent<float> OnBoltProgressChanged;

        [Tooltip("Fired once each time the sweep reaches the set torque — the wrench's click.")]
        public UnityEvent OnTorqueReached;

        [Tooltip("Fired once when the sweep carries past the click into over-torque.")]
        public UnityEvent OnOverTorque;

        [Tooltip("Fired when the sweep eases back out of over-torque.")]
        public UnityEvent OnOverTorqueCleared;

        // ── Private State ──────────────────────────────────────────────────────

        /// <summary>Which end each active pointer holds, classified at Select and held until Unselect.</summary>
        private readonly Dictionary<int, WrenchEnd> _pointerEnds = new Dictionary<int, WrenchEnd>();

        private WrenchState _state = WrenchState.Free;
        private bool _gaugeLive;

        private bool _hasClicked;
        private bool _overTorqued;

        private int _lastTickIndex = int.MinValue;

        // Rate chosen at the moment of release so the ease-out always takes the configured time.
        private float _returnRate;

        private int _defaultMaxGrabPoints = 2;

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>The wrench's current torque setting, in the gauge's units.</summary>
        public float CurrentTorque =>
            Mathf.Lerp(minTorque, maxTorque, screwTransformer != null ? screwTransformer.NormalizedValue : 0f);

        /// <summary>The torque setting as 0–1 across the wrench's range.</summary>
        public float TorqueNormalized => screwTransformer != null ? screwTransformer.NormalizedValue : 0f;

        /// <summary>Sweep required to reach the click at the current setting, in degrees.</summary>
        public float ClickArc => Mathf.Lerp(minClickArc, maxClickArc, TorqueNormalized);

        /// <summary>Which ends currently have a hand on them.</summary>
        public WrenchHeldEnd HeldEnd => ResolveHeldEnd();

        /// <summary>What the wrench is currently doing.</summary>
        public WrenchState State => _state;

        /// <summary>Whether the wrench is seated on a fastener.</summary>
        public bool IsAttached => socketAttach != null && socketAttach.IsAttached;

        /// <summary>Whether the sweep has carried past the click into over-torque.</summary>
        public bool IsOverTorqued => _overTorqued;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        private void Awake()
        {
            if (grabbable == null) grabbable = GetComponent<Grabbable>();
            if (screwTransformer == null) screwTransformer = GetComponent<TorqueScrewTransformer>();
            if (grabTransformer == null) grabTransformer = GetComponent<WrenchGrabTransformer>();
            if (socketAttach == null) socketAttach = GetComponent<WrenchSocketAttach>();
            if (feedback == null) feedback = GetComponent<WrenchFeedback>();

            _defaultMaxGrabPoints = Mathf.Max(2, grabbable.MaxGrabPoints);

            grabbable.WhenPointerEventRaised += HandlePointerEvent;
        }

        private void OnDestroy()
        {
            if (grabbable != null)
                grabbable.WhenPointerEventRaised -= HandlePointerEvent;
        }

        private void LateUpdate()
        {
            RefreshState();

            if (IsAttached) TickAttached();
            else TickLoose();

            TickGauge();
        }

        // ── Pointer Tracking ───────────────────────────────────────────────────

        private void HandlePointerEvent(PointerEvent args)
        {
            switch (args.Type)
            {
                case PointerEventType.Select:
                    _pointerEnds[args.Identifier] = ClassifyEnd(args.Pose.position);
                    break;

                case PointerEventType.Unselect:
                case PointerEventType.Cancel:
                    _pointerEnds.Remove(args.Identifier);
                    break;
            }
        }

        /// <summary>
        /// Decides which end a grab landed on by projecting it along the shaft. Orientation-independent,
        /// so it holds however the wrench happens to be held or seated.
        /// </summary>
        private WrenchEnd ClassifyEnd(Vector3 worldPosition)
        {
            float depth = Vector3.Dot(transform.InverseTransformPoint(worldPosition), shaftAxis.ToVector());
            return depth >= handleEndThreshold ? WrenchEnd.Handle : WrenchEnd.Socket;
        }

        private WrenchHeldEnd ResolveHeldEnd()
        {
            bool socket = false;
            bool handle = false;

            foreach (WrenchEnd end in _pointerEnds.Values)
            {
                if (end == WrenchEnd.Handle) handle = true;
                else socket = true;
            }

            if (socket && handle) return WrenchHeldEnd.Both;
            if (handle) return WrenchHeldEnd.Handle;
            if (socket) return WrenchHeldEnd.Socket;
            return WrenchHeldEnd.None;
        }

        /// <summary>The controller holding the handle end, or null when nothing is on the handle.</summary>
        private WrenchHand? HandleHand()
        {
            if (feedback == null) return null;

            foreach (KeyValuePair<int, WrenchEnd> entry in _pointerEnds)
            {
                if (entry.Value != WrenchEnd.Handle) continue;
                if (feedback.TryGetHand(entry.Key, out WrenchHand hand)) return hand;
            }

            return null;
        }

        /// <summary>Any hand currently on the wrench, preferring the handle. Used for carry-time cues.</summary>
        private WrenchHand? AnyHand()
        {
            WrenchHand? handle = HandleHand();
            if (handle.HasValue) return handle;

            if (feedback == null) return null;

            foreach (int identifier in _pointerEnds.Keys)
            {
                if (feedback.TryGetHand(identifier, out WrenchHand hand)) return hand;
            }

            return null;
        }

        // ── State Machine ──────────────────────────────────────────────────────

        private void RefreshState()
        {
            WrenchHeldEnd held = ResolveHeldEnd();
            bool handleHeld = held == WrenchHeldEnd.Handle || held == WrenchHeldEnd.Both;

            WrenchState next;
            if (IsAttached) next = handleHeld ? WrenchState.Torquing : WrenchState.Attached;
            else next = held == WrenchHeldEnd.Both ? WrenchState.SettingTorque : WrenchState.Free;

            if (next == _state) return;

            WrenchState previous = _state;
            _state = next;
            OnStateEntered(previous, next);
        }

        private void OnStateEntered(WrenchState previous, WrenchState next)
        {
            // Leaving the sweep: stop the resistance rumble and start easing back to rest.
            if (previous == WrenchState.Torquing)
            {
                feedback?.ClearSustained();

                float angle = socketAttach != null ? socketAttach.BoltAngle : 0f;
                _returnRate = angle / Mathf.Max(0.01f, releaseReturnDuration);
            }

            // Entering the sweep: re-arm so a fresh pull can click again.
            if (next == WrenchState.Torquing)
            {
                _hasClicked = false;
            }

            if (next == WrenchState.SettingTorque)
            {
                _lastTickIndex = TickIndex(CurrentTorque);
            }
        }

        // ── Loose Behaviour ────────────────────────────────────────────────────

        private void TickLoose()
        {
            // The socket attach point is live only when the handle alone is held, so the socket end is
            // free for the fastener. Grab the socket instead and the hand is where the bolt would go.
            if (HeldEnd == WrenchHeldEnd.Handle && socketAttach != null && socketAttach.TryAttachNearest())
            {
                EnterAttached();
                return;
            }

            if (_state == WrenchState.SettingTorque) TickTorqueDetents();
        }

        /// <summary>Fires a haptic tick each time the reading crosses a detent boundary.</summary>
        private void TickTorqueDetents()
        {
            int index = TickIndex(CurrentTorque);
            if (index == _lastTickIndex) return;

            _lastTickIndex = index;
            feedback?.PlayTorqueTick(HandleHand());
        }

        private int TickIndex(float torque) => Mathf.FloorToInt(torque / torqueTickInterval);

        // ── Attached Behaviour ─────────────────────────────────────────────────

        private void EnterAttached()
        {
            SetSocketInteractablesEnabled(false);

            // Cap the grab count so a second hand cannot promote the wrench to the torque-setting
            // transformer and drag it off the fastener.
            if (grabbable != null) grabbable.MaxGrabPoints = 1;

            _hasClicked = false;
            SetOverTorqued(false);

            feedback?.PlayAttach(AnyHand());
            OnAttached?.Invoke();

            RefreshState();
        }

        private void ExitAttached()
        {
            SetSocketInteractablesEnabled(true);

            if (grabbable != null) grabbable.MaxGrabPoints = _defaultMaxGrabPoints;

            _hasClicked = false;
            SetOverTorqued(false);
            feedback?.ClearSustained();

            OnDetached?.Invoke();

            RefreshState();
        }

        private void TickAttached()
        {
            if (_state == WrenchState.Torquing)
            {
                // A hard enough pull breaks the wrench off the fastener.
                if (grabTransformer != null && grabTransformer.PullDistance > detachPullDistance)
                {
                    Detach();
                    return;
                }

                EvaluateClick();
                return;
            }

            // Released while seated: ease the sweep back to rest, because no hand means no force.
            float angle = socketAttach.BoltAngle;
            if (angle > 0f)
            {
                float eased = Mathf.MoveTowards(angle, 0f, _returnRate * Time.deltaTime);
                socketAttach.SetBoltAngle(eased);
                OnBoltProgressChanged?.Invoke(Progress(eased));
            }

            if (_overTorqued && angle <= ClickArc + overTorqueGrace) SetOverTorqued(false);
        }

        /// <summary>
        /// Compares the sweep against the arc the current setting demands, firing the click on the way
        /// up and the over-torque warning beyond it. Both re-arm on the way back down, which falls out
        /// of the applied-force model for free.
        /// </summary>
        private void EvaluateClick()
        {
            float angle = socketAttach.BoltAngle;
            float arc = ClickArc;

            OnBoltProgressChanged?.Invoke(Progress(angle));
            feedback?.SetRotationLoad(HandleHand(), arc <= 0f ? 0f : angle / arc);

            if (!_hasClicked && angle >= arc)
            {
                _hasClicked = true;
                feedback?.PlayClick(HandleHand());
                OnTorqueReached?.Invoke();
            }
            else if (_hasClicked && angle < arc - reArmHysteresis)
            {
                _hasClicked = false;
            }

            SetOverTorqued(angle > arc + overTorqueGrace);
        }

        private void SetOverTorqued(bool over)
        {
            if (over == _overTorqued) return;

            _overTorqued = over;
            feedback?.SetOverTorque(over);

            if (over) OnOverTorque?.Invoke();
            else OnOverTorqueCleared?.Invoke();
        }

        private float Progress(float angle)
        {
            float arc = ClickArc;
            return arc <= 0f ? 0f : angle / arc;
        }

        private void SetSocketInteractablesEnabled(bool enabled)
        {
            if (socketInteractables == null) return;

            foreach (Behaviour interactable in socketInteractables)
            {
                if (interactable != null) interactable.enabled = enabled;
            }
        }

        // ── Gauge ──────────────────────────────────────────────────────────────

        /// <summary>
        /// The gauge is live whenever the wrench is instrumented: setting torque, or seated on a
        /// fastener. Detaching or letting go of one end while loose takes it away again.
        /// </summary>
        private void TickGauge()
        {
            bool live = _state == WrenchState.SettingTorque || IsAttached;

            if (live != _gaugeLive)
            {
                _gaugeLive = live;
                if (live) OnBothEndsGrabbed?.Invoke();
                else OnEndsReleased?.Invoke();
            }

            if (!live) return;

            // Reported continuously rather than on change — the display dedupes on the rounded value,
            // and other listeners may want the unrounded stream.
            OnTorqueChanged?.Invoke(CurrentTorque);
        }

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>
        /// Pulls the wrench off its fastener. Safe to call when not attached. Exposed so a reset button
        /// or a scenario script can release it without simulating a pull.
        /// </summary>
        public void Detach()
        {
            if (!IsAttached) return;

            socketAttach.Detach();
            ExitAttached();
        }
    }
}
