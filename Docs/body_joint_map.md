# Body joint map (Meta → Pico 24)

Quest APK maps Meta IOBT bones to **Pico `BodyTrackerRole` 0–23** before send.
PC / SDK / `get_body_joints_pose(24, 7)` / `add_xr_tracker` consume Pico order — **no PC Meta remap**.

真值：`fa-py-libraries/vr_pose_publisher/configs/meta_pico_map.yaml`  
App：[`Assets/Resources/BodyJointMap.json`](../Assets/Resources/BodyJointMap.json)（须与 yaml **逐项一致**）

## 两条分支对照（务必分开测）

| | **A：`feature/meta_to_pico_bridge`** | **B：`feature/add_xr_tracker`（产品）** |
|--|--|--|
| 头显 | Meta Raw + Send | 全身 + Send（**关** Meta Raw） |
| Meta→Pico24 | PC `meta_to_pico_bridge --mode wire` | App `ApplyPicoFormatAlign`（bake） |
| openxr→robot + H | `pico24_teleop_node`（读 yaml `yaw_offset=-90`） | `XRTargetNode` 原样（**不改** add_xr_tracker） |
| 调参源 | `meta_pico_map.yaml` 热重载 | 改 json → **重装 APK** |
| 勿混订 | 不要同时订 A 的 `/teleop/pico_body/*` 与 B 的 Body | 不要开 bridge |
| Body 契约 | bridge 吃 `BodyMeta` | `Body.source=pico24`，`frame=openxr`（**禁止** `pico24_meta` / `applyFramePipeline=true`） |

**迁参原则**：A 调通后，把 yaml 里 **Body 出口能表达的参数**原样写入 App json；`footprint.yaw_offset` 只影响 H——产品链若不改 fa-py，则用 App 踝/足朝向 bake 等价。**禁止改 add_xr_tracker。**

### L0 运行契约清单

- A：Meta Raw ON；`meta_to_pico_bridge --mode wire` + `pico24_teleop`；ATM Meta 机 `body_*_scale=1`、`human_to_robot_offset=[0,0,0]`。
- B：Meta Raw OFF；仅 `add_xr_tracker`；logcat 有 `trackerFit`（非 `robotFrame`）；TCP `source=pico24` / `frame=openxr`。
- A/B **勿**同时订 `/teleop/body_*`。

## App bake 流水线（= bridge wire + post）

```
名表
  → UnityLH→OpenXR
  → worldAlignRpy（左乘，**OpenXR 系**，对齐 yaml `_world_align_rpy`）
  → bone rotationOffsetRpy（右乘，**仍在 OpenXR**，对齐 rough/arm）
  → OpenXR→robot
  → xyRemap（identity 则跳过）
  → robot_fit（H=pelvis；armYaw / scale / offset 对齐 yaml）
  → handOrientL/R
  → footprint.yawOffsetDeg 踝/足朝向 bake（仅产品链；A 由 pico24_teleop 拧 H）
  → robot→OpenXR→UnityLH → ConvertHandedness
  → PC openxr_to_robot + HumanFootprint
```

**易错**

1. 先 `openxr_to_robot` 再在 robot 系右乘 `rotationOffset` **≠** bridge（局部偏置须共轭）。
2. **`worldAlignRpy=[-90,90,0]` = `openxr_to_robot` 的逆**。App bake 里临时换轴再写回 OpenXR 后，PC `add_xr_tracker` 再换轴 → **完全抵消**，`body_*` 停在 Y-up（RViz 里整架躺倒：绿轴当竖直）。用户描述「绿→蓝、蓝→红对面」= 再套一次 `openxr_to_robot`。产品 B：**App 侧 `worldAlignRpy` 必须 `[0,0,0]`**，让 PC 只换轴一次。桥 yaml 里的 `[-90,90,0]` 是 Meta Raw/wire 调试用，**不要原样抄进 App**。
3. 整架躺倒优先查 (2)，不是 Hips 名表；名表只影响相对结构。直立后再查 pelvis=`Body_Hips`。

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

ATM Meta 机：`body_*_scale=1`，`human_to_robot_offset=[0,0,0]`。

## 分层对拍（A vs B）

离线数学对拍：[`Docs/tools/compare_meta_pico_bake.py`](tools/compare_meta_pico_bake.py)。

