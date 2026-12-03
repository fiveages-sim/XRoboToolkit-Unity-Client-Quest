#!/usr/bin/env python3
"""Record full xrobotoolkit_sdk controller state (pre–fa-py / no ROS).

Talks to XRoboToolkit-PC-Service only. Stop `./run.sh vr-xrt` / other SDK
clients first — PC Service allows one Python client.

Records every controller field the SDK exposes, plus headset/meta:
  axes, clicks, trigger, grip, menu, A/B/X/Y, pose7 (xyz+quat) L/R,
  headset pose7, device_ns, input_mode, head_status, predict_time_us.

JSONL keeps nested poses; CSV flattens quat too (not axes-only).

-----------------------------------------------------------------------------
场景（单手左即可；Pico 无「无 pose 只发杆」）
-----------------------------------------------------------------------------
  Quest-1  左无有效 pose（出视野/丢跟踪），只推左杆     ← Pico 做不到
  L2       左有 pose，左手尽量静止，只推左杆
  L3       左有 pose，左手移动 + 推左杆（Pico：杆优先）
  L4       左有 pose，左手移动，杆回中（查 pose 左右是否串）

例:
  python3 debug/record_controller_axes.py --seconds 20 --tag L2_quest \\
      --poll-hz 120 --out /tmp/L2_quest.jsonl --summary /tmp/L2_quest.summary.json
  python3 debug/record_controller_axes.py --seconds 20 --tag L2_pico \\
      --poll-hz 100 --out /tmp/L2_pico.jsonl

看 summary:
  peak_abs / dominant_channel     轴是否干净
  pose_unique_ratio / freeze      pose 是否在更新
  cross_talk_pose_span_m          推左杆时 right_pose 是否跟着动
"""

from __future__ import annotations

import argparse
import csv
import json
import math
import sys
import time
from pathlib import Path
from typing import Any


def _import_sdk() -> Any:
    try:
        import xrobotoolkit_sdk as xrt
    except ImportError as exc:
        print(
            "xrobotoolkit_sdk not found. Install PC-Service pybind first "
            "(e.g. fa-py-libraries ./init.sh install-xrobotoolkit).",
            file=sys.stderr,
        )
        raise SystemExit(1) from exc
    return xrt


def _as_f64(x: Any, n: int) -> list[float]:
    try:
        import numpy as np

        arr = np.asarray(x, dtype=np.float64).reshape(-1)
        out = [float(v) for v in arr[:n]]
    except Exception:
        if isinstance(x, (list, tuple)):
            out = [float(v) for v in list(x)[:n]]
        else:
            out = [0.0] * n
    while len(out) < n:
        out.append(0.0)
    return out


def _call(xrt: Any, name: str, default: Any = None) -> Any:
    fn = getattr(xrt, name, None)
    if fn is None:
        return default
    try:
        return fn()
    except Exception:
        return default


