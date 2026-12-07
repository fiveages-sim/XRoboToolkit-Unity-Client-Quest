#!/usr/bin/env python3
"""Offline Path A (bridge wire+post) vs Path B (App bake) SE(3) compare.

Mirrors:
  A: meta_to_pico24_openxr (world_align + bone offset in OpenXR)
     + apply_wire_bridge_post (robot_fit + hand_orient in robot → OpenXR)
  B_fixed: same order as MetaPicoBodyFramePipeline.ApplyPicoFormatAlign (post-fix)
  B_bug:   old App order (openxr→robot, then world_align + R_off in robot)

Also checks L2 axis heuristics and L3 ankle-yaw bake ≡ H yaw_offset.

Run:
  python3 Docs/tools/compare_meta_pico_bake.py
"""

from __future__ import annotations

import math
import sys
from typing import Dict, Tuple

import numpy as np

# OpenXR → robot (same as fa-py meta_pico_math / MetaPicoMath)
R_ROBOT = np.array(
    [[0.0, 0.0, -1.0], [-1.0, 0.0, 0.0], [0.0, 1.0, 0.0]], dtype=np.float64
)
R_OPENXR = R_ROBOT.T

# Path B App json: must stay 0 — [-90,90,0] == inv(openxr_to_robot) and cancels PC remap.
WORLD_ALIGN = [0.0, 0.0, 0.0]
# Bridge yaml A may still use [-90,90,0]; do not copy that into App.
BONE_OFF = [0.0, 180.0, 0.0]
HAND_L = [90.0, 0.0, -90.0]
HAND_R = [90.0, 0.0, 90.0]
FIT = {
    "body_length_scale": 1.5,
    "shoulder_width_scale": 1.25,
    "arm_length_scale": 1.4,
    "human_to_robot_offset_xyz": [0.0, 0.0, 0.15],
    "arm_yaw_offset_deg": 0.0,
}
# Path B App bake into ankles (add_xr_tracker has no yaw_offset). Front-back flip → try ±90.
YAW_OFF_DEG = 90.0

# Pico roles used below
PELVIS, SPINE3, HEAD = 0, 9, 15
L_SH, R_SH, L_WR, R_WR = 16, 17, 20, 21
L_ANK, R_ANK, L_FOOT, R_FOOT = 7, 8, 10, 11


def rpy_deg_to_mat(rpy) -> np.ndarray:
    r, p, y = np.deg2rad([float(x) for x in rpy])
    cx, sx = math.cos(r), math.sin(r)
    cy, sy = math.cos(p), math.sin(p)
    cz, sz = math.cos(y), math.sin(y)
    rx = np.array([[1, 0, 0], [0, cx, -sx], [0, sx, cx]], dtype=np.float64)
    ry = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]], dtype=np.float64)
    rz = np.array([[cz, -sz, 0], [sz, cz, 0], [0, 0, 1]], dtype=np.float64)
    return rz @ ry @ rx


def yaw_only(yaw_rad: float) -> np.ndarray:
    c, s = math.cos(yaw_rad), math.sin(yaw_rad)
    return np.array([[c, -s, 0], [s, c, 0], [0, 0, 1]], dtype=np.float64)


def yaw_of(R: np.ndarray) -> float:
    return float(math.atan2(R[1, 0], R[0, 0]))


def oxr_to_robot(p: np.ndarray, R: np.ndarray) -> Tuple[np.ndarray, np.ndarray]:
    return R_ROBOT @ p, R_ROBOT @ R @ R_OPENXR


def robot_to_oxr(p: np.ndarray, R: np.ndarray) -> Tuple[np.ndarray, np.ndarray]:
    return R_OPENXR @ p, R_OPENXR @ R @ R_ROBOT


PoseMap = Dict[int, Tuple[np.ndarray, np.ndarray]]


