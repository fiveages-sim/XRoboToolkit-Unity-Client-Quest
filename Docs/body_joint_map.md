# Body joint map (Meta → Pico 24)

Quest APK maps Meta IOBT bones to **Pico `BodyTrackerRole` 0–23** before send.
PC / SDK / run3D / `get_body_joints_pose(24, 7)` consume Pico order — **no PC post-process remap**.

Edit: [`Assets/Resources/BodyJointMap.json`](../Assets/Resources/BodyJointMap.json)  
真值同源（桥调试后迁回）：`fa-py-libraries/vr_pose_publisher/configs/meta_pico_map.yaml`（`waist.active=baseline`）。

## App → add_xr_tracker（默认：bake yaml，线仍 OpenXR）

在 App 内 **临时进入 robot 系**做完 bridge 同款适配，再 **逆变换回 OpenXR wire**，PC `add_xr_tracker` 仍只换轴一次（不叠轴）：

```
名表
  → UnityLH→OpenXR→robot
  → boneOffsets / dropRoll
  → footprint H + xy_remap（只改 H 的 xy，再整架 Δxy）
  → robot_fit（armYaw + *scale + human_to_robot_offset）
  → robot→OpenXR→UnityLH → ConvertHandedness
  → PC openxr_to_robot（一次）
```

| JSON 键 | 默认 | 作用 |
|---------|------|------|
| `applyBoneOffsets` | true | 开 trackerFit 总开关（名表后 bake） |
| `footprint.xyRemap` | **rot90** | 见下 |
| `robotFit.armYawOffsetDeg` | 90 | 臂链绕 H 竖直轴 |
| `robotFit.shoulderWidthScale` | 1.2 | 肩宽 |
| `robotFit.armLengthScale` | 1.4 | 臂长 |
| `robotFit.humanToRobotOffsetXyz` | [0,0,0.2] | H 系平移（常抬高） |
| `applyFramePipeline` | **false** | true=线直接发 robot（须 PC 跳过换轴） |

### `xy_remap` 含义（易错）

<<<<<<< HEAD
- **只重映射 footprint H 的平面位置** `(x,y)`，**不改** H 朝向、不改各骨相对几何。
- 然后把同一 `Δ=(H'−H).xy` **加到整架所有关节**（相对骨段不变）。
- **禁止**对每个关节各自做 `M(p)`（绕世界原点拧骨架）。
- `rot90`：`(x,y)→(-y,x)` — 朝向已对、底盘前后/左右轴反了时用。
- 其它：`identity` / `neg_yx` / `neg_xy` / `swap_xy` / `rot_neg90`。
=======
| JSON | yaml | 当前真值 |
|------|------|----------|
| `worldAlignRpy` | `_world_align_rpy` | **App `[0,0,0]`**（B）；桥 yaml 仍可能 `[-90,90,0]`（A） |
| `entries[].rotationOffsetRpy` | joints/waist | torso/arm `[0,180,0]` |
| `handOrientRpyLeft/Right` | `hand_orient_rpy_*` | `[90,0,-90]` / `[90,0,90]` |
| `orientAlign.torso/left/rightRpy` | —（App） | **骨系右乘**零位（`R'=R·R_off`）；跳过踝/足。手臂已调：`left[90,90,0]` / `right[-90,90,0]`。躯干默认 **`[0,0,-90]`**（因槽上已有 `Ry180`，等价于曾看对的世界 `Rz(+90)`；不是 +90）。**`torsoRpy.x`（roll）在 ATM 无效**：头/腰经 `dropRoll` 会清 roll，只看 path_b 才看得到；ATM 俯仰请拧 **y/z** |
| `robotFit.armYawOffsetDeg` | `arm_yaw_offset_deg` | **`0`** |
| `robotFit.bodyLengthScale` | 同名 | 腰高：pelvis→spine3（当前约 `1.4`） |
| `robotFit.headHeightScale` | —（App） | **仅颈长** spine3→head；默认 `1`；头偏高拧低（如 `0.85`），**不动腰** |
| `robotFit.shoulder/arm scale` / offset | 同名 | `1.25/1.4`，z=`0.15` |
| `waist.applyDropRoll` | `apply_drop_roll` | `false` |
| `footprint.xyRemap` | `xy_remap` | `identity` |
| `footprint.yawOffsetDeg` | `yaw_offset_deg` | **App B：`+90`**（只左乘踝/足朝向 → PC 推 H）。桥 A 仍常为 `-90` 只拧 H。B 若 ATM **前后反**，先对调 ±90（差 180°）；看 path_b 品红 H 箭头是否与机头同向 |
| `footprint.freezeWorldRoot` | —（App） | **`true`**：body 开后稳定 `freezeLatchSec`（默认 0.4s）锁存世界根 **H₀**；回写 pelvis xy / 双足 z / 双踝 yaw，使 PC `HumanFootprintEstimator` 重估 ≈ H₀。头/手槽不改。进场须**正面朝机**（App 无机器人 TF；靠 yawOffset + 朝向） |
| `footprint.freezeLockZ` | —（App） | **`true`**：H₀.z 锁存后不变（抑足底估计上下晃） |
| `applyFramePipeline` | — | **`false`** |
>>>>>>> fce054a (修改参考点为世界根而不是Hips)