def _sample(xrt: Any) -> dict[str, Any]:
    """Full controller + headset snapshot from SDK (pre–fa-py)."""
    pc_ns = time.time_ns()
    device_ns = int(_call(xrt, "get_time_stamp_ns", 0) or 0)
    lx = _as_f64(_call(xrt, "get_left_axis", (0.0, 0.0)), 2)
    rx = _as_f64(_call(xrt, "get_right_axis", (0.0, 0.0)), 2)
    lp = _as_f64(_call(xrt, "get_left_controller_pose", [0.0] * 7), 7)
    rp = _as_f64(_call(xrt, "get_right_controller_pose", [0.0] * 7), 7)
    hp = _as_f64(_call(xrt, "get_headset_pose", [0.0] * 7), 7)
    return {
        "pc_ns": pc_ns,
        "device_ns": device_ns,
        "predict_time_us": int(_call(xrt, "get_predict_time_us", 0) or 0),
        "input_mode": int(_call(xrt, "get_input_mode", -1) or -1),
        "head_status": int(_call(xrt, "get_head_status", -1) or -1),
        # axes
        "left_axis_x": lx[0],
        "left_axis_y": lx[1],
        "right_axis_x": rx[0],
        "right_axis_y": rx[1],
        "left_axis_click": bool(_call(xrt, "get_left_axis_click", False)),
        "right_axis_click": bool(_call(xrt, "get_right_axis_click", False)),
        # analogs
        "left_trigger": float(_call(xrt, "get_left_trigger", 0.0) or 0.0),
        "right_trigger": float(_call(xrt, "get_right_trigger", 0.0) or 0.0),
        "left_grip": float(_call(xrt, "get_left_grip", 0.0) or 0.0),
        "right_grip": float(_call(xrt, "get_right_grip", 0.0) or 0.0),
        # buttons (Touch: left X/Y, right A/B)
        "X": bool(_call(xrt, "get_X_button", False)),
        "Y": bool(_call(xrt, "get_Y_button", False)),
        "A": bool(_call(xrt, "get_A_button", False)),
        "B": bool(_call(xrt, "get_B_button", False)),
        "left_menu": bool(_call(xrt, "get_left_menu_button", False)),
        "right_menu": bool(_call(xrt, "get_right_menu_button", False)),
        # poses: x,y,z,qx,qy,qz,qw
        "left_pose": lp,
        "right_pose": rp,
        "head_pose": hp,
    }


def _dom_axis(ax: float, ay: float, eps: float = 0.08) -> str:
    if abs(ax) < eps and abs(ay) < eps:
        return "-"
    if abs(ax) >= abs(ay):
        return "X+" if ax >= 0 else "X-"
    return "Y+" if ay >= 0 else "Y-"


def _pose_key(p: list[float], ndigits: int = 5) -> tuple[float, ...]:
    return tuple(round(float(v), ndigits) for v in p[:7])


def _quat_ang_deg(a: list[float], b: list[float]) -> float:
    """Angle between two quats (pose[3:7]=qx,qy,qz,qw), degrees."""
    if len(a) < 7 or len(b) < 7:
        return 0.0
    dot = abs(a[3] * b[3] + a[4] * b[4] + a[5] * b[5] + a[6] * b[6])
    dot = min(1.0, max(0.0, dot))
    return 2.0 * math.degrees(math.acos(dot))


def _live_line(s: dict[str, Any], t_rel: float, prev: dict[str, Any] | None) -> str:
    lx, ly = s["left_axis_x"], s["left_axis_y"]
    rx, ry = s["right_axis_x"], s["right_axis_y"]
    lp, rp = s["left_pose"], s["right_pose"]
    dL = dR = 0.0
    aL = aR = 0.0
    if prev is not None:
        dL = math.sqrt(sum((lp[i] - prev["left_pose"][i]) ** 2 for i in range(3)))
        dR = math.sqrt(sum((rp[i] - prev["right_pose"][i]) ** 2 for i in range(3)))
        aL = _quat_ang_deg(lp, prev["left_pose"])
        aR = _quat_ang_deg(rp, prev["right_pose"])
    return (
        f"t={t_rel:6.2f}s  "
        f"Lax=({lx:+.3f},{ly:+.3f})[{_dom_axis(lx, ly)}]  "
        f"Rax=({rx:+.3f},{ry:+.3f})[{_dom_axis(rx, ry)}]  "
        f"Ldpos={dL*1e3:5.1f}mm Lang={aL:5.2f}°  "
        f"Rdpos={dR*1e3:5.1f}mm Rang={aR:5.2f}°  "
        f"grip L={s['left_grip']:.2f} R={s['right_grip']:.2f}"
    )