def synth_standing_openxr() -> PoseMap:
    """OpenXR poses that stand on +Z / T-pose ±Y *after* world_align + openxr_to_robot.

    Real Meta BodyMeta is not upright Y-up before ``_world_align_rpy``; build the
    preimage so L2 heuristics are meaningful offline.
    """
    Wa = rpy_deg_to_mat(WORLD_ALIGN)
    # p_oxr = (R_ROBOT @ Wa)^{-1} @ p_robot
    M_inv = np.linalg.inv(R_ROBOT @ Wa)

    def from_robot(p_r: np.ndarray, R_r: np.ndarray = None):
        R_r = np.eye(3) if R_r is None else R_r
        p_o = M_inv @ p_r
        R_o = M_inv @ R_r @ (R_ROBOT @ Wa)  # similarity inverse on rotations
        return p_o.astype(np.float64), R_o.astype(np.float64)

    # Robot-frame upright T-pose (X forward, Y left, Z up)
    return {
        PELVIS: from_robot(np.array([0.0, 0.0, 1.0])),
        SPINE3: from_robot(np.array([0.0, 0.0, 1.35])),
        HEAD: from_robot(np.array([0.0, 0.0, 1.65])),
        L_SH: from_robot(np.array([0.0, 0.2, 1.4])),
        R_SH: from_robot(np.array([0.0, -0.2, 1.4])),
        L_WR: from_robot(np.array([0.0, 0.55, 1.4])),
        R_WR: from_robot(np.array([0.0, -0.55, 1.4])),
        L_ANK: from_robot(np.array([0.05, 0.1, 0.1])),
        R_ANK: from_robot(np.array([0.05, -0.1, 0.1])),
        L_FOOT: from_robot(np.array([0.12, 0.1, 0.02])),
        R_FOOT: from_robot(np.array([0.12, -0.1, 0.02])),
    }


def bridge_wire_then_post(src: PoseMap) -> PoseMap:
    """Path A: world_align + bone offset in OpenXR, then fit/hands in robot → OpenXR."""
    Wa = rpy_deg_to_mat(WORLD_ALIGN)
    Roff = rpy_deg_to_mat(BONE_OFF)
    wired: PoseMap = {}
    for role, (p, R) in src.items():
        p2 = Wa @ p
        R2 = Wa @ R @ Roff
        wired[role] = (p2, R2)

    # post in robot
    robot: PoseMap = {}
    for role, (p, R) in wired.items():
        robot[role] = oxr_to_robot(p, R)

    robot = apply_robot_fit(robot)
    robot = apply_hand_orient(robot)

    out: PoseMap = {}
    for role, (p, R) in robot.items():
        out[role] = robot_to_oxr(p, R)
    return out


def app_bake_fixed(src: PoseMap) -> PoseMap:
    """Path B fixed: same SE(3) order as bridge_wire_then_post + ankle yaw bake in robot."""
    Wa = rpy_deg_to_mat(WORLD_ALIGN)
    Roff = rpy_deg_to_mat(BONE_OFF)
    robot: PoseMap = {}
    for role, (p, R) in src.items():
        p2 = Wa @ p
        R2 = Wa @ R @ Roff
        robot[role] = oxr_to_robot(p2, R2)

    robot = apply_robot_fit(robot)
    robot = apply_hand_orient(robot)
    robot = bake_ankle_yaw(robot, YAW_OFF_DEG)

    out: PoseMap = {}
    for role, (p, R) in robot.items():
        out[role] = robot_to_oxr(p, R)
    return out


def app_bake_buggy(src: PoseMap) -> PoseMap:
    """Old Path B: to robot first, then world_align + unconjugated R_off."""
    Wa = rpy_deg_to_mat(WORLD_ALIGN)
    Roff = rpy_deg_to_mat(BONE_OFF)
    robot: PoseMap = {}
    for role, (p, R) in src.items():
        pr, Rr = oxr_to_robot(p, R)
        pr = Wa @ pr
        Rr = Wa @ Rr @ Roff  # wrong: R_off after conjugation
        robot[role] = (pr, Rr)

    robot = apply_robot_fit(robot)
    robot = apply_hand_orient(robot)
    robot = bake_ankle_yaw(robot, YAW_OFF_DEG)

    out: PoseMap = {}
    for role, (p, R) in robot.items():
        out[role] = robot_to_oxr(p, R)
    return out


