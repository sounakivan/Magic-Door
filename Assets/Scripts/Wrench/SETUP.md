# Torque Wrench — Scene Setup

Build target: `Assets/Scenes/Torque Wrench.unity`

Prototype of the calibration adjustment on a click-type torque wrench. Grab either end with
one hand to carry it; grab both ends and the handle hand screws the grip along the shaft,
setting torque from 50 to 220 ft-lb.

> **Part 1 (§1–8) is the torque-setting prototype; Part 2 (§9–16) extends it to full functionality.**
> Where they disagree, Part 2 wins — it replaces the stock `OneGrabFreeTransformer` in the One Grab
> Transformer slot with `WrenchGrabTransformer`, and adds components the Part 1 tables do not list.
> Build Part 1 first, confirm it works, then layer Part 2 on top.

---

## 1. How the two-hand switch works

One `Grabbable` on the wrench root owns **both** grab points. `Grabbable.BeginTransform()`
picks its transformer from the live grab count:

| Grab points | Transformer | Behaviour |
|---|---|---|
| 1 | `OneGrabFreeTransformer` (stock) | either hand alone carries the wrench |
| 2 | `TorqueScrewTransformer` (ours) | socket hand carries, handle hand twists |

`Grabbable.ProcessPointerEvent` calls `EndTransform()` then `BeginTransform()` on every Select
and Unselect, so the swap happens **mid-grip with no re-squeeze**.

This is why there are no enable/disable gating scripts. An earlier design toggled interactables
by grab state, which does not work: `Interactor.ComputeShouldSelect()` returns `QueuedSelect`,
backed by a queue fed on the trigger-**down edge**. Enabling an interactable while the trigger is
already held would never latch, forcing the user to release and re-grip.

---

## 2. Hierarchy and transforms

Shaft runs along the root's local **+Z**, socket head at the origin. Cylinder primitives are
2 units tall, so `scale.y × 2` is the length.

```
TorqueWrench
├── Body
│   ├── SocketHead
│   └── Shaft
├── SocketGrabPoint
├── HandleAnchor
├── Handle
│   ├── HandleMesh
│   └── HandleGrabPoint
└── TorqueGauge
    └── GaugeCanvas
        └── Label
```

| Object | Primitive | Local Position | Local Rotation | Local Scale |
|---|---|---|---|---|
| `TorqueWrench` | Empty | (0, 0, 0) | (0, 0, 0) | (1, 1, 1) |
| `Body` | Empty | (0, 0, 0) | (0, 0, 0) | (1, 1, 1) |
| `SocketHead` | Cube | (0, 0, 0) | (0, 0, 0) | (0.06, 0.06, 0.05) |
| `Shaft` | Cylinder | (0, 0, 0.245) | (90, 0, 0) | (0.022, 0.225, 0.022) |
| `SocketGrabPoint` | Empty | (0, 0, 0.07) | (0, 0, 0) | (1, 1, 1) |
| `HandleAnchor` | Empty | (0, 0, 0.26) | (0, 0, 0) | (1, 1, 1) |
| `Handle` | Empty | (0, 0, 0.26) | (0, 0, 0) | (1, 1, 1) |
| `HandleMesh` | Cylinder | (0, 0, 0.07) | (90, 0, 0) | (0.036, 0.07, 0.036) |
| `HandleGrabPoint` | Empty | (0, 0, 0.07) | (0, 0, 0) | (1, 1, 1) |
| `TorqueGauge` | Empty | (0, 0.12, 0.25) | (0, 0, 0) | (1, 1, 1) |

Resulting layout: shaft spans z 0.02–0.47, handle mesh 0.26–0.40 at rest and 0.32–0.46 at full
travel, so the grip stays on the shaft across the whole range. Socket grab volume ends at
z 0.13 and handle grab volume starts at 0.18 — a 5 cm gap, which keeps the transformer's
socket-vs-handle identification unambiguous.

