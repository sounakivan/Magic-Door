using System.Collections.Generic;
using Oculus.Interaction;
using UnityEngine;

namespace MagicDoor.Wrench
{
    /// <summary>Which physical controller a cue is routed to.</summary>
    public enum WrenchHand
    {
        Left = 0,
        Right = 1
    }

    /// <summary>
    /// Audio and per-hand haptics for the wrench. Two jobs:
    ///
    ///   1. Maps an Interaction SDK pointer identifier onto a physical controller, so a cue can be
    ///      sent to the hand that actually caused it rather than buzzing both.
    ///   2. Mixes every haptic request into a single amplitude per hand, per frame.
    ///
    /// The mixer matters. Competing coroutines each calling OVRInput.SetControllerVibration fight
    /// over one channel, and whichever ran last wins — so a sustained over-torque buzz would be
    /// silently cancelled by any short tick that happened to finish during it. Instead requests are
    /// accumulated as state and resolved once in LateUpdate: the loudest of the active pulse and the
    /// current sustained level is what actually gets sent.
    ///
    /// Handedness is resolved from an explicit inspector list rather than inferred. The SDK exposes
    /// Interactor.Identifier and a PointerEvent carries the same value, but nothing maps an
    /// identifier back to a controller — so the four rig interactors are named here, once.
    ///
    /// Uses the legacy OVRInput vibration API, matching GrabbableItem in the door system. The haptics
    /// package (com.meta.xr.sdk.haptics) is installed and would give richer envelopes, but it needs
    /// .haptic assets authored in Meta Haptics Studio. OVRHapticsClip is the middle path if these
    /// flat pulses turn out too blunt.
    /// </summary>
    public class WrenchFeedback : MonoBehaviour
    {
        /// <summary>Binds one rig interactor to the controller it belongs to.</summary>
        [System.Serializable]
        public class InteractorBinding
        {
            [Tooltip("A GrabInteractor or HandGrabInteractable's interactor from the camera rig. Must " +
                     "implement IInteractorView, which every SDK interactor does.")]
            public MonoBehaviour interactor;

            [Tooltip("Which controller this interactor drives.")]
            public WrenchHand hand;
        }

        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("Hand Routing")]
        [Tooltip("Every interactor that can grab the wrench, tagged with its controller. Typically " +
                 "four entries: left and right GrabInteractor, left and right HandGrabInteractor. " +
                 "Cues fall back to both hands for any identifier not listed here.")]
        [SerializeField] private InteractorBinding[] interactorBindings;

        [Header("Audio")]
        [Tooltip("AudioSource for all wrench one-shots. Leave empty to search this object.")]
        [SerializeField] private AudioSource audioSource;

        [Tooltip("Played when the socket seats onto a bolt.")]
        [SerializeField] private AudioClip attachClip;

        [Tooltip("Played once when the set torque is reached — the wrench's click.")]
        [SerializeField] private AudioClip clickClip;

        [Tooltip("Played once when rotation carries past the click into over-torque.")]
        [SerializeField] private AudioClip errorClip;

        [Header("Haptic Levels")]
        [Tooltip("Amplitude and duration of one torque-setting detent tick.")]
        [SerializeField, Range(0f, 1f)] private float tickAmplitude = 0.35f;
        [SerializeField, Min(0f)] private float tickDuration = 0.03f;

        [Tooltip("Amplitude and duration of the pulse when the socket seats onto a bolt.")]
        [SerializeField, Range(0f, 1f)] private float attachAmplitude = 0.60f;
        [SerializeField, Min(0f)] private float attachDuration = 0.08f;

        [Tooltip("Amplitude and duration of the click when the set torque is reached. Deliberately " +
                 "the sharpest cue in the set.")]
        [SerializeField, Range(0f, 1f)] private float clickAmplitude = 1.00f;
        [SerializeField, Min(0f)] private float clickDuration = 0.06f;

        [Tooltip("Ceiling of the sustained rumble while sweeping the bolt. Scaled by how close the " +
                 "sweep is to the click point, so resistance builds as the fastener tightens.")]
        [SerializeField, Range(0f, 1f)] private float rotationLoadCeiling = 0.25f;