def apply_robot_fit(robot: PoseMap) -> PoseMap:
    if PELVIS not in robot:
        return robot
    p_pel, R_pel = robot[PELVIS]
    p_h = np.array([p_pel[0], p_pel[1], 0.0], dtype=np.float64)
    R_h = yaw_only(yaw_of(R_pel))
    R_h_inv = R_h.T
    out = dict(robot)

    s_body = FIT["body_length_scale"]
    s_sh = FIT["shoulder_width_scale"]
    s_arm = FIT["arm_length_scale"]
    off = np.asarray(FIT["human_to_robot_offset_xyz"], dtype=np.float64)

    def in_h(role: int) -> np.ndarray:
        return R_h_inv @ (out[role][0] - p_h)

    def write(role: int, p_loc: np.ndarray) -> None:
        p, R = out[role]
        out[role] = (R_h @ p_loc + p_h, R)

    if SPINE3 not in out:
        return out

    pelvis = in_h(PELVIS)
    spine3_raw = in_h(SPINE3)
    spine3 = pelvis + s_body * (spine3_raw - pelvis)
    write(PELVIS, pelvis + off)
    write(SPINE3, spine3 + off)

    if HEAD in out:
        head_raw = in_h(HEAD)
        write(HEAD, spine3 + s_body * (head_raw - spine3_raw) + off)

    for sh, wr in ((L_SH, L_WR), (R_SH, R_WR)):
        if sh not in out:
            continue
        sh_raw = in_h(sh)
        sh_p = spine3 + s_sh * (sh_raw - spine3_raw)
        write(sh, sh_p + off)
        if wr in out:
            tip_raw = in_h(wr)
            write(wr, sh_p + s_arm * (tip_raw - sh_raw) + off)
    return out


def apply_hand_orient(robot: PoseMap) -> PoseMap:
    out = dict(robot)
    for roles, rpy in (((L_WR,), HAND_L), ((R_WR,), HAND_R)):
        Rextra = rpy_deg_to_mat(rpy)
        for role in roles:
            if role not in out:
                continue
            p, R = out[role]
            out[role] = (p, R @ Rextra)
    return out


def bake_ankle_yaw(robot: PoseMap, yaw_off_deg: float) -> PoseMap:
    if abs(yaw_off_deg) < 1e-9:
        return robot
    Rz = yaw_only(math.radians(yaw_off_deg))
    out = dict(robot)
    for role in (L_ANK, R_ANK, L_FOOT, R_FOOT):
        if role not in out:
            continue
        p, R = out[role]
        out[role] = (p, Rz @ R)
    return out


def max_pose_err(a: PoseMap, b: PoseMap, roles=None) -> Tuple[float, float]:
    roles = roles or sorted(set(a) & set(b))
    dp = 0.0
    dR = 0.0
    for role in roles:
        if role not in a or role not in b:
            continue
        pa, Ra = a[role]
        pb, Rb = b[role]
        dp = max(dp, float(np.linalg.norm(pa - pb)))
        # geodesic angle
        Rrel = Ra.T @ Rb
        tr = float(np.clip((np.trace(Rrel) - 1.0) * 0.5, -1.0, 1.0))
        dR = max(dR, abs(math.degrees(math.acos(tr))))
    return dp, dR


def to_robot_map(oxr: PoseMap) -> PoseMap:
    return {k: oxr_to_robot(p, R) for k, (p, R) in oxr.items()}


def l2_checks(robot: PoseMap) -> list[str]:
    """Standing +Z / T-pose wrist ±Y heuristics after openxr_to_robot."""
    fails = []
    if PELVIS not in robot or HEAD not in robot:
        return ["missing pelvis/head"]
    up = robot[HEAD][0] - robot[PELVIS][0]
    if up[2] <= abs(up[0]) and up[2] <= abs(up[1]):
        fails.append(f"stand axis not +Z (Δ={up})")
    elif up[2] < 0.2:
        fails.append(f"stand Δz too small ({up[2]:.3f})")

    if L_WR in robot and R_WR in robot:
        # relative to pelvis
        lw = robot[L_WR][0] - robot[PELVIS][0]
        rw = robot[R_WR][0] - robot[PELVIS][0]
        if not (lw[1] > 0.05 and rw[1] < -0.05):
            fails.append(f"T-pose wrists not ±Y (L={lw}, R={rw})")
    return fails


