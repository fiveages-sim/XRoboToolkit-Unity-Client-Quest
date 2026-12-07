#!/usr/bin/env python3
"""Path B 进 ATM 前可视化：订 ``/teleop/body_*_pose`` + footprint → MarkerArray.

层含义（B 产品链）::

  App bake Pico24 (OpenXR wire)
        → add_xr_tracker openxr_to_robot + HumanFootprint
        → /teleop/body_* + /teleop/human_footprint_pose   ← 本脚本画这一层
        → ATM

勿与 Path A（bridge / pico24_teleop）同时发同一套 body_*。

RViz
----
  Fixed Frame = world
  Add → MarkerArray → /teleop/path_b_pre_atm/markers
    ns body_spheres / body_axes / body_segments / body_text / footprint

启动（B 契约）::

  # 头显：全身 + Send，关 Meta Raw；APK 含 Bake；PC 仅 add_xr_tracker
  cd ~/XRoboToolkit-Unity-Client-Quest
  python3 Docs/tools/viz_path_b_pre_atm.py --core-only --labels --origin hips --log-sec 0.5

判据（终端日志 ``[path_b]``）::

  stand   Hips→Head 主轴应偏 +Z
  wrists  左腕相对骨盆 +Y、右腕 −Y（T 姿）
  H       footprint 有数据；前走时期望位移主轴 +X
"""

from __future__ import annotations

import argparse
import math
import time
from typing import Dict, List, Optional, Tuple

import numpy as np

BODY_JOINT_NAMES: Tuple[str, ...] = (
    "pelvis",
    "left_hip",
    "right_hip",
    "spine1",
    "left_knee",
    "right_knee",
    "spine2",
    "left_ankle",
    "right_ankle",
    "spine3",
    "left_foot",
    "right_foot",
    "neck",
    "left_collar",
    "right_collar",
    "head",
    "left_shoulder",
    "right_shoulder",
    "left_elbow",
    "right_elbow",
    "left_wrist",
    "right_wrist",
    "left_hand",
    "right_hand",
)

CORE_NAMES = (
    "pelvis",
    "spine3",
    "head",
    "left_shoulder",
    "right_shoulder",
    "left_wrist",
    "right_wrist",
)

SEGMENTS = (
    ("pelvis", "spine3"),
    ("spine3", "head"),
    ("spine3", "left_shoulder"),
    ("spine3", "right_shoulder"),
    ("left_shoulder", "left_elbow"),
    ("left_elbow", "left_wrist"),
    ("right_shoulder", "right_elbow"),
    ("right_elbow", "right_wrist"),
    ("left_hip", "left_knee"),
    ("left_knee", "left_ankle"),
    ("right_hip", "right_knee"),
    ("right_knee", "right_ankle"),
)


def _pose_xyz_xyzw(msg) -> Tuple[np.ndarray, np.ndarray]:
    pose = msg.pose if hasattr(msg, "pose") else msg
    p = pose.position
    o = pose.orientation
    return (
        np.array([p.x, p.y, p.z], dtype=np.float64),
        np.array([o.x, o.y, o.z, o.w], dtype=np.float64),
    )


