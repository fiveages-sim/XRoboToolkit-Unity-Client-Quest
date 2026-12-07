#!/usr/bin/env bash
# Path B：不进 ATM 事件 30/4，预览「进 ATM 之后」的 deform/锚点几何（只画 Marker）。
#
# 依赖：fa-py-libraries/vr_pose_publisher；ROS2 + TF world→base_footprint；
#       头显 B 契约 + add_xr_tracker 已在发 /teleop/body_* + human_footprint。
#
# RViz 同时加两个 MarkerArray：
#   /teleop/path_b_pre_atm/markers  — 进 ATM 前（输入）
#   /teleop/atm_preview/markers     — 本脚本（ATM 几何 dry-run）
#
# 左右反排查（另开终端试，仍不下发控制）：
#   $0 --swap-lr
#   $0 --flip-arm-y

set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
PARAMS="${ROOT}/Docs/tools/atm_preview_path_b.yaml"
FA_PY="${FA_PY_LIBRARIES:-$HOME/fa-py-libraries}/vr_pose_publisher"
SCRIPT="${FA_PY}/debug/preview_atm_wholebody.py"

if [[ ! -f "$SCRIPT" ]]; then
  echo "missing $SCRIPT (set FA_PY_LIBRARIES=...)" >&2
  exit 1
fi

cd "$FA_PY"
exec python3 "$SCRIPT" \
  --params "$PARAMS" \
  --marker-topic /teleop/atm_preview/markers \
  --log-sec 0.5 \
  "$@"