| 层 | 比什么 | 判据 |
|----|--------|------|
| L1 OpenXR 线 | A `/teleop/pico_body` vs B `Body.joints[24]` | 相对骨盆几何接近；整架倾倒 → bake 系 |
| L2 `body_*` | viz `--core-only --origin hips` | 站立 +Z；点头绕 Y；T 姿腕 ±Y |
| L3 H | `/teleop/human_footprint_pose` | 前走 +X；转身 Δyaw 符号 |
| L4 ATM | case 30→4 | 仅 L2/L3 齐后再进 |

## B 路径怎么测（两层 Marker，勿混）

| 层 | 话题 | 含义 |
|----|------|------|
| **进 ATM 前** | `/teleop/path_b_pre_atm/markers` | `body_*` + H 原样（`add_xr_tracker` 出口） |
| **进 ATM 后（预览）** | `/teleop/atm_preview/markers` | deform + 锚到 `base_footprint`；**不下发**，**不需事件 30/4** |

`path_b_pre_atm` 和真 ATM **本来就不该长一样**（ATM 会 rebase 到机座 + `hand_to_ee` + 可选 scale）。  
输入层目测合理、ATM 左右反 → **不要改输入显示去“像 ATM”**；用预览层对拍，并查 ATM 参数叠乘 / H yaw / `hand_to_ee`。

### 1) 进 ATM 前

```bash
# 头显：全身 + Send，关 Meta Raw；PC：仅 add_xr_tracker（关 bridge）
cd ~/XRoboToolkit-Unity-Client-Quest
python3 Docs/tools/viz_path_b_pre_atm.py --core-only --labels --origin hips --log-sec 0.5
```

RViz：Fixed Frame=`world`；MarkerArray → `/teleop/path_b_pre_atm/markers`

| 日志 `[path_b]` | 期望 |
|-----------------|------|
| `stand=+Z … OK` | Hips→Head 主轴 +Z |
| `Lw_y>0 Rw_y<0 OK` | T 姿左右腕 |
| `H=… Hx≈(+1,0,0)` | 前走时 H / Hx 沿 +X |

### 2) 进 ATM 后预览（无 30/4）

需 TF `world→base_footprint`。App 已 bake `robot_fit`，预览/ATM Meta 机 **scale 必须全 1**，否则叠乘。

```bash
Docs/tools/run_path_b_atm_preview.sh
# 左右反二分（仍只画 Marker）：
Docs/tools/run_path_b_atm_preview.sh --swap-lr
Docs/tools/run_path_b_atm_preview.sh --flip-arm-y
```

RViz 再加 MarkerArray → `/teleop/atm_preview/markers`。

| 现象 | 怎么判 |
|------|--------|
| ATM **前后反**（≈180°） | H 偏航：改 `footprint.yawOffsetDeg` 符号（−90↔+90）；看 path_b 品红 H 是否与机头 +X 同向 |
| `--swap-lr` 后预览变对 | 输入左右槽/名表反了，或 H yaw≈180° 导致人系左右对调 |
| `--flip-arm-y` 后变对 | 整侧镜像（H / xy 轴向） |
| 预览对、真 ATM 仍反 | 查真 ATM 是否仍 `body_*_scale≠1`，或 `mirror_movement` |
| 仅腕朝向拧 | ATM `hand_to_ee_rpy_*`（默认 L−90 / R+90） |

1. 子模块 `feature/add_xr_tracker`；重装 APK；logcat `worldAlign=(0,0,0)` `trackerFit`  
2. 仅 `add_xr_tracker`；关 bridge  
3. 先对齐 path_b 输入层，再开 atm_preview；预览左右/朝向 OK 后再进 case 30→4  

真 Pico（非 Meta）：`export XR_HUMAN_FOOTPRINT_YAW_OFFSET_DEG=0`；ATM 可继续用原 scale。

### 在线拧参（不用每次 Build）

Unity Hub 只管理 Editor，**不能**热改头显 APK。本工程：

1. **一次**重装含 `BodyJointMapHotReload` 的 APK  
2. 改 [`Assets/Resources/BodyJointMap.json`](../Assets/Resources/BodyJointMap.json)  
3. `Docs/tools/push_body_joint_map.sh` → 写入 persistentDataPath，约 1s 热加载  

优先级：`persistentDataPath` 覆盖 → StreamingAssets → Resources。  
logcat：`[BodyJointMap] loaded from override:...` / `[BodyJointMapHotReload] reloaded`。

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

## 名表易错

1. **pelvis** ← `Body_Hips`(1)，禁止 `Body_Root`(0)  
2. **shoulder** ← `Body_*ArmUpper`；`Body_*Shoulder` 是 collar  
3. `spine3` baseline = `Body_SpineUpper`(4)