        [Tooltip("Sustained amplitude while over-torqued, and how fast it pulses in Hz. Pulsing reads " +
                 "as a warning where a flat buzz reads as a malfunction.")]
        [SerializeField, Range(0f, 1f)] private float overTorqueAmplitude = 0.50f;
        [SerializeField, Min(0.1f)] private float overTorquePulseHz = 6f;

        // ── Private State ──────────────────────────────────────────────────────

        private readonly Dictionary<int, WrenchHand> _identifierToHand = new Dictionary<int, WrenchHand>();

        // Per-hand mixer state, indexed by the WrenchHand enum.
        private readonly float[] _pulseAmplitude = new float[2];
        private readonly float[] _pulseRemaining = new float[2];
        private readonly float[] _sustainedAmplitude = new float[2];

        private bool _overTorqueActive;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        private void Awake()
        {
            if (audioSource == null)
                audioSource = GetComponent<AudioSource>();

            BuildHandRouting();
        }

        private void LateUpdate()
        {
            ResolveHaptics();
        }

        private void OnDisable()
        {
            // Never leave a controller buzzing because the wrench was deactivated mid-cue.
            ClearAll();
        }

        private void OnDestroy()
        {
            ClearAll();
        }

        // ── Hand Routing ───────────────────────────────────────────────────────

        /// <summary>
        /// Builds the identifier map. Interactor.Identifier is assigned by the SDK during its own
        /// initialisation, so this runs in Awake and is re-checked lazily on lookup miss.
        /// </summary>
        private void BuildHandRouting()
        {
            _identifierToHand.Clear();
            if (interactorBindings == null) return;

            foreach (InteractorBinding binding in interactorBindings)
            {
                if (binding == null || binding.interactor == null) continue;

                if (binding.interactor is IInteractorView view)
                    _identifierToHand[view.Identifier] = binding.hand;
                else
                    Debug.LogWarning($"[TorqueWrench] {binding.interactor.GetType().Name} does not " +
                                     "implement IInteractorView, so it cannot be routed to a hand.", this);
            }
        }

        /// <summary>
        /// Resolves a pointer identifier to a controller. Returns false when the identifier is not in
        /// the map, in which case callers should fall back to buzzing both hands rather than guessing.
        /// </summary>
        public bool TryGetHand(int pointerIdentifier, out WrenchHand hand)
        {
            if (_identifierToHand.TryGetValue(pointerIdentifier, out hand)) return true;

            // Identifiers are assigned during SDK start-up, which can land after our Awake.
            // Rebuild once and retry before giving up.
            BuildHandRouting();
            return _identifierToHand.TryGetValue(pointerIdentifier, out hand);
        }

        // ── Public API: Discrete Cues ──────────────────────────────────────────

        /// <summary>One detent tick while setting torque. Routed to the twisting hand.</summary>
        public void PlayTorqueTick(WrenchHand? hand)
        {
            Pulse(hand, tickAmplitude, tickDuration);
        }

        /// <summary>The socket seating onto a bolt. Routed to whichever hand is carrying.</summary>
        public void PlayAttach(WrenchHand? hand)
        {
            Pulse(hand, attachAmplitude, attachDuration);
            PlayClip(attachClip);
        }

        /// <summary>The wrench clicking as the set torque is reached.</summary>
        public void PlayClick(WrenchHand? hand)
        {
            Pulse(hand, clickAmplitude, clickDuration);
            PlayClip(clickClip);
        }

        /// <summary>The moment rotation carries past the click. Fires once per over-torque episode.</summary>
        public void PlayOverTorqueOnset()
        {
            PlayClip(errorClip);
        }

        // ── Public API: Sustained Cues ─────────────────────────────────────────

