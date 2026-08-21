using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MagicDoor.Wrench
{
    /// <summary>
    /// World-space torque readout for the wrench. Shows a rounded value with a unit suffix,
    /// turns itself on only while both ends are held, and faces the player.
    ///
    /// This component must sit on a GameObject that stays active — it toggles a separate
    /// <see cref="gaugeRoot"/> child. Putting it on the object it hides would disable the
    /// script along with the canvas, and <see cref="Show"/> could never fire.
    ///
    /// Expected hierarchy:
    ///   TorqueGauge      ← this component, always active
    ///   └── GaugeCanvas  ← gaugeRoot: world-space Canvas, toggled
    ///       └── Label    ← valueLabel: TMP_Text
    ///
    /// Inspector wiring required (from <see cref="TorqueWrenchController"/>):
    ///   OnTorqueChanged        →  SetValue(float)
    ///   OnBothEndsGrabbed      →  Show()
    ///   OnEndsReleased         →  Hide()
    ///   OnBoltProgressChanged  →  SetBoltProgress(float)
    ///   OnTorqueReached        →  ShowClicked()
    ///   OnOverTorque           →  ShowOverTorque()
    ///   OnOverTorqueCleared    →  ClearAlert()
    ///
    /// The status label and progress bar are both optional, so the gauge still works as a plain
    /// number readout if they are left unassigned.
    /// </summary>
    public class TorqueGaugeDisplay : MonoBehaviour
    {
        // ── Inspector ──────────────────────────────────────────────────────────

        [Header("References")]
        [Tooltip("The canvas GameObject shown and hidden with the grab state. Must be a child of " +
                 "this object, not this object itself. Leave it inactive in the scene.")]
        [SerializeField] private GameObject gaugeRoot;

        [Tooltip("The TextMeshPro label that renders the torque value.")]
        [SerializeField] private TMP_Text valueLabel;

        [Tooltip("Optional second label for the torquing state — sweep progress, then the click and " +
                 "over-torque messages. Leave empty to run without one.")]
        [SerializeField] private TMP_Text statusLabel;

        [Tooltip("Optional bar that fills as the sweep approaches the click. Driven through fillAmount, " +
                 "so it must be an Image with Image Type set to Filled.")]
        [SerializeField] private Image progressFill;

        [Header("Formatting")]
        [Tooltip("Unit suffix appended after the number, e.g. \"137 ft-lb\".")]
        [SerializeField] private string unitLabel = "ft-lb";

        [Tooltip("Shown on the status label once the sweep reaches the set torque.")]
        [SerializeField] private string clickedMessage = "TORQUE REACHED";

        [Tooltip("Shown on the status label while the sweep is past the click.")]
        [SerializeField] private string overTorqueMessage = "OVER-TORQUE";

        [Header("State Colours")]
        [Tooltip("Normal readout colour.")]
        [SerializeField] private Color normalColor = Color.white;

        [Tooltip("Colour once the set torque has been reached.")]
        [SerializeField] private Color clickedColor = new Color(0.35f, 0.95f, 0.45f);

        [Tooltip("Colour while over-torqued.")]
        [SerializeField] private Color errorColor = new Color(1f, 0.35f, 0.30f);

        [Header("Billboard")]
        [Tooltip("Rotates the gauge to face the player each frame so it stays readable from any grip angle.")]
        [SerializeField] private bool faceCamera = true;

        [Tooltip("Camera the gauge turns toward. Falls back to Camera.main, which on an OVRCameraRig " +
                 "resolves to CenterEyeAnchor.")]
        [SerializeField] private Camera targetCamera;

        // ── Private State ──────────────────────────────────────────────────────

        private int _lastShownValue = int.MinValue;
        private Alert _alert = Alert.None;
        private float _progress;

        /// <summary>Which message, if any, is overriding the progress readout.</summary>
        private enum Alert
        {
            None = 0,
            Clicked = 1,
            OverTorque = 2
        }

        // ── Public Accessors ───────────────────────────────────────────────────

        /// <summary>Whether the gauge is currently on screen.</summary>
        public bool IsVisible => gaugeRoot != null && gaugeRoot.activeSelf;

        // ── Unity Lifecycle ────────────────────────────────────────────────────

        private void Awake()
        {
            if (gaugeRoot != null)
                gaugeRoot.SetActive(false);
        }

        private void LateUpdate()
        {
            if (!faceCamera || !IsVisible) return;

            Camera camera = ResolveCamera();
            if (camera == null) return;

            // Face away from the camera so the canvas's +Z, which points out of its front, aims at the viewer.
            Vector3 awayFromCamera = transform.position - camera.transform.position;
            if (awayFromCamera.sqrMagnitude < 1e-6f) return;

            transform.rotation = Quaternion.LookRotation(awayFromCamera, camera.transform.up);
        }

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>
        /// Updates the readout. Wire this to TorqueWrenchController.OnTorqueChanged. The value is
        /// rounded to a whole number, and redundant updates are skipped so TextMeshPro only rebuilds
        /// its mesh when the displayed number actually changes.
        /// </summary>
        public void SetValue(float torque)
        {
            int rounded = Mathf.RoundToInt(torque);
            if (rounded == _lastShownValue) return;

            _lastShownValue = rounded;

            if (valueLabel != null)
                valueLabel.text = $"{rounded} {unitLabel}";
        }

        /// <summary>Shows the gauge. Wire this to TorqueWrenchController.OnBothEndsGrabbed.</summary>
        public void Show()
        {
            if (gaugeRoot == null) return;

            // Clear the dedupe cache so the next SetValue always writes, even if the wrench was
            // released and re-grabbed at exactly the same reading.
            _lastShownValue = int.MinValue;
            _progress = 0f;
            _alert = Alert.None;
            ApplyAlert();
            gaugeRoot.SetActive(true);
        }

        /// <summary>Hides the gauge. Wire this to TorqueWrenchController.OnEndsReleased.</summary>
        public void Hide()
        {
            _alert = Alert.None;

            if (gaugeRoot != null)
                gaugeRoot.SetActive(false);
        }

        /// <summary>
        /// Updates the sweep readout. Wire this to TorqueWrenchController.OnBoltProgressChanged, which
        /// sends sweep divided by click arc — so 1 is the click point and above 1 is over-torque.
        /// </summary>
        public void SetBoltProgress(float progress)
        {
            _progress = Mathf.Max(0f, progress);

            if (progressFill != null)
                progressFill.fillAmount = Mathf.Clamp01(_progress);

            // While an alert is showing, its message owns the status line.
            if (_alert == Alert.None) WriteStatus($"{Mathf.RoundToInt(_progress * 100f)}%");
        }

        /// <summary>The set torque has been reached. Wire this to OnTorqueReached.</summary>
        public void ShowClicked()
        {
            _alert = Alert.Clicked;
            ApplyAlert();
        }

        /// <summary>The sweep has carried past the click. Wire this to OnOverTorque.</summary>
        public void ShowOverTorque()
        {
            _alert = Alert.OverTorque;
            ApplyAlert();
        }

        /// <summary>Returns the gauge to its normal colours. Wire this to OnOverTorqueCleared.</summary>
        public void ClearAlert()
        {
            _alert = Alert.None;
            ApplyAlert();
        }

        // ── Helpers ────────────────────────────────────────────────────────────

        /// <summary>Pushes the current alert to both the colour and the status message.</summary>
        private void ApplyAlert()
        {
            Color colour = _alert switch
            {
                Alert.Clicked => clickedColor,
                Alert.OverTorque => errorColor,
                _ => normalColor
            };

            if (valueLabel != null) valueLabel.color = colour;
            if (progressFill != null) progressFill.color = colour;

            string message = _alert switch
            {
                Alert.Clicked => clickedMessage,
                Alert.OverTorque => overTorqueMessage,
                _ => $"{Mathf.RoundToInt(_progress * 100f)}%"
            };

            WriteStatus(message);
        }

        private void WriteStatus(string message)
        {
            if (statusLabel == null) return;
            if (statusLabel.text == message) return;

            statusLabel.text = message;
            statusLabel.color = valueLabel != null ? valueLabel.color : statusLabel.color;
        }

        private Camera ResolveCamera()
        {
            if (targetCamera == null)
                targetCamera = Camera.main;

            return targetCamera;
        }
    }
}