> **Delete the auto-added colliders** on `SocketHead`, `Shaft`, and `HandleMesh`. Unity's Cube
> and Cylinder primitives ship with one, and strays interfere with grab candidacy.

> **Keep the root at uniform scale 1.** The socket-hand follow in `TorqueScrewTransformer` does
> not compensate for a scaled parent.

---

## 3. Components

### `TorqueWrench` (root)

**`Grabbable`**

| Field | Value |
|---|---|
| Transfer On Second Selection | **UNCHECKED** ⚠ |
| Add New Points To Front | unchecked |
| Max Grab Points | **2** |
| One Grab Transformer | `OneGrabFreeTransformer` (this object) |
| Two Grab Transformer | `TorqueScrewTransformer` (this object) |
| Target Transform | *empty* (defaults to self) |
| Rigidbody | *empty* |

⚠ **Transfer On Second Selection is the one setting that silently kills the whole design.**
`PointableElement.Select()` starts with:

```csharp
if (_selectingPoints.Count == 1 && _transferOnSecondSelection)
    Cancel(new PointerEvent(_selectingPointIds[0], PointerEventType.Cancel, _selectingPoints[0]));
```

With it on, the second hand cancels the first and the count never reaches 2 — the wrench stays
carryable but never becomes twistable. Default is off; just confirm it.

Leave `Rigidbody` empty. Assigning it enables kinematic locking and throw-on-release, which
would fight the transformer.

⚠ **Assign both transformer slots with the ⊙ circle picker, not by dragging the GameObject.**
The root carries two components implementing `ITransformer`, and `InterfaceDrawer` responds to an
ambiguous drop by deferring to a picker window:

```csharp
if (monos.Count > 1)
    EditorApplication.delayCall += () => InterfacePicker.Show(property, monos);
...
if (candidateObject == null || matchingObject != null) { ...assign... }  // skipped when null
```

Dismiss or miss that picker and the slot silently stays empty. `Start()` only validates slots that
are already non-null, so nothing is logged. `BeginTransform()` then hits `case 2` with a null
transformer, `UpdateTransform()` early-returns, and **the wrench freezes in space the moment the
second hand grabs**.

Assign it in **Edit mode**. `Grabbable.Awake()` caches the slot into a private field
(`TwoGrabTransformer = _twoGrabTransformer as ITransformer`), so assigning during Play sets the
serialized field but never the cached property and appears not to work.

**`OneGrabFreeTransformer`** — stock ISDK, no fields to set.

**`TorqueScrewTransformer`**

| Field | Value |
|---|---|
| Handle Transform | `Handle` |
| Handle Anchor | `HandleAnchor` |
| Shaft Axis | `Forward` |
| Handle Travel | `0.06` |
| Twist Input | `Wrist Roll` |
| Degrees For Full Range | `540` |
| Invert Direction | unchecked |
| Max Degrees Per Update | `15` |
| Log Twist Diagnostics | unchecked |

**Max Degrees Per Update** is a spike filter, not a feel parameter. `GrabInteractor` tweens its
grab pose over half a second after every Select, so the reported hand pose swings for reasons
unrelated to the user's wrist. 15° per update is far above any real wrist roll and far below those
artefacts. Raise it only if fast twisting feels rate-limited.

**`TorqueWrenchController`**

| Field | Value |
|---|---|
| Grabbable | self |
| Screw Transformer | self |
| Min Torque | `50` |
| Max Torque | `220` |

### `SocketGrabPoint` and `HandleGrabPoint`

Identical component sets; only the collider size differs.

| Component | Settings |
|---|---|
| `Rigidbody` | Is Kinematic ✓, Use Gravity ✗ |
| `BoxCollider` | Is Trigger ✓ — socket `(0.075, 0.075, 0.12)`, handle `(0.09, 0.09, 0.16)` |
| `GrabInteractable` | Rigidbody → **its own**, Pointable Element → root `Grabbable` |
| `HandGrabInteractable` | Rigidbody → **its own**, Pointable Element → root `Grabbable` |