### ATM 注意

App 已 bake `*_scale` / `offset` 时，Meta 机 ATM 的 `body_*_scale` / `human_to_robot_offset` 应置 **1 / [0,0,0]**，否则双缩放。

### 仍「左右手向右转」时怎么调

1. 重装后 log：`trackerFit`，`armYaw=90`，`xyRemap=rot90`。
2. 整臂偏航：`robotFit.armYawOffsetDeg` → `90` / `-90` / `0`。
3. 底盘走位交叉：只改 `footprint.xyRemap`（勿用 yaw 硬拧）。
4. 单骨：`rotationOffsetRpy`；选点：`metaBone`。
5. **不要**再开 `applyFramePipeline`（会与 tracker 换轴叠）。

| 路径 | 头显 | PC |
|------|------|-----|
| **B Pico24→tracker（产品）** | 全身 + Send | `add_xr_tracker` 换轴一次 |
| **A Meta84→bridge（对照）** | + Meta Raw | bridge 吃 BodyMeta；勿与 B 混订 ATM |

## 怎么对拍调试（推荐 A）

```bash
# 头显：全身 + Meta Raw + Send；logcat 有 Body+BodyMeta metaLen=70|84

cd ~/fa-py-libraries
./run.sh vr-xrt-service
./run.sh vr-xrt controller          # 兼发 meta_body；勿另起 xr_body_meta_node

cd vr_pose_publisher
python3 -m vr_pose_publisher.meta_to_pico_bridge \
  --atm-core --waist-variant baseline --debug-log-sec 1.0 \
  --viz --viz-labels --viz-parts torso,arm
```

RViz：`/teleop/body_bridge/markers`（桥结果）vs 需要时再开 Pico 直通话题对照。  
改映射/轴：只热重载 `configs/meta_pico_map.yaml`，**先不要**开 App pipeline。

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
- Full mode: `Body_*` map names are remapped to `FullBody_*` automatically（数值 BoneId 0..69 不变）。

## Meta → Pico24 名表（调试锁定）

易错两点：

1. **pelvis** ← `Body_Hips`(1)，禁止 `Body_Root`(0)（play-space 原点）
2. **shoulder** ← `Body_*ArmUpper`(10/15)，`Body_*Shoulder`(8/13) 是锁骨 → collar

`spine3` 用 baseline：`Body_SpineUpper`(4)；scheme2 才是 `Body_Chest`(5)。

