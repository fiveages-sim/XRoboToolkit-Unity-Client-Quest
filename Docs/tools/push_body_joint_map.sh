#!/usr/bin/env bash
# Push BodyJointMap.json to Quest for hot-reload (no APK rebuild).
# Requires BodyJointMapHotReload in the running APK (one-time rebuild).
#
# Usage:
#   Docs/tools/push_body_joint_map.sh
#   Docs/tools/push_body_joint_map.sh /path/to/BodyJointMap.json
#
# Package: com.xrobotoolkit.client.quest

set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SRC="${1:-$ROOT/Assets/Resources/BodyJointMap.json}"
PKG="${ANDROID_PACKAGE:-com.xrobotoolkit.client.quest}"
# App persistentDataPath on Quest
DEST_DIR="/sdcard/Android/data/${PKG}/files"
DEST="${DEST_DIR}/BodyJointMap.json"

if [[ ! -f "$SRC" ]]; then
  echo "missing $SRC" >&2
  exit 1
fi

adb shell mkdir -p "$DEST_DIR"
adb push "$SRC" "$DEST"
echo "pushed → $DEST"
echo "App polls ~1s; logcat should show: [BodyJointMapHotReload] reloaded"
echo "  adb logcat -s Unity:V | grep BodyJointMap"
