# Docs/tools

<<<<<<< HEAD
=======
## `push_body_joint_map.sh`（Quest 热加载，免反复 Build）

Unity Hub **不能**热改 APK 内 Resources。做法：APK 内 `BodyJointMapHotReload` 轮询  
`/sdcard/Android/data/com.xrobotoolkit.client.quest/files/BodyJointMap.json`。

```bash
# 改 Assets/Resources/BodyJointMap.json 后：
Docs/tools/push_body_joint_map.sh
# logcat: [BodyJointMapHotReload] reloaded
```

首次需重装含 HotReload 的 APK；之后只 push。Editor 里也可 Play + Quest Link 直接改 json 再 `BodyJointMap.Reload()`。

拧**零位轴**（骨系右乘）：手臂用 `left/rightRpy`；头腰用 `torsoRpy`，默认 **`[0,0,-90]`**（已有骨 `Ry180` 时对应世界 `Rz+90`）。ATM 下改 `.x` 无效（dropRoll）。不要改回世界左乘。  

拧位移幅度：临时把 `robotFit.*_scale` 调到 `1` 再对拍 atm_preview（避免 App scale 视觉偏大）。  
头偏高、腰已对：只拧 `robotFit.headHeightScale`（&lt;1 降头，不动腰）；需含该字段的 APK 一次。  
晃头末端漂：`footprint.freezeWorldRoot=true`（默认开）；进场正面朝机；logcat `FootprintFreeze latched`。关 freeze 可热加载。**新字段需重装 APK 一次。**

## `viz_path_b_pre_atm.py` + `run_path_b_atm_preview.sh`

两层分开画（输入 ≠ ATM 出口）：

| 脚本 | MarkerArray | 层 |
|------|-------------|-----|
| `viz_path_b_pre_atm.py` | `/teleop/path_b_pre_atm/markers` | 进 ATM 前 `body_*` |
| `run_path_b_atm_preview.sh` | `/teleop/atm_preview/markers` | ATM deform dry-run，**无事件 30/4、不下发** |

```bash
# 头显全身+Send（关 Meta Raw）；PC 仅 add_xr_tracker
python3 Docs/tools/viz_path_b_pre_atm.py --core-only --labels --origin hips --log-sec 0.5

# 另开：需 TF world→base_footprint；参数见 atm_preview_path_b.yaml（scale=1，免与 App robot_fit 叠乘）
Docs/tools/run_path_b_atm_preview.sh
# 左右反二分：
Docs/tools/run_path_b_atm_preview.sh --swap-lr
Docs/tools/run_path_b_atm_preview.sh --flip-arm-y
```

RViz：Fixed Frame=`world`；两个 MarkerArray 都加。输入合理而 ATM 左右反时，用 `--swap-lr` / `--flip-arm-y` 定位，并确认真 ATM Meta 机 `body_*_scale=1`。

## `compare_meta_pico_bake.py`

离线对拍 Path A（bridge wire+post）与 Path B（App `ApplyPicoFormatAlign`）的 SE(3) 顺序，无需头显/ROS。

```bash
python3 Docs/tools/compare_meta_pico_bake.py
```

覆盖：L1 核心槽数值一致、L2 站立 +Z / T 姿腕 ±Y、L3 踝 yaw bake ≡ H `yaw_offset=-90`；并证明旧「先换轴再右乘 bone offset」会偏离 bridge。

>>>>>>> fce054a (修改参考点为世界根而不是Hips)
## `record_controller_axes.py`

用 `xrobotoolkit_sdk` 录 **进 fa-py 前** 的完整手柄状态（**无 ROS**）：轴、键、扳机/握把、menu、左右 pose7、头显 pose、input_mode 等。

与 fa-py 仓脚本同源：`fa-py-libraries/vr_pose_publisher/debug/record_controller_axes.py`。

### 前置

1. 停掉占用 PC Service 的进程（`vr-xrt` 等）
2. 本机开 XRoboToolkit-PC-Service
3. 头显 APK 已连上，Send 开，Tracking-Controller 开

### 场景（单手左；Pico 无「无 pose 只发杆」）

| tag 例 | 条件 |
|--------|------|
| `Q1_no_pose_stick` | **仅 Quest**：左丢跟踪/出视野，只推左杆 |
| `L2_*_still_stick` | 左有 pose，手尽量静止，只推左杆 |
| `L3_*_move_stick` | 左有 pose，手移动 + 推左杆（Pico：杆优先） |
| `L4_*_move_nostick` | 左有 pose，手移动，杆回中（查 pose 左右） |

### 例

```bash
# Quest ~120Hz
python3 Docs/tools/record_controller_axes.py --seconds 20 --tag L2_quest \
  --poll-hz 120 --out /tmp/L2_quest.jsonl --csv /tmp/L2_quest.csv \
  --summary /tmp/L2_quest.summary.json

# Pico ~100Hz
python3 Docs/tools/record_controller_axes.py --seconds 20 --tag L2_pico \
  --poll-hz 100 --out /tmp/L2_pico.jsonl --csv /tmp/L2_pico.csv \
  --summary /tmp/L2_pico.summary.json
```

### 看结果

- live：轴 + **左右 pose 位移/转角增量**（确认在录 pose）
- `*.summary.json`：`peak_abs`、`pose_update`（是否冻帧）、`cross_talk_pose_span`、`pose_take_span`
- `*.jsonl` / `*.csv`：含 **完整四元数**，不是只录轴