> **Each grab point needs its own Rigidbody — do not share one on the root.**
> `GrabInteractable.Start()` does `_colliders = Rigidbody.GetComponentsInChildren<Collider>()`.
> A shared root Rigidbody would give both interactables the union of every collider, making the
> socket and handle ends indistinguishable and breaking the two-grab-point design.

`HandGrabInteractable` auto-resolves its Pointable Element via `GetComponentInParent<Grabbable>()`,
which finds the right one here — but set it explicitly so the wiring is visible in the Inspector.

No `HandGrabPose` children are needed. Without them the hand grabs freely, which is fine for a
prototype; add poses later if you want the fingers to wrap the grip properly.

### `TorqueGauge`

**`TorqueGaugeDisplay`** goes on `TorqueGauge`, which stays **active**. It toggles the
`GaugeCanvas` child. Putting the script on the object it hides would disable the script too, and
`Show()` could never fire.

| Field | Value |
|---|---|
| Gauge Root | `GaugeCanvas` |
| Value Label | `Label` |
| Unit Label | `ft-lb` |
| Face Camera | ✓ |
| Target Camera | *empty* (falls back to `Camera.main` → `CenterEyeAnchor`) |

`GaugeCanvas`: Render Mode **World Space**, Event Camera empty, RectTransform Width `400`
Height `120`, scale `(0.0006, 0.0006, 0.0006)` → about 24 × 7 cm. Remove the `GraphicRaycaster`;
nothing points at this canvas. Leave the GameObject **inactive** in the scene.

`Label`: `TextMeshPro - Text (UI)`, stretch anchors, Font Size `60`, alignment Center/Middle.

---

## 4. Event wiring

On `TorqueWrenchController`, all three targeting the `TorqueGaugeDisplay`:

| Event | Target |
|---|---|
| `On Torque Changed (Single)` | `TorqueGaugeDisplay.SetValue` |
| `On Both Ends Grabbed` | `TorqueGaugeDisplay.Show` |
| `On Ends Released` | `TorqueGaugeDisplay.Hide` |

> For `On Torque Changed`, pick `SetValue` under **Dynamic float** at the top of the dropdown,
> not the Static Parameters section lower down. The static entry sends a fixed inspector value
> and the readout will freeze at that number.

---

## 5. Scene assembly

1. Open `Assets/Scenes/Torque Wrench.unity`.
2. **Confirm interactors exist.** Expand `Camera Rig` and look for `OVRInteraction` →
   `OVRControllerHands` / `OVRHands` with `GrabInteractor` and `HandGrabInteractor` under them.
   If they are missing, add them via *Window → Meta → Tools → Building Blocks*
   (the **Controller Hands** and **Hand Grab** blocks). Without interactors nothing is grabbable.
3. Build the hierarchy above, save it as `Assets/Prefabs/Torque Wrench.prefab`.
4. Drop an instance at roughly `(0, 1.2, 0.4)` — arm's reach in front of `CenterEyeAnchor`.
5. Test with Meta XR Simulator, or build to device. Two-handed twist is hard to judge in the
   simulator; the feel parameters really need a headset.

---

## 6. Test checklist

- Grab the socket end alone → whole wrench follows that hand.
- Grab the handle end alone → whole wrench follows that hand.
- Grab both → gauge appears reading `50 ft-lb`, already populated rather than blank.
- Twist the handle hand clockwise → number climbs, grip screws away from the socket.
- Twist anticlockwise → number falls, grip screws back toward the socket.
- Twist hard past either end → clamps at 50 / 220 with **no wind-up**; reversing responds
  immediately rather than after unwinding the overshoot.
- Release one hand → gauge hides, setting is retained.
- Re-grab both → gauge returns at the retained value.
- While both are held, rotate the socket wrist → the whole wrench turns and the number does
  **not** drift. The twist is measured in body space specifically to prevent this.

---

## 7. What to tune

