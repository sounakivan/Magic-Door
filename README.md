# Magic Door — XR Door Interaction System

> A modular, event-driven door interaction system for Meta Quest built with the Meta Interaction SDK (ISDK) v201 and Unity.

---

## How to Run

**Requirements**
- Unity `[VERSION]` (URP)
- Meta XR All-in-One SDK `[VERSION]`
- Target platform: Android (Meta Quest 2 / 3 / Pro)

**Steps**
1. Clone the repo and open the project in Unity.
2. Open the scene at `Assets/Scenes/[SCENE NAME]`.
3. Connect your Quest headset via USB and enable Developer Mode.
4. In **File → Build Settings**, confirm the platform is set to **Android**.
5. Hit **Build and Run** (or use Meta Quest Developer Hub for wireless deployment).

> The project does not require any external API keys or backend services.

---

## Interaction Model

The door system is built around a **key-and-knob** metaphor:

1. **Locked state** — The door knob's grab interactables are disabled. A locked-padlock icon floats above the knob. Reaching for the knob plays a "locked" audio cue.
2. **Key insertion** — The player picks up a physical key and inserts it into the key anchor on the door. Correct key type unlocks the door; the icon switches to an unlocked padlock.
3. **Opening** — Once unlocked, the player grabs the knob and physically rotates the door. The door creak audio scales with swing progress. Reaching the open threshold reveals objects behind the door (per key type: Gold / Silver).
4. **Re-locking** — Removing the key while the door is closed re-locks it. The key cannot be removed while the door is even slightly open.

---

## Key Design Decisions

### Event-Driven Architecture
All state changes propagate through `UnityEvent` hooks on `DoorController`, keeping physics interaction logic fully decoupled from world-consequence systems (reveal objects, audio, UI). New listeners can be wired in the Inspector without touching any script.

### Abstract Base Classes (`GrabbableItem`, `BaseAnchor`)
Grabbable behaviour and feedback (audio, haptics) live in `GrabbableItem`. Anchor snap logic lives in `BaseAnchor`. Subclasses (`KeyItem`, `KeyAnchor`) only add domain-specific behaviour, making it straightforward to add new key types or interactable props.

### Transformer-Owned Rotation
The Meta SDK's `OneGrabRotateTransformer` owns all physical door rotation. `DoorController` reads the hinge angle each frame and maps it to a 0–1 progress value — it never drives the door itself. This avoids fighting the SDK's physics and lets constraint values be tuned entirely in the Inspector.

### Knob Feedback via Polling (`LockedKnobFeedback`)
Rather than coupling the feedback script to specific UnityEvents, `LockedKnobFeedback` polls `DoorController.KeyInserted` once per frame. This makes the component self-healing: even if Inspector event wiring is incomplete, the canvas state stays correct.

### ScriptableObject Feedback Data (`GrabbableFeedbackData`)
Audio clips and haptic values are stored in per-object ScriptableObject assets. No global audio manager or singleton is needed — each grabbable owns its feedback profile and can be tuned independently.

---

## Technical Tradeoffs

| Decision | Benefit | Cost |
|---|---|---|
| Transformer-owned rotation (no Rigidbody drive) | Zero fighting with SDK physics; constraints editable at runtime | Door angle must be inferred from `localEulerAngles` with signed-angle correction |
| Polling `KeyInserted` in `Update()` | Robust to missing event wiring | One bool read per frame on the knob object (negligible) |
| `OnTriggerEnter` for locked-knob sound | No dependency on ISDK hover events; works with any collider layer | Requires the sphere collider to be a trigger and the layer matrix to be configured |
| `UnityEvent` for all cross-system communication | Zero compile-time coupling; easily extended in the Inspector | Events must be wired correctly; silent failures if wiring is missing |
| Key removal gated on door state (polled in `Update`) | Prevents key extraction while door is mid-swing | Adds one float comparison per frame to the door update loop |

---

## What I Would Improve Next

- **[ ]** [YOUR ITEM — e.g. "Add a door handle animation that plays on unlock"]
- **[ ]** [YOUR ITEM — e.g. "Support multiple key anchors on the same door"]
- **[ ]** [YOUR ITEM — e.g. "Replace polling in LockedKnobFeedback with a proper observer pattern"]
- **[ ]** [YOUR ITEM — e.g. "Add a save/load system to persist door and key state between sessions"]
- **[ ]** [YOUR ITEM — e.g. "Introduce a difficulty layer where keys must be found in the environment"]

---

## Project Structure

```
Assets/Scripts/Door/
├── Core/
│   ├── BaseAnchor.cs          # Abstract snap-anchor base
│   └── GrabbableItem.cs       # Abstract grabbable with audio + haptics
├── Anchors/
│   └── KeyAnchor.cs           # Concrete anchor that validates key type
├── Door/
│   └── DoorController.cs      # State machine: locked/unlocked, swing progress, reveals
├── Feedback/
│   ├── GrabbableFeedbackData.cs   # ScriptableObject: clips + haptic values
│   ├── LockedKnobFeedback.cs      # Knob icon + locked-sound on trigger enter
│   └── DoorCreakAudio.cs          # Creak audio driven by swing progress
└── Keys/
    ├── KeyItem.cs             # Grabbable key with anchor snap logic
    └── KeyType.cs             # Enum: Gold, Silver
```

---

*Built with Unity · Meta Interaction SDK v201 · C#*