| i | SMPL / picoName | Meta bone | idx |
|---|-----------------|-----------|-----|
| 0 | pelvis | Body_Hips | 1 |
| 1 | left_hip | FullBody_LeftUpperLeg | 70 |
| 2 | right_hip | FullBody_RightUpperLeg | 77 |
| 3 | spine1 | Body_SpineLower | 2 |
| 4 | left_knee | FullBody_LeftLowerLeg | 71 |
| 5 | right_knee | FullBody_RightLowerLeg | 78 |
| 6 | spine2 | Body_SpineMiddle | 3 |
| 7 | left_ankle | FullBody_LeftFootAnkle | 73 |
| 8 | right_ankle | FullBody_RightFootAnkle | 80 |
| 9 | spine3 | Body_SpineUpper | 4 |
| 10 | left_foot | FullBody_LeftFootBall | 76 |
| 11 | right_foot | FullBody_RightFootBall | 83 |
| 12 | neck | Body_Neck | 6 |
| 13 | left_collar | Body_LeftShoulder | 8 |
| 14 | right_collar | Body_RightShoulder | 13 |
| 15 | head | Body_Head | 7 |
| 16 | left_shoulder | Body_LeftArmUpper | 10 |
| 17 | right_shoulder | Body_RightArmUpper | 15 |
| 18 | left_elbow | Body_LeftArmLower | 11 |
| 19 | right_elbow | Body_RightArmLower | 16 |
| 20 | left_wrist | Body_LeftHandWrist | 19 |
| 21 | right_wrist | Body_RightHandWrist | 45 |
| 22 | left_hand | Body_LeftHandPalm | 18 |
| 23 | right_hand | Body_RightHandPalm | 44 |

## How to build / refine the map

### 1. Pico golden (optional)

With Pico APK + PC Service, dump `Body.joints` or SDK `get_body_joints_pose` while T-pose / raise-left-arm. Note which index moves.

### 2. Quest raw (debug)

Log Meta `BoneId` world positions for the same poses, or publish markers (below).

### 3. rviz 查点（推荐）

Headset: **Upper or Full-body + Meta Raw 勾选 + Send**，并确认 UI 显示 `Body Pico24 + Meta 70|84`。  
Quest logcat 应周期性出现：`[TrackingData] publish Body+BodyMeta metaLen=70|84`（无则 APK 未带上 BodyMeta，需用当前工程重装）。

```bash
cd fa-py-libraries/vr_pose_publisher
# SDK（BodyMeta + 兼容旧 APK 把 Meta 写进 Body）:
#   cd dependencies/XRoboToolkit-PC-Service-Pybind && pip install -e .
python3 debug/body_rviz_node.py --labels --no-pico
```

**RViz2（看全量点 + 骨名，用 MarkerArray，不要用 PoseArray）：**
1. Fixed Frame = `world`
2. Add → **MarkerArray** → Topic = `/teleop/body_meta/markers`  
   - 青色球 = Meta 全量；开了 `--labels` 时每个点上方有 `index:BoneName`（如 `16:Body_LeftArmUpper`）
3. （对照映射）再 Add → MarkerArray → `/teleop/body_pico24/markers`（橙，Pico24 角色名）

`/teleop/body_meta/poses` 只有位姿、**没有名字**，不适合查映射。

1. 站 T-pose / 抬左臂 / 踢左脚，看橙色 Pico 点是否落在对应青色 Meta 骨上。
2. 改 `BodyJointMap.json`：`"picoRole": i` → `"metaBone": "Body_…"` / `"FullBody_…"`。
3. 重装 APK（Resources 启动时加载）。

### 4. run3D

1. Open XRoboToolkit PC Service **run3D** on the same Tracking stream.
2. Select Upper or Full-body on the headset; Send on.
3. If limbs cross or misbind, swap the corresponding `picoRole` ↔ `metaBone` entries.
4. Stock run3D assumes **Pico 24 order** — Meta-native order will look wrong until the map is correct.