**`Degrees For Full Range` (540) is the number you will change.** Comfortable wrist roll is about
180° before you need to re-grip, so 540 is roughly three rolls end to end. Too low and the value
races away; too high and reaching 220 is tedious. Adjust it in Play mode.

If the twist does nothing at all, tick **Invert Direction** before assuming anything is broken.
The wrench starts at `_angle = 0`, which is the clamp floor, so a wrong direction is not an
inverted reading — it is *complete deadness*. Negative deltas are discarded and neither the handle
nor the label moves. Twisting the other way is the ten-second test.

If the twist barely registers, switch **Twist Input** to `Hand Orbit`. Wrist Roll reads the hand's
rotation about the shaft axis, which suits a thin grip turned by the wrist. Hand Orbit reads the
hand's position swept around the axis (Meta's approach in `OneGrabRotateTransformer`), which suits
a wide knob. Wrist Roll is the better default for this shape, but the gesture is subjective.

---

## 8. Troubleshooting: twist does nothing

Tick **Log Twist Diagnostics** on `TorqueScrewTransformer` and read the Console. It prints the
hand identification on each two-hand grab, then the per-frame delta and accumulated angle every
15 frames. Turn it off once the wrench behaves.

| Console shows | Cause | Fix |
|---|---|---|
| `delta` clearly non-zero, `angle` pinned at `0.0` | Twist detected, wrong direction — negative deltas discarded at the clamp floor | Tick **Invert Direction** |
| `delta` hovering near `0.000` | Gesture not registering on a thin grip | Switch **Twist Input** to `Hand Orbit` |
| No log lines at all on grabbing both ends | `UpdateTransform` never runs — the two-grab transformer is not active | See below |
| Handle depth **smaller** than socket depth in the begin log | Ends identified backwards; body follows the handle hand, locking the twist to zero | Check the shaft runs along local **+Z** with the socket at the origin |

**No log lines at all** means `Grabbable.BeginTransform()` set `_activeTransformer = null`, so
nothing runs. Check in order:

1. `Two Grab Transformer` on the root `Grabbable` points at `TorqueScrewTransformer`.
2. `Max Grab Points` is `2`, not `1`. At `1` the count is capped and the two-grab branch is
   never reached.
3. `Transfer On Second Selection` is unchecked.

A quick tell without the Console: if the wrench **freezes in space** when the second hand grabs
instead of following your hands, the two-grab transformer is not wired. The gauge still appears
reading 50 either way, because `TorqueWrenchController` reads `SelectingPointsCount` directly and
never consults the transformer.

---

## Note on the overshoot fix

Meta's `OneGrabRotateTransformer` accumulates an unclamped angle and clamps only a copy:

```csharp
_relativeAngle += signedAngle;               // never clamped — winds up past the stop
_constrainedRelativeAngle = _relativeAngle;  // only the copy is clamped
```

Over-twist past the limit and you must unwind the full overshoot before the handle moves again.
`TorqueScrewTransformer` clamps the accumulator in place:

```csharp
_angle = Mathf.Clamp(_angle + delta, 0f, degreesForFullRange);
```

That one-line difference is the main reason the mechanism is a custom `ITransformer` rather than
the stock component.

---
---

# Part 2 — Full Interaction

Extends the torque-setting prototype with attachment to a fastener, sweeping to a click,
over-torque, and per-hand haptics.

## 9. The one geometry rule that matters

**The socket drive axis is perpendicular to the shaft.** The socket goes down onto the bolt while
the shaft acts as a lever, sweeping the plane perpendicular to the bolt axis. Attachment therefore
aligns a dedicated socket transform, not the shaft.

Stated as a convention:

> `SocketAttachPoint` forward (+Z) points **out of the socket opening**.
> `BoltAnchor.Seat` forward (+Z) points **into the fastener** — the same direction the socket
> opening faces once seated.

Get these two facing the same way and the wrench sits on the bolt correctly. Flip one and it seats
upside down.

## 10. New prefab objects

### `SocketAttachPoint` — child of the wrench root