def l3_ankle_yaw_equiv() -> list[str]:
    """H yaw from ankle +X with bake ≡ raw ankle yaw + yaw_offset."""
    fails = []
    # ankle facing +X in robot → yaw 0; bake −90 → local +X maps to −Y
    R = np.eye(3)
    yaw0 = math.atan2(R[1, 0], R[0, 0])  # ankle local +X projected
    Rz = yaw_only(math.radians(YAW_OFF_DEG))
    Rb = Rz @ R
    axis = Rb[:, 0]  # local +X after bake
    yaw_b = math.atan2(axis[1], axis[0])
    expect = yaw0 + math.radians(YAW_OFF_DEG)
    # wrap
    err = abs(math.atan2(math.sin(yaw_b - expect), math.cos(yaw_b - expect)))
    if err > 1e-6:
        fails.append(f"ankle bake yaw err {math.degrees(err):.3f} deg")
    # PC path: H yaw = ankle_yaw + offset without touching body
    h_a = yaw0 + math.radians(YAW_OFF_DEG)
    h_b = yaw_b  # baked, PC offset 0
    err_h = abs(math.atan2(math.sin(h_a - h_b), math.cos(h_a - h_b)))
    if err_h > 1e-6:
        fails.append(f"H yaw A vs B err {math.degrees(err_h):.3f} deg")
    return fails


def main() -> int:
    src = synth_standing_openxr()
    a = bridge_wire_then_post(src)
    b_fix = app_bake_fixed(src)
    b_bug = app_bake_buggy(src)

    # L1: OpenXR wire — exclude ankles (A has no ankle bake; B_fixed does)
    core = [PELVIS, SPINE3, HEAD, L_SH, R_SH, L_WR, R_WR]
    dp_fix, dR_fix = max_pose_err(a, b_fix, core)
    dp_bug, dR_bug = max_pose_err(a, b_bug, core)

    print("=== L1 OpenXR Pico24 (core slots, no ankle bake on A) ===")
    print(f"A vs B_fixed: max |Δp|={dp_fix:.3e} m, max ∠={dR_fix:.3e} deg")
    print(f"A vs B_bug:   max |Δp|={dp_bug:.3e} m, max ∠={dR_bug:.3e} deg")

    ok = True
    if dp_fix > 1e-9 or dR_fix > 1e-6:
        print("FAIL: fixed bake should match bridge on core slots")
        ok = False
    else:
        print("PASS: fixed bake matches bridge wire+post on core")

    if dR_bug < 1.0 and dp_bug < 1e-6:
        print("WARN: buggy path unexpectedly close to A (synth may be too symmetric)")
    else:
        print(f"PASS: buggy path diverges (ΔR≈{dR_bug:.1f} deg) — confirms old bug")

    print("\n=== L2 body_* heuristics (after openxr_to_robot) ===")
    a_r = to_robot_map(a)
    b_r = to_robot_map(b_fix)
    for name, m in (("A", a_r), ("B_fixed", b_r)):
        fails = l2_checks(m)
        if fails:
            print(f"FAIL {name}: {fails}")
            ok = False
        else:
            print(f"PASS {name}: stand +Z, wrists ±Y")

    print("\n=== L3 footprint yaw bake equivalence ===")
    fails = l3_ankle_yaw_equiv()
    if fails:
        print(f"FAIL: {fails}")
        ok = False
    else:
        print(f"PASS: ankle Rz bake ≡ PC H yaw_offset={YAW_OFF_DEG:g}")

    print("\n=== note ===")
    Wa_bridge = rpy_deg_to_mat([-90.0, 90.0, 0.0])
    print(
        "bridge Wa[-90,90,0] == inv(openxr_to_robot)?",
        np.allclose(Wa_bridge, R_ROBOT.T),
    )
    print("App WORLD_ALIGN should be 0 so PC remap is not cancelled.")

    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