def _summarize(
    rows: list[dict[str, Any]], deadzone: float, tag: str, poll_hz: float
) -> dict[str, Any]:
    if not rows:
        return {"samples": 0, "tag": tag}

    def peak(key: str) -> float:
        return max(abs(float(r[key])) for r in rows)

    peaks = {
        "left_axis_x": peak("left_axis_x"),
        "left_axis_y": peak("left_axis_y"),
        "right_axis_x": peak("right_axis_x"),
        "right_axis_y": peak("right_axis_y"),
        "left_trigger": peak("left_trigger"),
        "right_trigger": peak("right_trigger"),
        "left_grip": peak("left_grip"),
        "right_grip": peak("right_grip"),
    }

    cross: dict[str, float] = {}

    def span_pos(pred_key: str, pose_side: str) -> float:
        pts = [r[f"{pose_side}_pose"][:3] for r in rows if abs(r[pred_key]) >= deadzone]
        if len(pts) < 2:
            return 0.0
        mins = [min(p[i] for p in pts) for i in range(3)]
        maxs = [max(p[i] for p in pts) for i in range(3)]
        return math.sqrt(sum((maxs[i] - mins[i]) ** 2 for i in range(3)))

    def span_ang(pred_key: str, pose_side: str) -> float:
        poses = [r[f"{pose_side}_pose"] for r in rows if abs(r[pred_key]) >= deadzone]
        if len(poses) < 2:
            return 0.0
        ref = poses[0]
        return max(_quat_ang_deg(ref, p) for p in poses[1:])

    for stick, pose_side in (
        ("left_axis_x", "left"),
        ("left_axis_x", "right"),
        ("left_axis_y", "left"),
        ("left_axis_y", "right"),
        ("right_axis_x", "left"),
        ("right_axis_x", "right"),
        ("right_axis_y", "left"),
        ("right_axis_y", "right"),
    ):
        cross[f"{stick}_deflect_{pose_side}_pose_span_m"] = span_pos(stick, pose_side)
        cross[f"{stick}_deflect_{pose_side}_pose_span_deg"] = span_ang(stick, pose_side)

    def hand_dom(side: str) -> str:
        xs = [abs(r[f"{side}_axis_x"]) for r in rows]
        ys = [abs(r[f"{side}_axis_y"]) for r in rows]
        mx, my = max(xs), max(ys)
        if mx < deadzone and my < deadzone:
            return "idle"
        return "axisX(left-right)" if mx >= my else "axisY(forward-back)"

    left_keys = {_pose_key(r["left_pose"]) for r in rows}
    right_keys = {_pose_key(r["right_pose"]) for r in rows}
    n = len(rows)
    pose_stats = {
        "left_unique": len(left_keys),
        "right_unique": len(right_keys),
        "left_unique_ratio": len(left_keys) / n,
        "right_unique_ratio": len(right_keys) / n,
        "left_frozen_like": len(left_keys) <= max(2, n // 50),
        "right_frozen_like": len(right_keys) <= max(2, n // 50),
    }

    # Whole-take pose motion (for L4: move hand, stick centered).
    def take_span(side: str) -> dict[str, float]:
        pts = [r[f"{side}_pose"][:3] for r in rows]
        mins = [min(p[i] for p in pts) for i in range(3)]
        maxs = [max(p[i] for p in pts) for i in range(3)]
        pos = math.sqrt(sum((maxs[i] - mins[i]) ** 2 for i in range(3)))
        ref = rows[0][f"{side}_pose"]
        ang = max(_quat_ang_deg(ref, r[f"{side}_pose"]) for r in rows)
        return {"pos_span_m": pos, "ang_span_deg": ang}

    t0 = rows[0]["pc_ns"]
    t1 = rows[-1]["pc_ns"]
    elapsed = max(1e-9, (t1 - t0) * 1e-9)
    return {
        "tag": tag,
        "samples": n,
        "elapsed_s": elapsed,
        "mean_hz": n / elapsed,
        "poll_hz_request": poll_hz,
        "deadzone": deadzone,
        "peak_abs": peaks,
        "dominant_channel": {"left": hand_dom("left"), "right": hand_dom("right")},
        "pose_update": pose_stats,
        "pose_take_span": {"left": take_span("left"), "right": take_span("right")},
        "cross_talk_pose_span": cross,
        "protocol_hint": {
            "axisX": "stick LR → ATM Y-translation or Yaw (Z+Yaw)",
            "axisY": "stick FB → ATM X-translation or Z (Z+Yaw)",
            "pc_y_negate": "fa-py xrobotoolkit_wrapper negates axisY after this SDK layer",
            "pico": "pose bound to controller; no Quest-1 (pose-less stick-only)",
        },
        "readout": [
            "Axes clean: peak on moved stick side only",
            "L2/L3 left stick: left_*_deflect_right_pose_span_* should be ~0 if right idle",
            "L4 move left hand stick-center: left pose_take_span large, right ~0",
            "pose_update.*_frozen_like true → Meta/SDK republishing stale pose",
            "CSV/JSONL include full quat — not axes-only",
        ],
    }


CSV_FIELDS = [
    "t_rel_s",
    "pc_ns",
    "device_ns",
    "predict_time_us",
    "input_mode",
    "head_status",
    "tag",
    "left_axis_x",
    "left_axis_y",
    "right_axis_x",
    "right_axis_y",
    "left_axis_click",
    "right_axis_click",
    "left_trigger",
    "right_trigger",
    "left_grip",
    "right_grip",
    "X",
    "Y",
    "A",
    "B",
    "left_menu",
    "right_menu",
    "left_px",
    "left_py",
    "left_pz",
    "left_qx",
    "left_qy",
    "left_qz",
    "left_qw",
    "right_px",
    "right_py",
    "right_pz",
    "right_qx",
    "right_qy",
    "right_qz",
    "right_qw",
    "head_px",
    "head_py",
    "head_pz",
    "head_qx",
    "head_qy",
    "head_qz",
    "head_qw",
]


def _row_for_csv(s: dict[str, Any], t0_ns: int, tag: str) -> dict[str, Any]:
    lp, rp, hp = s["left_pose"], s["right_pose"], s["head_pose"]
    return {
        "t_rel_s": (s["pc_ns"] - t0_ns) * 1e-9,
        "pc_ns": s["pc_ns"],
        "device_ns": s["device_ns"],
        "predict_time_us": s.get("predict_time_us", 0),
        "input_mode": s.get("input_mode", -1),
        "head_status": s.get("head_status", -1),
        "tag": tag,
        "left_axis_x": s["left_axis_x"],
        "left_axis_y": s["left_axis_y"],
        "right_axis_x": s["right_axis_x"],
        "right_axis_y": s["right_axis_y"],
        "left_axis_click": int(s["left_axis_click"]),
        "right_axis_click": int(s["right_axis_click"]),
        "left_trigger": s["left_trigger"],
        "right_trigger": s["right_trigger"],
        "left_grip": s["left_grip"],
        "right_grip": s["right_grip"],
        "X": int(s["X"]),
        "Y": int(s["Y"]),
        "A": int(s["A"]),
        "B": int(s["B"]),
        "left_menu": int(s.get("left_menu", False)),
        "right_menu": int(s.get("right_menu", False)),
        "left_px": lp[0],
        "left_py": lp[1],
        "left_pz": lp[2],
        "left_qx": lp[3],
        "left_qy": lp[4],
        "left_qz": lp[5],
        "left_qw": lp[6],
        "right_px": rp[0],
        "right_py": rp[1],
        "right_pz": rp[2],
        "right_qx": rp[3],
        "right_qy": rp[4],
        "right_qz": rp[5],
        "right_qw": rp[6],
        "head_px": hp[0],
        "head_py": hp[1],
        "head_pz": hp[2],
        "head_qx": hp[3],
        "head_qy": hp[4],
        "head_qz": hp[5],
        "head_qw": hp[6],
    }


def main() -> int:
    ap = argparse.ArgumentParser(
        description="Record full SDK controller state (axes+pose+buttons) pre–fa-py."
    )
    ap.add_argument("--seconds", type=float, default=30.0, help="capture length (0=until Ctrl-C)")
    ap.add_argument(
        "--poll-hz",
        type=float,
        default=120.0,
        help="SDK poll rate (Quest~120, Pico~100)",
    )
    ap.add_argument("--warmup", type=float, default=0.5, help="sleep after init")
    ap.add_argument("--out", default="", help="JSONL path")
    ap.add_argument("--csv", default="", help="optional CSV path (full quat flattened)")
    ap.add_argument("--summary", default="", help="optional summary JSON path")
    ap.add_argument("--live-hz", type=float, default=10.0, help="console print rate (0=off)")
    ap.add_argument("--deadzone", type=float, default=0.15, help="axis active threshold")
    ap.add_argument(
        "--tag",
        default="",
        help="scenario label stored in every row / summary (e.g. L2_quest, L3_pico)",
    )
    args = ap.parse_args()

    if args.poll_hz <= 0:
        print("--poll-hz must be > 0", file=sys.stderr)
        return 2

    tag = args.tag.strip() or "untagged"
    ts = time.strftime("%Y%m%d_%H%M%S")
    out_path = Path(args.out) if args.out else Path(f"/tmp/xrt_controller_{tag}_{ts}.jsonl")
    csv_path = Path(args.csv) if args.csv else None
    summary_path = Path(args.summary) if args.summary else out_path.with_suffix(".summary.json")

    xrt = _import_sdk()
    print("init xrobotoolkit_sdk (stop vr-xrt / other SDK clients first)...", flush=True)
    xrt.init()
    rows: list[dict[str, Any]] = []
    t0_ns = 0
    prev_live: dict[str, Any] | None = None
    try:
        if args.warmup > 0:
            time.sleep(args.warmup)

        dt = 1.0 / args.poll_hz
        live_dt = (1.0 / args.live_hz) if args.live_hz > 0 else None
        t_start = time.perf_counter()
        last_live = 0.0
        print(
            f"recording tag={tag!r} → {out_path}\n"
            f"  seconds={args.seconds or '∞'}  poll={args.poll_hz:.0f}Hz  "
            f"(Ctrl-C to stop)\n"
            f"  fields: axes+click+trigger+grip+menu+ABXY+pose7 L/R+head+meta",
            flush=True,
        )

        out_path.parent.mkdir(parents=True, exist_ok=True)
        with out_path.open("w", encoding="utf-8") as fh:
            while True:
                now = time.perf_counter()
                if args.seconds > 0 and (now - t_start) >= args.seconds:
                    break
                s = _sample(xrt)
                s["tag"] = tag
                if not rows:
                    t0_ns = s["pc_ns"]
                s["t_rel_s"] = (s["pc_ns"] - t0_ns) * 1e-9
                rows.append(s)
                fh.write(json.dumps(s, ensure_ascii=False) + "\n")

                if live_dt is not None and (now - last_live) >= live_dt:
                    print(_live_line(s, s["t_rel_s"], prev_live), flush=True)
                    prev_live = s
                    last_live = now

                elapsed = time.perf_counter() - now
                if elapsed < dt:
                    time.sleep(dt - elapsed)
    except KeyboardInterrupt:
        print("\nstopped by Ctrl-C", flush=True)
    finally:
        try:
            xrt.close()
        except Exception:
            pass

    summary = _summarize(rows, args.deadzone, tag, args.poll_hz)
    summary["out_jsonl"] = str(out_path)
    if csv_path is not None and rows:
        csv_path.parent.mkdir(parents=True, exist_ok=True)
        with csv_path.open("w", encoding="utf-8", newline="") as fh:
            w = csv.DictWriter(fh, fieldnames=CSV_FIELDS)
            w.writeheader()
            for r in rows:
                w.writerow(_row_for_csv(r, t0_ns, tag))
        summary["out_csv"] = str(csv_path)

    summary_path.parent.mkdir(parents=True, exist_ok=True)
    summary_path.write_text(
        json.dumps(summary, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )
    summary["out_summary"] = str(summary_path)

    print("\n======== controller full-state summary ========", flush=True)
    print(json.dumps(summary, indent=2, ensure_ascii=False), flush=True)
    print(f"\nJSONL: {out_path}", flush=True)
    if csv_path is not None:
        print(f"CSV:   {csv_path}", flush=True)
    print(f"SUM:   {summary_path}", flush=True)
    return 0 if rows else 1


if __name__ == "__main__":
    raise SystemExit(main())