| Field | Value |
|---|---|
| Local Position | (0, -0.03, 0) — the socket opening, at the underside of the head |
| Local Rotation | (90, 0, 0) — rotates +Z onto the wrench's local −Y, i.e. downward |
| Local Scale | (1, 1, 1) |

### `Bolt` prefab

```
Bolt
├── BoltMesh      Cylinder, scale (0.02, 0.015, 0.02) — a short stub standing in +Y
└── Seat          empty, local position (0, 0.015, 0), local rotation (90, 0, 0)
```

`BoltAnchor` goes on `Bolt`:

| Field | Value |
|---|---|
| Seat | `Seat` |
| Rotation Axis | `Forward` |
| Spec Torque | `150` |
| Accepts Wrench | ✓ |

`Seat` rotation (90, 0, 0) puts its +Z pointing down, into the bolt — matching the socket opening.
Delete the cylinder's auto-added collider.

### Gauge additions

Add to `GaugeCanvas`, alongside the existing `Label`:

- `Status` — a second `TextMeshPro - Text (UI)`, font size ~36, centred
- `ProgressFill` *(optional)* — an `Image` with **Image Type = Filled**, Fill Method Horizontal

Both are optional on the component; the gauge still works as a plain number readout without them.

## 11. New components on the wrench root

### Replace the One Grab Transformer

`WrenchGrabTransformer` takes over the One Grab Transformer slot from `OneGrabFreeTransformer`.

⚠ **The root now carries three `ITransformer` components**, so the ambiguous-drop trap from §3 is
worse than before. Use the **⊙ circle picker** on the slot, never a GameObject drag:

| Grabbable slot | Must read |
|---|---|
| One Grab Transformer | `WrenchGrabTransformer` |
| Two Grab Transformer | `TorqueScrewTransformer` |

Verify both after assigning — the picker for one slot lists the same three components as the other.
Once the slot points at the new transformer, the old `OneGrabFreeTransformer` can be removed.

Leave **Max Grab Points at 2**. The controller drops it to 1 on attach and restores it on detach.

### `WrenchSocketAttach`

| Field | Value |
|---|---|
| Wrench Root | the wrench root |
| Attach Point | `SocketAttachPoint` |
| Candidate Anchors | every `BoltAnchor` in the scene |
| Attach Radius | `0.06` |

### `WrenchGrabTransformer`

| Field | Value |
|---|---|
| Socket Attach | the `WrenchSocketAttach` above |
| Shaft Axis | `Forward` |
| Max Bolt Angle | `110` |
| Invert Rotation | unchecked — **expect to flip this**, see §14 |
| Max Degrees Per Update | `15` |

### `WrenchFeedback` plus an `AudioSource`

| Field | Value |
|---|---|
| Interactor Bindings | four entries — see below |
| Audio Source | the `AudioSource` on the root |
| Attach Clip | `Assets/Models/key grab.mp3` *(placeholder)* |
| Click Clip | `Assets/Models/key lock open.mp3` *(placeholder)* |
| Error Clip | `Assets/Models/universfield-error-04-199275.mp3` |

**Interactor Bindings** is the one real wiring cost of per-hand haptics. Expand `Camera Rig`, find
the `GrabInteractor` and `HandGrabInteractor` under each hand, and add four entries:

| Interactor | Hand |
|---|---|
| left `GrabInteractor` | Left |
| left `HandGrabInteractor` | Left |
| right `GrabInteractor` | Right |
| right `HandGrabInteractor` | Right |

Any identifier not listed falls back to buzzing both hands, so a missing entry degrades rather than
breaks. There is no click SFX in the project — the placeholder above is a lock sound. A real ratchet
click is the one asset worth sourcing.

### `TorqueWrenchController` — new fields