def _quat_to_mat(q: np.ndarray) -> np.ndarray:
    x, y, z, w = q / max(float(np.linalg.norm(q)), 1e-12)
    return np.array(
        [
            [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
            [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
            [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
        ],
        dtype=np.float64,
    )


def _axis_hint(resolved: Dict[str, Tuple[np.ndarray, np.ndarray]],
               fp: Optional[Tuple[np.ndarray, np.ndarray]]) -> str:
    parts: List[str] = []
    if "pelvis" in resolved and "head" in resolved:
        up = resolved["head"][0] - resolved["pelvis"][0]
        n = float(np.linalg.norm(up)) + 1e-12
        u = up / n
        dominant = "XYZ"[int(np.argmax(np.abs(u)))]
        sign = "+" if u[np.argmax(np.abs(u))] >= 0 else "-"
        ok = u[2] > 0.5
        tip = ""
        if not ok and abs(u[1]) > 0.5:
            tip = " need-openxr_to_robot-or-Wa=0"
        elif not ok and abs(u[0]) > 0.5:
            tip = " lie-on-X(double-remap?)"
        parts.append(
            f"stand={sign}{dominant}(Δz={up[2]:+.3f})"
            f"{' OK' if ok else ' BAD'}{tip}"
        )

    if "pelvis" in resolved and "left_wrist" in resolved and "right_wrist" in resolved:
        pel = resolved["pelvis"][0]
        lw = resolved["left_wrist"][0] - pel
        rw = resolved["right_wrist"][0] - pel
        wok = lw[1] > 0.05 and rw[1] < -0.05
        parts.append(
            f"Lw_y={lw[1]:+.3f} Rw_y={rw[1]:+.3f}"
            f" Lw_x={lw[0]:+.3f} Rw_x={rw[0]:+.3f}"
            f"{' OK' if wok else ' check-T'}"
        )

    if "head" in resolved:
        R = _quat_to_mat(resolved["head"][1])
        # local +Z of head in world (nod about Y moves this in XZ)
        z_axis = R[:, 2]
        parts.append(
            f"headZ=({z_axis[0]:+.2f},{z_axis[1]:+.2f},{z_axis[2]:+.2f})"
        )

    if fp is not None:
        p, q = fp
        R = _quat_to_mat(q)
        x_axis = R[:, 0]
        yaw = math.degrees(math.atan2(R[1, 0], R[0, 0]))
        parts.append(
            f"H=({p[0]:+.2f},{p[1]:+.2f},{p[2]:+.2f}) "
            f"Hx=({x_axis[0]:+.2f},{x_axis[1]:+.2f},{x_axis[2]:+.2f}) "
            f"yaw={yaw:+.1f}°"
        )
    else:
        parts.append("H=missing")

    return " ".join(parts)


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter
    )
    ap.add_argument("--frame", default="world")
    ap.add_argument(
        "--marker-topic",
        default="/teleop/path_b_pre_atm/markers",
        help="RViz MarkerArray topic (default dedicated to Path B)",
    )
    ap.add_argument("--footprint-topic", default="/teleop/human_footprint_pose")
    ap.add_argument("--topic-prefix", default="/teleop/body_")
    ap.add_argument("--topic-suffix", default="_pose")
    ap.add_argument("--core-only", action="store_true", help="Only ATM core joints")
    ap.add_argument(
        "--origin",
        choices=("world", "hips"),
        default="hips",
        help="hips=减骨盆平移看结构；world=绝对跟踪原点",
    )
    ap.add_argument("--labels", action="store_true")
    ap.add_argument("--no-axes", action="store_true")
    ap.add_argument("--sphere", type=float, default=0.04)
    ap.add_argument("--axis-len", type=float, default=0.10)
    ap.add_argument("--hz", type=float, default=30.0)
    ap.add_argument("--log-sec", type=float, default=0.5)
    ap.add_argument("--stale-sec", type=float, default=0.5)
    args = ap.parse_args()
    show_axes = not bool(args.no_axes)
    names = list(CORE_NAMES if args.core_only else BODY_JOINT_NAMES)

    import rclpy
    from geometry_msgs.msg import Point, Pose
    from rclpy.node import Node
    from visualization_msgs.msg import Marker, MarkerArray

    rclpy.init()
    node = Node("viz_path_b_pre_atm")
    pub = node.create_publisher(MarkerArray, args.marker_topic, 10)

    latest: Dict[str, Tuple[float, np.ndarray, np.ndarray]] = {}
    fp_latest: Optional[Tuple[float, np.ndarray, np.ndarray]] = None

    def make_cb(name: str):
        def _cb(msg: Pose) -> None:
            p, q = _pose_xyz_xyzw(msg)
            latest[name] = (time.monotonic(), p, q)

        return _cb

    for name in names:
        topic = f"{args.topic_prefix}{name}{args.topic_suffix}"
        node.create_subscription(Pose, topic, make_cb(name), 10)

    def _fp_cb(msg: Pose) -> None:
        nonlocal fp_latest
        p, q = _pose_xyz_xyzw(msg)
        fp_latest = (time.monotonic(), p, q)

    if args.footprint_topic:
        node.create_subscription(Pose, args.footprint_topic, _fp_cb, 10)

    print(
        "=== Path B pre-ATM MarkerArray ===\n"
        f"Subscribe {len(names)} /teleop/body_* (+ footprint) → {args.marker_topic}\n"
        f"RViz: Fixed Frame={args.frame}; Add MarkerArray → {args.marker_topic}\n"
        "Expect: stand +Z, T-pose Lw +Y / Rw −Y, walk H +X. "
        "Use --origin hips for structure.\n"
        "Do NOT run bridge / pico24_teleop at the same time.\n",
        flush=True,
    )

    period = 1.0 / max(args.hz, 1.0)
    last_log = 0.0

    try:
        while rclpy.ok():
            rclpy.spin_once(node, timeout_sec=0.0)
            now = time.monotonic()
            stamp = node.get_clock().now().to_msg()
            markers: List[Marker] = []

            clear = Marker()
            clear.header.stamp = stamp
            clear.header.frame_id = args.frame
            clear.ns = "body_spheres"
            clear.id = 0
            clear.action = Marker.DELETEALL
            markers.append(clear)

            resolved: Dict[str, Tuple[np.ndarray, np.ndarray]] = {}
            for name in names:
                item = latest.get(name)
                if item is None or now - item[0] > args.stale_sec:
                    continue
                _, p, q = item
                resolved[name] = (p, q)

            origin = np.zeros(3, dtype=np.float64)
            if args.origin == "hips":
                if "pelvis" in resolved:
                    origin = resolved["pelvis"][0].copy()
                elif fp_latest is not None and now - fp_latest[0] <= args.stale_sec:
                    origin = fp_latest[1].copy()

            def draw_p(p: np.ndarray) -> np.ndarray:
                return p - origin

            for i, name in enumerate(names):
                if name not in resolved:
                    continue
                p_raw, q = resolved[name]
                p = draw_p(p_raw)
                m = Marker()
                m.header.stamp = stamp
                m.header.frame_id = args.frame
                m.ns = "body_spheres"
                m.id = i + 1
                m.type = Marker.SPHERE
                m.action = Marker.ADD
                m.pose.position.x, m.pose.position.y, m.pose.position.z = map(float, p)
                m.pose.orientation.w = 1.0
                m.scale.x = m.scale.y = m.scale.z = float(args.sphere)
                if "wrist" in name:
                    m.color.r, m.color.g, m.color.b, m.color.a = 1.0, 0.2, 0.2, 0.95
                elif "shoulder" in name:
                    m.color.r, m.color.g, m.color.b, m.color.a = 0.2, 0.9, 0.3, 0.95
                elif name in ("pelvis", "spine3", "head"):
                    m.color.r, m.color.g, m.color.b, m.color.a = 1.0, 0.75, 0.1, 0.95
                else:
                    m.color.r, m.color.g, m.color.b, m.color.a = 0.3, 0.6, 1.0, 0.85
                markers.append(m)

                if show_axes:
                    R = _quat_to_mat(q)
                    for ax_i, (col, rgb) in enumerate(
                        (
                            (0, (1.0, 0.15, 0.15)),
                            (1, (0.15, 1.0, 0.15)),
                            (2, (0.2, 0.4, 1.0)),
                        )
                    ):
                        am = Marker()
                        am.header.stamp = stamp
                        am.header.frame_id = args.frame
                        am.ns = "body_axes"
                        am.id = i * 3 + ax_i
                        am.type = Marker.ARROW
                        am.action = Marker.ADD
                        am.scale.x = 0.012
                        am.scale.y = 0.022
                        am.scale.z = 0.022
                        am.color.r, am.color.g, am.color.b = rgb
                        am.color.a = 0.95
                        start = Point(x=float(p[0]), y=float(p[1]), z=float(p[2]))
                        end_v = p + R[:, col] * float(args.axis_len)
                        end = Point(
                            x=float(end_v[0]), y=float(end_v[1]), z=float(end_v[2])
                        )
                        am.points = [start, end]
                        markers.append(am)

                if args.labels:
                    tm = Marker()
                    tm.header.stamp = stamp
                    tm.header.frame_id = args.frame
                    tm.ns = "body_text"
                    tm.id = i
                    tm.type = Marker.TEXT_VIEW_FACING
                    tm.action = Marker.ADD
                    tm.pose.position.x = float(p[0])
                    tm.pose.position.y = float(p[1])
                    tm.pose.position.z = float(p[2] + 0.05)
                    tm.pose.orientation.w = 1.0
                    tm.scale.z = 0.035
                    tm.color.r = tm.color.g = tm.color.b = 1.0
                    tm.color.a = 0.95
                    tm.text = f"{name}"
                    markers.append(tm)

            for si, (a, b) in enumerate(SEGMENTS):
                if a not in resolved or b not in resolved:
                    continue
                if args.core_only and (a not in CORE_NAMES or b not in CORE_NAMES):
                    continue
                lm = Marker()
                lm.header.stamp = stamp
                lm.header.frame_id = args.frame
                lm.ns = "body_segments"
                lm.id = si
                lm.type = Marker.LINE_LIST
                lm.action = Marker.ADD
                lm.scale.x = 0.008
                lm.color.r, lm.color.g, lm.color.b, lm.color.a = 0.9, 0.9, 0.9, 0.75
                pa, pb = draw_p(resolved[a][0]), draw_p(resolved[b][0])
                lm.points = [
                    Point(x=float(pa[0]), y=float(pa[1]), z=float(pa[2])),
                    Point(x=float(pb[0]), y=float(pb[1]), z=float(pb[2])),
                ]
                markers.append(lm)

            fp_draw: Optional[Tuple[np.ndarray, np.ndarray]] = None
            if fp_latest is not None and now - fp_latest[0] <= args.stale_sec:
                _, fp_raw, fq = fp_latest
                fp_draw = (fp_raw, fq)
                fp = draw_p(fp_raw)
                hm = Marker()
                hm.header.stamp = stamp
                hm.header.frame_id = args.frame
                hm.ns = "footprint"
                hm.id = 0
                hm.type = Marker.ARROW
                hm.action = Marker.ADD
                R = _quat_to_mat(fq)
                start = Point(x=float(fp[0]), y=float(fp[1]), z=float(fp[2]))
                end_v = fp + R[:, 0] * 0.30
                hm.points = [
                    start,
                    Point(x=float(end_v[0]), y=float(end_v[1]), z=float(end_v[2])),
                ]
                hm.scale.x = 0.025
                hm.scale.y = 0.05
                hm.color.r, hm.color.g, hm.color.b, hm.color.a = 1.0, 0.0, 1.0, 0.95
                markers.append(hm)

                # H RGB triad at footprint (orientation of H)
                for ax_i, (col, rgb) in enumerate(
                    (
                        (0, (1.0, 0.2, 0.8)),
                        (1, (0.8, 0.2, 1.0)),
                        (2, (0.5, 0.0, 0.8)),
                    )
                ):
                    am = Marker()
                    am.header.stamp = stamp
                    am.header.frame_id = args.frame
                    am.ns = "footprint_axes"
                    am.id = ax_i
                    am.type = Marker.ARROW
                    am.action = Marker.ADD
                    am.scale.x = 0.015
                    am.scale.y = 0.03
                    am.scale.z = 0.03
                    am.color.r, am.color.g, am.color.b = rgb
                    am.color.a = 0.9
                    end_v = fp + R[:, col] * 0.18
                    am.points = [
                        Point(x=float(fp[0]), y=float(fp[1]), z=float(fp[2])),
                        Point(x=float(end_v[0]), y=float(end_v[1]), z=float(end_v[2])),
                    ]
                    markers.append(am)

            # world triad at display origin (helps read lying-down)
            for ax_i, (axis, rgb, label) in enumerate(
                (
                    (np.array([1.0, 0.0, 0.0]), (1.0, 0.0, 0.0), "X"),
                    (np.array([0.0, 1.0, 0.0]), (0.0, 1.0, 0.0), "Y"),
                    (np.array([0.0, 0.0, 1.0]), (0.0, 0.4, 1.0), "Z"),
                )
            ):
                am = Marker()
                am.header.stamp = stamp
                am.header.frame_id = args.frame
                am.ns = "world_axes"
                am.id = ax_i
                am.type = Marker.ARROW
                am.action = Marker.ADD
                am.scale.x = 0.02
                am.scale.y = 0.035
                am.scale.z = 0.035
                am.color.r, am.color.g, am.color.b = rgb
                am.color.a = 0.7
                end_v = axis * 0.35
                am.points = [
                    Point(x=0.0, y=0.0, z=0.0),
                    Point(x=float(end_v[0]), y=float(end_v[1]), z=float(end_v[2])),
                ]
                markers.append(am)

            pub.publish(MarkerArray(markers=markers))

            if args.log_sec > 0 and now - last_log >= args.log_sec:
                last_log = now
                hint = _axis_hint(resolved, fp_draw)
                print(
                    f"[path_b] origin={args.origin} n={len(resolved)}/{len(names)} {hint}",
                    flush=True,
                )

            time.sleep(period)
    except KeyboardInterrupt:
        print("\nstopped")
    finally:
        node.destroy_node()
        if rclpy.ok():
            rclpy.shutdown()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