### 5. Iterate

- First: torso + arms (Upper).
- Then: hips / knees / ankles / feet (Full-body).
- Prefer large joints (`ArmUpper` / `ArmLower` / `HandWrist`) over finger bones.

## Dropdown / toggles

<<<<<<< HEAD
| UI | Meta API | Output |
|----|----------|--------|
| None | StopBodyTracking | no `Body` key |
| Upper | `StartBodyTracking2(UpperBody)` | Pico 24 (default) |
| Full-body | `StartBodyTracking2(FullBody)` | Pico 24 (default) |
| High Acc | `RequestBodyTrackingFidelity(High/Low)` | fidelity only |
| **Meta Raw** | (same IOBT sample) | `Body` stays Pico **24**; also `BodyMeta` = Meta **70/84** (`source=meta_raw`) |
=======
| 现象 | 拧哪个键 |
|------|----------|
| path_b 绕 X 点头、atm_preview 几乎不动 | 拧 `orientAlign.torsoRpy` 的 **y/z**（默认 z=−90）；`.x` 被 ATM dropRoll 清掉属正常 |
| 手对、头腰不对且 torso=0 | 头腰不能照抄手臂角度；先试 torso `[0,0,-90]`（Ry180 共轭） |
| 预览位移比头显「大很多」 | App 已 `robotFit` scale；预览/ATM Meta 保持 scale=1；对拍时可暂把 json 里 scale 调 `1` |
| 前后反 | `footprint.yawOffsetDeg` ±90 |
| ATM 参考臂长 ~1e27 / spine3 天文数字 | App 已拒无 `PositionValid` 与 `|p|>10m`；pelvis/spine3 持续坏 ~1.5s 自动重启 IOBT（冷却 5s）。需重装含该逻辑的 APK；logcat `reject` / `Auto-restart IOBT` |
| 晃头显时 ATM 末端大漂、增量模式却稳 | 估身 footprint 当 H 在漂。开 `freezeWorldRoot`；logcat `FootprintFreeze latched`；晃头时 `/teleop/human_footprint_pose` 应几乎不动。进场前正面朝机 |

### 冻结 H₀ 验证

1. 重装含 freeze 的 APK；json 默认 `freezeWorldRoot=true`  
2. 开 body，正面朝机，等 ~0.4s → logcat `FootprintFreeze latched H0=...`  
3. 晃头显：`ros2 topic echo /teleop/human_footprint_pose --once` 多次，xy/yaw/z 基本不变  
4. case 30→4：臂/头不应再随晃头大幅漂；关 body 再开会重新锁存  
>>>>>>> fce054a (修改参考点为世界根而不是Hips)

### Meta Raw (temporary / calibration)

- **Off (default):** `Body` = Pico-mapped 24 — run3D / SDK `get_body_joints_pose` (always 24).
- **On:** `Body` still Pico 24 (SDK path unchanged); `BodyMeta.joints` length 70 (Upper) or 84 (Full-body).

Wire contract:
- `Body` = Pico 24 → SDK `get_body_joints_pose` / run3D
- `BodyMeta` = Meta 70/84 (compact: no `va`/`wva`) → SDK `get_body_meta_joints_pose` → RViz

**PC SDK note:** stock `PXREADevStateJson.stateJson` was only **16352** bytes. Full
Tracking with BodyMeta overflows → truncated mid-`"v"/"wva"/"i"` JSON → parse errors
spam the terminal and Meta never reaches Python. Fix: rebuild `libPXREARobotSDK.so`
with 256KiB buffer (vendored under `XRoboToolkit-PC-Service-Pybind`) + `pip install -e .`.

```bash
cd fa-py-libraries/vr_pose_publisher
python3 debug/body_rviz_node.py --labels     # Meta 70/84 + Pico24 side-by-side
python3 debug/viz_meta_body_raw.py           # matplotlib Pico24 only
```