        /// <summary>
        /// Sets the rumble representing resistance while sweeping the bolt. Pass a 0–1 load, normally
        /// sweep divided by click arc. Call every frame while sweeping; call with 0 to stop.
        /// </summary>
        public void SetRotationLoad(WrenchHand? hand, float normalizedLoad)
        {
            ClearSustained();
            if (normalizedLoad <= 0f) return;

            float amplitude = Mathf.Clamp01(normalizedLoad) * rotationLoadCeiling;
            ApplySustained(hand, amplitude);
        }

        /// <summary>
        /// Turns the over-torque warning on or off. Always both hands — it is the one cue that should
        /// not be attributable to a single hand, because the whole action is wrong.
        /// </summary>
        public void SetOverTorque(bool active)
        {
            if (active == _overTorqueActive) return;

            _overTorqueActive = active;
            if (active) PlayOverTorqueOnset();
        }

        /// <summary>Stops every sustained cue. Discrete pulses already in flight are allowed to finish.</summary>
        public void ClearSustained()
        {
            _sustainedAmplitude[0] = 0f;
            _sustainedAmplitude[1] = 0f;
        }

        /// <summary>Stops everything immediately, including the over-torque state.</summary>
        public void ClearAll()
        {
            _overTorqueActive = false;
            ClearSustained();
            _pulseRemaining[0] = _pulseRemaining[1] = 0f;
            _pulseAmplitude[0] = _pulseAmplitude[1] = 0f;

            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.LTouch);
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
        }

        // ── Haptic Mixer ───────────────────────────────────────────────────────

        private void Pulse(WrenchHand? hand, float amplitude, float duration)
        {
            if (amplitude <= 0f || duration <= 0f) return;

            if (hand.HasValue)
            {
                ApplyPulse((int)hand.Value, amplitude, duration);
                return;
            }

            ApplyPulse(0, amplitude, duration);
            ApplyPulse(1, amplitude, duration);
        }

        private void ApplyPulse(int index, float amplitude, float duration)
        {
            // Keep the stronger of the two rather than overwriting, so a sharp click is not
            // downgraded by a tick that happens to land in the same frame.
            if (amplitude >= _pulseAmplitude[index] || _pulseRemaining[index] <= 0f)
                _pulseAmplitude[index] = amplitude;

            _pulseRemaining[index] = Mathf.Max(_pulseRemaining[index], duration);
        }

        private void ApplySustained(WrenchHand? hand, float amplitude)
        {
            if (hand.HasValue)
            {
                _sustainedAmplitude[(int)hand.Value] = amplitude;
                return;
            }

            _sustainedAmplitude[0] = amplitude;
            _sustainedAmplitude[1] = amplitude;
        }

        /// <summary>
        /// Collapses all requests into one vibration call per hand. Runs every frame so a sustained
        /// cue keeps itself alive and a cleared one actually stops.
        /// </summary>
        private void ResolveHaptics()
        {
            float overTorque = 0f;
            if (_overTorqueActive)
            {
                // Square pulse rather than a sine, so it reads as an alarm rather than a wobble.
                bool on = Mathf.Repeat(Time.time * overTorquePulseHz, 1f) < 0.5f;
                overTorque = on ? overTorqueAmplitude : 0f;
            }

            for (int index = 0; index < 2; index++)
            {
                float pulse = 0f;
                if (_pulseRemaining[index] > 0f)
                {
                    _pulseRemaining[index] -= Time.deltaTime;
                    pulse = _pulseAmplitude[index];
                    if (_pulseRemaining[index] <= 0f) _pulseAmplitude[index] = 0f;
                }

                float amplitude = Mathf.Max(pulse, Mathf.Max(_sustainedAmplitude[index], overTorque));
                amplitude = Mathf.Clamp01(amplitude);

                OVRInput.SetControllerVibration(1f, amplitude, ControllerFor(index));
            }
        }

        private static OVRInput.Controller ControllerFor(int index)
        {
            return index == (int)WrenchHand.Left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
        }

        // ── Audio ──────────────────────────────────────────────────────────────

        private void PlayClip(AudioClip clip)
        {
            if (clip == null || audioSource == null) return;
            audioSource.PlayOneShot(clip);
        }
    }
}
