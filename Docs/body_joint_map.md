# Body joint map (Meta → Pico 24)

Quest APK maps Meta IOBT bones to **Pico `BodyTrackerRole` 0–23** before send.
PC / SDK / run3D / `get_body_joints_pose(24, 7)` consume Pico order — **no PC post-process remap**.

Edit: [`Assets/Resources/BodyJointMap.json`](../Assets/Resources/BodyJointMap.json)

## Wire format

```json
"Body": {
  "len": 24,
  "joints": [
    { "p": "x,y,z,qx,qy,qz,qw", "t": 123, "va": "0,0,0,0,0,0", "wva": "0,0,0,0,0,0" }
  ]
}
```

- Always 24 slots when mode is Upper or Full-body.
- Unmapped / invalid Meta bone → identity `p` (`0,0,0,0,0,0,1`), never null.
- Upper mode: legs (`FullBody_*` in the map) stay identity.
- Full mode: `Body_*` map names are remapped to `FullBody_*` automatically.

## Pico roles (target indices)

| i | Role | i | Role |
|---|------|---|------|
| 0 | Pelvis | 12 | NECK |
| 1 | LEFT_HIP | 13 | LEFT_COLLAR |
| 2 | RIGHT_HIP | 14 | RIGHT_COLLAR |
| 3 | SPINE1 | 15 | HEAD |
| 4 | LEFT_KNEE | 16 | LEFT_SHOULDER |
| 5 | RIGHT_KNEE | 17 | RIGHT_SHOULDER |
| 6 | SPINE2 | 18 | LEFT_ELBOW |
| 7 | LEFT_ANKLE | 19 | RIGHT_ELBOW |
| 8 | RIGHT_ANKLE | 20 | LEFT_WRIST |
| 9 | SPINE3 | 21 | RIGHT_WRIST |
| 10 | LEFT_FOOT | 22 | LEFT_HAND |
| 11 | RIGHT_FOOT | 23 | RIGHT_HAND |

## How to build / refine the map

### 1. Pico golden (optional)

With Pico APK + PC Service, dump `Body.joints` or SDK `get_body_joints_pose` while T-pose / raise-left-arm. Note which index moves.

### 2. Quest raw (debug)

Log Meta `BoneId` world positions for the same poses, or publish markers (below).

### 3. rviz 查点

1. Publish each Meta joint as `visualization_msgs/Marker` (or `PointStamped`) with **text = bone name + index**.
2. Stand in a known pose (T-pose, raise left arm, kick left foot).
3. Match which Meta bone sits where Pico role `i` should be.
4. Edit `BodyJointMap.json`: set `"picoRole": i` → `"metaBone": "Body_…"` or `"FullBody_…"`.
5. Rebuild/reinstall APK (Resources load at start).

### 4. run3D

1. Open XRoboToolkit PC Service **run3D** on the same Tracking stream.
2. Select Upper or Full-body on the headset; Send on.
3. If limbs cross or misbind, swap the corresponding `picoRole` ↔ `metaBone` entries.
4. Stock run3D assumes **Pico 24 order** — Meta-native order will look wrong until the map is correct.

### 5. Iterate

- First: torso + arms (Upper).
- Then: hips / knees / ankles / feet (Full-body).
- Prefer large joints (`ArmUpper` / `ArmLower` / `HandWrist`) over finger bones.

## Dropdown

| UI | Meta API | Output |
|----|----------|--------|
| None | StopBodyTracking | no `Body` key |
| Upper | `StartBodyTracking2(UpperBody)` | Pico 24 @ 60 Hz (legs identity) |
| Full-body | `StartBodyTracking2(FullBody)` | Pico 24 @ 60 Hz |
| High Acc | `RequestBodyTrackingFidelity(High/Low)` | fidelity only |