| Field | Value |
|---|---|
| Grab Transformer | the `WrenchGrabTransformer` |
| Socket Attach | the `WrenchSocketAttach` |
| Feedback | the `WrenchFeedback` |
| Shaft Axis | `Forward` |
| Handle End Threshold | `0.16` |
| Torque Tick Interval | `5` |
| Min / Max Click Arc | `20` / `70` |
| Over Torque Grace | `8` |
| Re Arm Hysteresis | `3` |
| Socket Interactables | the socket end's `GrabInteractable` **and** `HandGrabInteractable` |
| Detach Pull Distance | `0.25` |
| Release Return Duration | `0.25` |

> **Socket Interactables** must list only the two interactables on `SocketGrabPoint` — never the
> `Grabbable` or a transformer. Disabling those resets the transform, the lesson `DoorController`
> already records.

> Keep `Max Click Arc + Over Torque Grace` comfortably under `Max Bolt Angle`. At the defaults that
> is 78° against a 110° stop, leaving 32° of over-torque travel before the wrench binds.

## 12. Event wiring

All on `TorqueWrenchController`, all targeting `TorqueGaugeDisplay`:

| Event | Target |
|---|---|
| `On Torque Changed (Single)` | `SetValue` — **Dynamic float** |
| `On Both Ends Grabbed` | `Show` |
| `On Ends Released` | `Hide` |
| `On Bolt Progress Changed (Single)` | `SetBoltProgress` — **Dynamic float** |
| `On Torque Reached` | `ShowClicked` |
| `On Over Torque` | `ShowOverTorque` |
| `On Over Torque Cleared` | `ClearAlert` |

Both float events need the **Dynamic float** entry at the top of the dropdown, not the Static
Parameters section — same trap as §4.

`OnBothEndsGrabbed` / `OnEndsReleased` keep their names but now fire on a broader condition: the
gauge is live while setting torque **or** while seated on a fastener. Existing wiring keeps working
unchanged; the names are simply narrower than what they now mean.

## 13. Test checklist

**Attachment gating**
- Hold by the handle, bring the socket to a bolt → snaps on, attach sound, pulse in the holding hand
- Hold by the **socket** instead, bring it to the same bolt → nothing happens, by design
- With the wrench seated, try to grab the socket end → refused, its interactables are off

**Sweeping**
- Grab the handle and sweep → gauge shows a rising percentage, rumble builds with load
- Reach the arc → click sound, sharp tick, gauge turns green reading `TORQUE REACHED`
- Keep going → error sound, both controllers pulse, gauge turns red reading `OVER-TORQUE`
- Ease back → over-torque clears, then the click re-arms and can fire again
- Release the handle → sweep eases back to rest over ~0.25 s

**The arc should scale.** Set 50 ft-lb and note the sweep needed to click; set 220 and it should take
noticeably further. This is the link between the two phases, so it is the most important thing to
confirm.

**Regression on Part 1**
- Two-handed grab still sets torque, and the wrench now swings to span the two hands
- The value still survives a release and re-grab
- With the wrench seated, grabbing both ends must **not** drag it off the bolt — that is the
  `MaxGrabPoints` cap doing its job

**Detach**
- Yank the handle hard while seated → comes off, and the socket interactables come back

## 14. What to tune

**`Invert Rotation` on `WrenchGrabTransformer` — expect to flip this.** Which sweep direction counts
as tightening depends on which way the bolt seat's axis points, and the failure mode is the same
deadness described in §7: the sweep is clamped at 0, so pushing the wrong way does nothing at all
rather than reading backwards. Sweep the other way before assuming anything is broken.

**`Align To Hand Span` on `TorqueScrewTransformer`** turns the new two-hand alignment off, restoring
the socket-follow behaviour from Part 1 — useful for an A/B comparison on device. `Align Duration`
(0.12 s) is how long the swing into line takes; twist is suppressed for that window because the
reference frame is moving.

**`Min` / `Max Click Arc`** is the feel of the whole torquing phase. Too small and the click fires
before the sweep registers as effort; too large and reaching high torque becomes a workout.

## 15. Diagnostics

Both transformers carry a diagnostics toggle:

- `TorqueScrewTransformer > Log Twist Diagnostics` — hand identification and twist deltas
- `WrenchGrabTransformer > Log Diagnostics` — active branch, sweep per update, pull distance

The grab transformer's branch line is the fastest way to confirm attachment took effect: it logs
`branch = Bolted` on the first grab after seating.

## 16. Architecture notes

Worth knowing if you extend this further.

**Dependencies run one way.** `TorqueWrenchController` calls into `WrenchSocketAttach`,
`WrenchGrabTransformer` and `WrenchFeedback`; none of them call back. Every policy decision — when to
attach, when to click, when to detach — lives in the controller alone.

**The seated pose has exactly one owner.** `WrenchSocketAttach.SetBoltAngle` is the only thing that
writes the wrench transform while bolted, and it rebuilds the pose from the seat every call. That is
why the attached pose is stored seat-relative: a bolt on something that moves carries the wrench
with it rather than leaving it at stale world coordinates.

**Both transformers clamp their accumulator in place.** Meta's `OneGrabRotateTransformer` clamps only
a copy, so over-travel winds up and has to be unwound before anything responds. Ours clamp the
accumulator itself, in both the twist and the sweep.

**Branch flips re-capture their references.** Seating and unseating both happen while a hand is still
holding on, so the wrench moves underneath that hand and every grab-relative reference goes stale.
`WrenchGrabTransformer.RecaptureReferences` re-derives them on the flip. Without it, detaching makes
the wrench jump to a pose captured before it was ever on the bolt, and attaching makes the pull
measurement read the snap itself as the user yanking — enough, for any noticeable tilt correction, to
trip the detach threshold on the first frame.

---

## 17. Automated build status (MCP)

Built onto the **scene instance** in `Torque Wrench.unity`, so everything below shows as prefab
overrides. Review them in the Inspector's Overrides dropdown, then Apply All.

### Done automatically

- `SocketAttachPoint` created — local (0, -0.03, 0), rot (90, 0, 0). Forward verified as (0, -1, 0).
- `Bolt` created at world (0.05, 1, 0) with `BoltMesh` and `Seat`. Seat forward verified as (0, -1, 0),
  matching the socket. Cylinder collider removed.
- Components added to the wrench root: `WrenchSocketAttach`, `WrenchGrabTransformer`,
  `WrenchFeedback`, `AudioSource`. `BoltAnchor` added to `Bolt`.
- All numeric, enum and bool fields verified correct — most were already right from script defaults.
- All three audio clips assigned by asset path.
- `logTwistDiagnostics` turned off.

### Left manual — object references and events

The MCP build cannot write scene-object references or UnityEvent listeners. Most references
auto-resolve at runtime through `GetComponent` fallbacks, so only these actually need setting:

| # | Field | Assign |
|---|---|---|
| 1 | `Grabbable > One Grab Transformer` | **`WrenchGrabTransformer`** — currently still `GrabFreeTransformer` |
| 2 | `WrenchSocketAttach > Attach Point` | `SocketAttachPoint` |
| 3 | `WrenchSocketAttach > Candidate Anchors` | size 1, element 0 = `Bolt` |
| 4 | `BoltAnchor > Seat` | `Seat` |
| 5 | `TorqueWrenchController > Socket Interactables` | size 2 — `SocketGrabPoint`'s `GrabInteractable` and `HandGrabInteractable` |
| 6 | `WrenchFeedback > Interactor Bindings` | size 4 — the rig interactors, tagged Left/Right (see §11) |

**Item 1 is the one that breaks everything if missed** — use the ⊙ picker, and remember the root now
carries three `ITransformer` components.

Items that do **not** need setting, because the scripts resolve them in `Awake`:
`WrenchSocketAttach.wrenchRoot`, `WrenchGrabTransformer.socketAttach`, and the controller's
`grabTransformer`, `socketAttach` and `feedback`. Verified: `WrenchRoot` already reads as the
wrench root.

### Four new event wirings

The three Part 1 wirings are already in place. Add these on `TorqueWrenchController`:

| Event | Target |
|---|---|
| `On Bolt Progress Changed (Single)` | `TorqueGaugeDisplay.SetBoltProgress` — **Dynamic float** |
| `On Torque Reached` | `TorqueGaugeDisplay.ShowClicked` |
| `On Over Torque` | `TorqueGaugeDisplay.ShowOverTorque` |
| `On Over Torque Cleared` | `TorqueGaugeDisplay.ClearAlert` |

### Known mess to clean up

A `Status` GameObject was created under `TorqueGauge > Gauge > Panel` with a **broken RectTransform**
(localScale ~1666, garbage localPosition), because `create` interprets `position` as world space and
the gauge canvas is scaled to 0.0006. It could not be fixed or deleted afterwards: the gauge canvas
is inactive, and the MCP `modify` and `delete` actions cannot target inactive objects at all.

**Delete `Status` and recreate it** via right-click on `Panel` → UI → Text - TextMeshPro, which sets
up the RectTransform properly. Then assign it to `TorqueGaugeDisplay > Status Label`. The status
label is optional — the gauge works as a plain number readout without it.

While `Status` has that transform, the MCP tools log `Assertion failed on expression: 'ValidTRS()'`
whenever they serialize the hierarchy. Harmless, and it stops once the object is fixed.

### MCP capability notes for future sessions

- **Writable**: scalars, bools, enums, Vectors, strings — including private `[SerializeField]`;
  asset-path references (AudioClip, Material, Prefab); component add/remove; GameObject create.
- **Not writable**: scene-object and component references (fails on every value form tried, with a
  misleading `Property 'x' not found. Did you mean: x?`); UnityEvent persistent listeners.
- **Writes are not atomic** — in a mixed call the valid properties apply while others fail. Always
  read back.
- **`create` treats `position` as world; `modify` treats it as local.** Create then immediately
  correct with `modify`.
- **Inactive objects** are visible to `find` but unreachable by `modify`, `delete` and
  `get_components`. Build anything nested under a disabled canvas before disabling it.

---

## 18. Detach fix — re-attach hysteresis

**Symptom:** the wrench could never be pulled off the bolt, during or after torquing.

**Cause:** detaching moves the *hand*, not the wrench. The wrench stays pinned at the seat until
free carry takes over, so it was still well inside the 6 cm attach radius when the next frame's
proximity scan ran:

```
pull > threshold -> Detach() -> next LateUpdate -> state = Free
                 -> TickLoose() -> TryAttachNearest()
                 -> socket still on the seat -> re-attaches instantly
```

`BaseAnchor.postReleaseCooldown` in the door system guards the identical hazard.

**Fix:** `WrenchSocketAttach` now refuses the anchor it just left until the socket has genuinely
cleared it. Distance based rather than timed, so it cannot re-seat early just because a timer
expired while the wrench was still sitting on the bolt.

| Field | Default | Meaning |
|---|---|---|
| `Reattach Hysteresis` | `2.5` | Multiple of Attach Radius the socket must clear before re-seating on the same anchor. 2.5 x 6 cm = 15 cm. |

`WrenchSocketAttach.BlockedAnchor` exposes the anchor currently being refused — non-null right
after a detach, null once cleared. Check it first if the wrench ever sticks again.

**Second factor:** `Detach Pull Distance` was 0.25 m, lowered to **0.15 m**. Only radial and axial
drift counts toward pull — sweeping the handle around the bolt becomes rotation, not pull — so the
threshold is roughly how far you must lift *straight off* the fastener. A quarter of a metre of pure
lift is a bigger motion than it sounds.

To tune it, tick `WrenchGrabTransformer > Log Diagnostics` and watch the `pull` figure while you
move; set the threshold just above whatever normal sweeping produces.

> Raising `Reattach Hysteresis` too high makes deliberate re-attachment awkward, since the socket
> must leave that larger radius before it will seat again. 2.5 is comfortable at a 6 cm attach radius.
