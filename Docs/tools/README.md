# Docs/tools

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
