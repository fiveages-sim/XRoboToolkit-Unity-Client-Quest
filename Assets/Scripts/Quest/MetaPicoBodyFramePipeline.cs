using UnityEngine;

/// <summary>
/// Meta→Pico24 bake for add_xr_tracker: robot-space fit then back to OpenXR wire.
/// </summary>
public static class MetaPicoBodyFramePipeline
{
    private static readonly int[] ArmYawRoles =
    {
        13, 14, // collar
        16, 17, // shoulder
        18, 19, // elbow
        20, 21, // wrist
        22, 23  // hand
    };

    private static readonly Vector3 LeftShoulderGate = new Vector3(0f, 0.18f, 0.05f);
    private static readonly Vector3 RightShoulderGate = new Vector3(0f, -0.18f, 0.05f);
    private static readonly Vector3 LeftWristGate = new Vector3(0.28f, 0.20f, -0.12f);
    private static readonly Vector3 RightWristGate = new Vector3(0.28f, -0.20f, -0.12f);
    private static readonly Vector3 HeadGate = new Vector3(0.02f, 0f, 0.22f);

    private struct FpFilter
    {
        public bool Primed;
        public Vector2 Xy;
        public float Z;
    }

    private static FpFilter _fpFilter;

    private static bool _fpFreezeLatched;
    private static Vector3 _h0Pos;
    private static float _h0Yaw;
    private static float _fpFreezeGoodSince = -1f;

    public static void ResetFootprintFilter()
    {
        _fpFilter = default;
    }

    /// <summary>Clear latched world-root H0 (body tracking stop / IOBT restart).</summary>
    public static void ResetFootprintFreeze()
    {
        if (_fpFreezeLatched)
        {
            Debug.Log("[QuestBodyTracking] FootprintFreeze cleared");
        }

        _fpFreezeLatched = false;
        _h0Pos = Vector3.zero;
        _h0Yaw = 0f;
        _fpFreezeGoodSince = -1f;
    }

    public static bool FootprintFreezeLatched => _fpFreezeLatched;

    /// <summary>
    /// Tracker-safe bake of bridge yaml (keeps OpenXR wire for add_xr_tracker):
    /// UnityLH → OpenXR → <b>robot</b> → offsets → dropRoll → footprint +
    /// <c>xy_remap</c> (H only, then whole-skeleton Δxy) → <c>robot_fit</c> →
    /// robot → OpenXR → UnityLH.
    /// PC still does one <c>openxr_to_robot</c>.
    /// </summary>
    public static bool ApplyPicoFormatAlign(Pose[] poses, bool[] valid)
    {
        BodyJointMap.EnsureLoaded();
        string remap = (BodyJointMap.FootprintXyRemap ?? "identity").Trim().ToLowerInvariant();
        bool wantXyRemap = remap.Length > 0 && remap != "identity" && remap != "none";
<<<<<<< HEAD
        if (!BodyJointMap.ApplyBoneOffsets && !BodyJointMap.RobotFitEnable && !wantXyRemap)
=======
        bool freezeRoot = BodyJointMap.FootprintFreezeWorldRoot;
        if (!BodyJointMap.ApplyBoneOffsets && !BodyJointMap.RobotFitEnable &&
            !wantXyRemap && !BodyJointMap.HasWorldAlign && !BodyJointMap.HasHandOrient &&
            !BodyJointMap.HasOrientAlign && !BodyJointMap.HasFootprintYawOffset &&
            !freezeRoot)
>>>>>>> fce054a (修改参考点为世界根而不是Hips)
        {
            return false;
        }

<<<<<<< HEAD
        // 1) Into robot frame (same as bridge after MetaBodyRosPublisher).
=======
        if (!freezeRoot && _fpFreezeLatched)
        {
            ResetFootprintFreeze();
        }

        // 1) Bridge wire order (must stay in OpenXR until bone offsets done):
        //    UnityLH→OpenXR → world_align left-multiply → bone-local right-multiply
        //    → OpenXR→robot. Applying R_off after openxr_to_robot is NOT equivalent
        //    (local offset must be conjugated); that was the Path B frame bug.
        Quaternion worldAlign = BodyJointMap.HasWorldAlign
            ? MetaPicoMath.RpyDegToQuat(BodyJointMap.WorldAlignRpy)
            : Quaternion.identity;
>>>>>>> fce054a (修改参考点为世界根而不是Hips)
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            if (!RoleValid(valid, i))
            {
                continue;
            }

            Pose robot = MetaPicoMath.OpenXrToRobot(MetaPicoMath.UnityLhToOpenXr(poses[i]));
            var entry = BodyJointMap.Entries[i];
            if (BodyJointMap.ApplyBoneOffsets)
            {
                if (entry.PositionOffset.sqrMagnitude > 0f)
                {
                    robot.position += entry.PositionOffset;
                }

                if (entry.RotationOffset != Quaternion.identity)
                {
                    robot.rotation = MetaPicoMath.ApplyRotationOffset(
                        robot.rotation, entry.RotationOffset);
                }
            }

            poses[i] = robot;
        }

        FillAtmCoreFallbacks(poses, valid);

        if (BodyJointMap.WaistApplyDropRoll)
        {
            DropWaistRoll(poses, valid, 0);
            DropWaistRoll(poses, valid, 9);
        }

        // 2) Footprint H in robot frame; xy_remap only moves H xy, then same Δ on all bones.
        //    Meaning (fa-py): fix chassis plane when yaw is already OK but forward/left swapped.
        //    rot90: (x,y)=(-y,x). NEVER apply remap per-bone about world origin.
        Vector3 hPos = RoleValid(valid, 0) ? poses[0].position : Vector3.zero;
        float hYaw = RoleValid(valid, 0) ? MetaPicoMath.YawOf(poses[0].rotation) : 0f;
        if (TrySynthesizeFootprint(poses, valid, out var fpPos, out var fpYaw, out _))
        {
            Vector3 raw = fpPos;
            Vector3 remapped = MetaPicoMath.RemapXy(raw, BodyJointMap.FootprintXyRemap);
            float dx = remapped.x - raw.x;
            float dy = remapped.y - raw.y;
            if (Mathf.Abs(dx) > 1e-9f || Mathf.Abs(dy) > 1e-9f)
            {
                TranslateXy(poses, valid, dx, dy);
            }

            hPos = remapped;
            hYaw = fpYaw;
        }

<<<<<<< HEAD
        // 3) robot_fit in H frame (arm_yaw + segment scales + human_to_robot_offset).
        if (BodyJointMap.RobotFitEnable)
        {
            ApplyRobotFit(poses, valid, hPos, hYaw);
        }

=======
        // 3) robot_fit about latched H0 when freeze is active; else pelvis (bridge).
        if (BodyJointMap.RobotFitEnable && RoleValid(valid, 0))
        {
            if (freezeRoot && _fpFreezeLatched)
            {
                ApplyRobotFit(
                    poses, valid,
                    new Vector3(_h0Pos.x, _h0Pos.y, 0f),
                    _h0Yaw);
            }
            else
            {
                Vector3 pel = poses[0].position;
                Vector3 hPos = new Vector3(pel.x, pel.y, 0f);
                float hYaw = MetaPicoMath.YawOf(poses[0].rotation);
                ApplyRobotFit(poses, valid, hPos, hYaw);
            }
        }

        // 3b) Per-hand local orient (bridge hand_orient_rpy_*), after fit.
        if (BodyJointMap.HasHandOrient)
        {
            ApplyHandOrientLocal(poses, valid);
        }

        // 3c) Bone-local zero-pose orient (right-multiply). xyz unchanged.
        //     Preserves world angular rates (turning); only relabels local axes
        //     for ATM dropRoll. Never world left-multiply (that breaks yaw follow).
        //     Skips ankles/feet so footprint H unchanged.
        if (BodyJointMap.HasOrientAlign)
        {
            ApplyOrientAlignLocal(poses, valid);
        }

        // 3d) Freeze world-root H0 (write back pelvis/feet/ankles for PC estimator),
        //     or bake yaw_offset into ankles when freeze is off.
        if (freezeRoot)
        {
            ApplyFootprintWorldRootFreeze(poses, valid);
        }
        else if (BodyJointMap.HasFootprintYawOffset)
        {
            BakeFootprintYawOffsetIntoAnkleOrients(poses, valid, BodyJointMap.FootprintYawOffsetDeg);
        }

>>>>>>> fce054a (修改参考点为世界根而不是Hips)
        // 4) Back to Unity LH so TrackingData.ConvertHandedness → OpenXR wire again.
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            if (!RoleValid(valid, i))
            {
                continue;
            }

            poses[i] = MetaPicoMath.OpenXrToUnityLh(MetaPicoMath.RobotToOpenXr(poses[i]));
        }

        return true;
    }

<<<<<<< HEAD
=======
    private static void ApplyHandOrientLocal(Pose[] poses, bool[] valid)
    {
        ApplyHandSide(poses, valid, 20, 22, BodyJointMap.HandOrientRpyLeft);
        ApplyHandSide(poses, valid, 21, 23, BodyJointMap.HandOrientRpyRight);
    }

    /// <summary>
    /// Bone-local right-multiply RPY (zero-pose axis relabel only):
    /// <c>R' = R · R_off</c>. World yaw/nod rates stay on the same axes;
    /// unlike world left-multiply <c>R_off·R</c> which remaps ω and breaks turning.
    /// Torso / left / right chains; never ankles/feet (H independent).
    /// </summary>
    private static void ApplyOrientAlignLocal(Pose[] poses, bool[] valid)
    {
        // pelvis, spine1, spine2, spine3, neck, head
        ApplyOrientRolesLocal(
            poses, valid, BodyJointMap.OrientAlignTorsoRpy,
            0, 3, 6, 9, 12, 15);
        // left collar/shoulder/elbow/wrist/hand
        ApplyOrientRolesLocal(
            poses, valid, BodyJointMap.OrientAlignLeftRpy,
            13, 16, 18, 20, 22);
        // right collar/shoulder/elbow/wrist/hand
        ApplyOrientRolesLocal(
            poses, valid, BodyJointMap.OrientAlignRightRpy,
            14, 17, 19, 21, 23);
    }

    private static void ApplyOrientRolesLocal(
        Pose[] poses, bool[] valid, Vector3 rpyDeg, params int[] roles)
    {
        if (rpyDeg.sqrMagnitude < 1e-8f)
        {
            return;
        }

        Quaternion Roff = MetaPicoMath.RpyDegToQuat(rpyDeg);
        foreach (int role in roles)
        {
            if (!RoleValid(valid, role))
            {
                continue;
            }

            var p = poses[role];
            p.rotation = MetaPicoMath.ApplyRotationOffset(p.rotation, Roff);
            poses[role] = p;
        }
    }

    /// <summary>
    /// Encode bridge H-only <c>yaw_offset_deg</c> into Body so unmodified
    /// <c>add_xr_tracker</c> footprint matches. Does not move positions or torso/arms.
    /// </summary>
    private static void BakeFootprintYawOffsetIntoAnkleOrients(
        Pose[] poses, bool[] valid, float yawOffsetDeg)
    {
        if (Mathf.Abs(yawOffsetDeg) < 1e-6f)
        {
            return;
        }

        Quaternion Rz = MetaPicoMath.YawOnly(yawOffsetDeg * Mathf.Deg2Rad);
        // left_ankle=7, right_ankle=8, left_foot=10, right_foot=11
        foreach (int role in new[] { 7, 8, 10, 11 })
        {
            if (!RoleValid(valid, role))
            {
                continue;
            }

            var p = poses[role];
            p.rotation = Rz * p.rotation;
            poses[role] = p;
        }
    }

    /// <summary>
    /// Latch H0 after settle; write pelvis xy / feet z / ankle yaw so PC
    /// <c>HumanFootprintEstimator</c> reconstructs the same root. Head/hands untouched.
    /// </summary>
    private static void ApplyFootprintWorldRootFreeze(Pose[] poses, bool[] valid)
    {
        bool driversOk = FootprintDriversReady(valid);
        if (!_fpFreezeLatched)
        {
            // Bake offset into live ankles before sampling H (same as non-freeze path).
            if (BodyJointMap.HasFootprintYawOffset)
            {
                BakeFootprintYawOffsetIntoAnkleOrients(
                    poses, valid, BodyJointMap.FootprintYawOffsetDeg);
            }

            if (!driversOk)
            {
                _fpFreezeGoodSince = -1f;
                return;
            }

            Vector3 pos;
            float yaw;
            bool gotH =
                TryFootprintVariant(
                    poses, valid, BodyJointMap.FootprintActive, out pos, out yaw) ||
                TryFootprintVariant(
                    poses, valid, BodyJointMap.FootprintFallback, out pos, out yaw);
            if (!gotH)
            {
                _fpFreezeGoodSince = -1f;
                return;
            }

            // Variant yaw already matches baked ankles; do not add yawOffset again.
            UpdateFootprintFreezeLatch(pos, yaw, true);
            if (!_fpFreezeLatched)
            {
                return;
            }
        }

        WriteBackFootprintDrivers(poses, valid, _h0Pos, _h0Yaw);
    }

    private static void UpdateFootprintFreezeLatch(Vector3 pos, float yawRad, bool driversOk)
    {
        if (_fpFreezeLatched)
        {
            return;
        }

        if (!driversOk)
        {
            _fpFreezeGoodSince = -1f;
            return;
        }

        float now = Time.unscaledTime;
        if (_fpFreezeGoodSince < 0f)
        {
            _fpFreezeGoodSince = now;
            return;
        }

        float need = Mathf.Max(0.05f, BodyJointMap.FootprintFreezeLatchSec);
        if (now - _fpFreezeGoodSince < need)
        {
            return;
        }

        _h0Pos = pos;
        _h0Yaw = yawRad;
        _fpFreezeLatched = true;
        _fpFreezeGoodSince = -1f;
        Debug.Log(
            "[QuestBodyTracking] FootprintFreeze latched H0 xy=(" +
            _h0Pos.x.ToString("F3") + "," + _h0Pos.y.ToString("F3") +
            ") z=" + _h0Pos.z.ToString("F3") +
            " yawDeg=" + (_h0Yaw * Mathf.Rad2Deg).ToString("F1") +
            " lockZ=" + BodyJointMap.FootprintFreezeLockZ);
    }

    private static bool FootprintDriversReady(bool[] valid)
    {
        // PC estimator needs pelvis + both ankles + both feet.
        return RoleValid(valid, 0) &&
               RoleValid(valid, 7) && RoleValid(valid, 8) &&
               RoleValid(valid, 10) && RoleValid(valid, 11);
    }

    /// <summary>
    /// Force footprint-driving bones to realize H0 for PC re-estimation.
    /// Does not modify head/hand/torso slots.
    /// </summary>
    private static void WriteBackFootprintDrivers(
        Pose[] poses, bool[] valid, Vector3 h0Pos, float h0YawRad)
    {
        Quaternion yawOnly = MetaPicoMath.YawOnly(h0YawRad);

        if (RoleValid(valid, 0))
        {
            var p = poses[0];
            p.position = new Vector3(h0Pos.x, h0Pos.y, p.position.z);
            poses[0] = p;
        }

        float z = h0Pos.z;
        if (!BodyJointMap.FootprintFreezeLockZ)
        {
            // Keep live ground z from feet when lockZ is off.
            if (RoleValid(valid, 10) && RoleValid(valid, 11))
            {
                z = Mathf.Min(poses[10].position.z, poses[11].position.z);
            }
        }

        foreach (int role in new[] { 10, 11 })
        {
            if (!RoleValid(valid, role))
            {
                continue;
            }

            var p = poses[role];
            p.position = new Vector3(p.position.x, p.position.y, z);
            p.rotation = yawOnly;
            poses[role] = p;
        }

        foreach (int role in new[] { 7, 8 })
        {
            if (!RoleValid(valid, role))
            {
                continue;
            }

            var p = poses[role];
            p.rotation = yawOnly;
            poses[role] = p;
        }
    }

    private static void ApplyHandSide(
        Pose[] poses, bool[] valid, int wrist, int hand, Vector3 rpyDeg)
    {
        if (rpyDeg.sqrMagnitude < 1e-8f)
        {
            return;
        }

        Quaternion Rextra = MetaPicoMath.RpyDegToQuat(rpyDeg);
        foreach (int role in new[] { wrist, hand })
        {
            if (!RoleValid(valid, role))
            {
                continue;
            }

            var p = poses[role];
            p.rotation = MetaPicoMath.ApplyRotationOffset(p.rotation, Rextra);
            poses[role] = p;
        }
    }

    /// <summary>
    /// In-place: Unity LH world Pico24 → robot-frame Pico24 (+ optional footprint).
    /// </summary>
    public static bool Apply(
        Pose[] poses,
        bool[] valid,
        out Pose footprint,
        out bool footprintValid,
        out string footprintVariant)
    {
        footprint = Pose.identity;
        footprintValid = false;
        footprintVariant = null;

        BodyJointMap.EnsureLoaded();
        if (!BodyJointMap.ApplyFramePipeline)
        {
            return false;
        }

        var entries = BodyJointMap.Entries;
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            if (valid == null || i >= valid.Length || !valid[i])
            {
                continue;
            }

            Pose openXr = MetaPicoMath.UnityLhToOpenXr(poses[i]);
            Pose robot = MetaPicoMath.OpenXrToRobot(openXr);

            var entry = entries[i];
            if (entry.PositionOffset.sqrMagnitude > 0f)
            {
                robot.position += entry.PositionOffset;
            }

            if (entry.RotationOffset != Quaternion.identity)
            {
                robot.rotation = MetaPicoMath.ApplyRotationOffset(
                    robot.rotation, entry.RotationOffset);
            }

            poses[i] = robot;
        }

        FillAtmCoreFallbacks(poses, valid);

        if (BodyJointMap.WaistApplyDropRoll)
        {
            DropWaistRoll(poses, valid, 0);  // pelvis
            DropWaistRoll(poses, valid, 9);  // spine3
        }

        if (!BodyJointMap.FootprintFreezeWorldRoot && _fpFreezeLatched)
        {
            ResetFootprintFreeze();
        }

        if (TrySynthesizeFootprint(poses, valid, out var fpPos, out var fpYaw, out footprintVariant))
        {
            Vector3 raw = fpPos;
            Vector3 remapped = MetaPicoMath.RemapXy(raw, BodyJointMap.FootprintXyRemap);
            float dx = remapped.x - raw.x;
            float dy = remapped.y - raw.y;
            if (Mathf.Abs(dx) > 1e-9f || Mathf.Abs(dy) > 1e-9f)
            {
                TranslateXy(poses, valid, dx, dy);
            }

            if (BodyJointMap.FootprintFreezeWorldRoot)
            {
                // Synth already applied yawOffset into fpYaw; use that for latch sample.
                UpdateFootprintFreezeLatch(remapped, fpYaw, FootprintDriversReady(valid));
                if (_fpFreezeLatched)
                {
                    remapped = _h0Pos;
                    fpYaw = _h0Yaw;
                    WriteBackFootprintDrivers(poses, valid, _h0Pos, _h0Yaw);
                }
            }

            footprint = new Pose(remapped, MetaPicoMath.YawOnly(fpYaw));
            footprintValid = true;

            ApplyRobotFit(poses, valid, remapped, fpYaw);
        }
        else if (BodyJointMap.RobotFitEnable)
        {
            // No footprint: still arm_yaw about pelvis yaw if available.
            if (valid != null && valid.Length > 0 && valid[0])
            {
                float yaw = MetaPicoMath.YawOf(poses[0].rotation);
                ApplyRobotFit(poses, valid, poses[0].position, yaw);
            }
        }

        return true;
    }

>>>>>>> fce054a (修改参考点为世界根而不是Hips)
    private static void DropWaistRoll(Pose[] poses, bool[] valid, int role)
    {
        if (valid == null || role >= valid.Length || !valid[role])
        {
            return;
        }

        var p = poses[role];
        p.rotation = MetaPicoMath.DropRoll(p.rotation);
        poses[role] = p;
    }

    private static void FillAtmCoreFallbacks(Pose[] poses, bool[] valid)
    {
        // Anchor: spine3 else pelvis — yaw-only frame for left/right offsets.
        int anchor = -1;
        if (valid != null && valid.Length > 9 && valid[9])
        {
            anchor = 9;
        }
        else if (valid != null && valid.Length > 0 && valid[0])
        {
            anchor = 0;
        }

        if (anchor < 0)
        {
            return;
        }

        Pose a = poses[anchor];
        float yaw = MetaPicoMath.YawOf(a.rotation);
        Quaternion Ryaw = MetaPicoMath.YawOnly(yaw);

        TryFillGate(poses, valid, 15, a.position + Ryaw * HeadGate, Ryaw);           // head
        TryFillGate(poses, valid, 16, a.position + Ryaw * LeftShoulderGate, Ryaw);  // L sh
        TryFillGate(poses, valid, 17, a.position + Ryaw * RightShoulderGate, Ryaw); // R sh
        TryFillGate(poses, valid, 20, a.position + Ryaw * LeftWristGate, Ryaw);     // L wr
        TryFillGate(poses, valid, 21, a.position + Ryaw * RightWristGate, Ryaw);    // R wr
    }

    private static void TryFillGate(
        Pose[] poses, bool[] valid, int role, Vector3 pos, Quaternion rot)
    {
        if (valid == null || role >= valid.Length || valid[role])
        {
            return;
        }

        poses[role] = new Pose(pos, rot);
        valid[role] = true;
    }

    private static bool TrySynthesizeFootprint(
        Pose[] poses,
        bool[] valid,
        out Vector3 position,
        out float yaw,
        out string variant)
    {
        position = Vector3.zero;
        yaw = 0f;
        variant = BodyJointMap.FootprintActive;

        string active = BodyJointMap.FootprintActive;
        if (TryFootprintVariant(poses, valid, active, out position, out yaw))
        {
            variant = active;
        }
        else if (TryFootprintVariant(poses, valid, BodyJointMap.FootprintFallback, out position, out yaw))
        {
            variant = BodyJointMap.FootprintFallback;
        }
        else
        {
            return false;
        }

        yaw += BodyJointMap.FootprintYawOffsetDeg * Mathf.Deg2Rad;

        // Low-pass xy/z (not yaw), same as fa-py synthesize_footprint.
        float alpha = Mathf.Clamp01(BodyJointMap.FootprintFilterAlpha);
        if (!_fpFilter.Primed)
        {
            _fpFilter.Xy = new Vector2(position.x, position.y);
            _fpFilter.Z = position.z;
            _fpFilter.Primed = true;
        }
        else
        {
            _fpFilter.Xy += alpha * (new Vector2(position.x, position.y) - _fpFilter.Xy);
            _fpFilter.Z += alpha * (position.z - _fpFilter.Z);
        }

        position = new Vector3(_fpFilter.Xy.x, _fpFilter.Xy.y, _fpFilter.Z);
        Vector3 off = BodyJointMap.FootprintOffsetXyz;
        if (off.sqrMagnitude > 0f)
        {
            position += MetaPicoMath.YawOnly(yaw) * off;
        }

        return true;
    }

    private static bool TryFootprintVariant(
        Pose[] poses, bool[] valid, string variant, out Vector3 position, out float yaw)
    {
        position = Vector3.zero;
        yaw = 0f;
        variant = (variant ?? "hips").Trim().ToLowerInvariant();
        if (variant == "from_ankles")
        {
            variant = "full";
        }

        if (variant == "from_hips")
        {
            variant = "hips";
        }

        if (!RoleValid(valid, 0))
        {
            return false;
        }

        Vector3 pelvis = poses[0].position;

        if (variant == "full")
        {
            if (!RoleValid(valid, 7) || !RoleValid(valid, 8) ||
                !RoleValid(valid, 10) || !RoleValid(valid, 11))
            {
                return false;
            }

            float z = Mathf.Min(poses[10].position.z, poses[11].position.z);
            if (!TryAnkleYaw(poses, valid, out yaw))
            {
                return false;
            }

            position = new Vector3(pelvis.x, pelvis.y, z);
            return true;
        }

        // hips
        position = new Vector3(pelvis.x, pelvis.y, 0f);
        if (RoleValid(valid, 9))
        {
            yaw = MetaPicoMath.YawOf(poses[9].rotation);
        }
        else
        {
            yaw = MetaPicoMath.YawOf(poses[0].rotation);
        }

        return true;
    }

    private static bool TryAnkleYaw(Pose[] poses, bool[] valid, out float yaw)
    {
        yaw = 0f;
        Vector2 sum = Vector2.zero;
        int n = 0;
        foreach (int role in new[] { 7, 8 })
        {
            if (!RoleValid(valid, role))
            {
                continue;
            }

            // Local +X of ankle, projected to ground (xy).
            Matrix4x4 m = Matrix4x4.Rotate(poses[role].rotation);
            var axis = new Vector2(m.m00, m.m10);
            float norm = axis.magnitude;
            if (norm < 1e-6f)
            {
                continue;
            }

            sum += axis / norm;
            n++;
        }

        if (n == 0 || sum.sqrMagnitude < 1e-12f)
        {
            return false;
        }

        yaw = Mathf.Atan2(sum.y, sum.x);
        return true;
    }

    private static void TranslateXy(Pose[] poses, bool[] valid, float dx, float dy)
    {
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            if (!RoleValid(valid, i))
            {
                continue;
            }

            var p = poses[i];
            p.position.x += dx;
            p.position.y += dy;
            poses[i] = p;
        }
    }

    private static void ApplyRobotFit(Pose[] poses, bool[] valid, Vector3 pH, float yawH)
    {
        if (!BodyJointMap.RobotFitEnable)
        {
            return;
        }

        Quaternion R0 = MetaPicoMath.YawOnly(yawH);
        Quaternion R0Inv = Quaternion.Inverse(R0);

        float armYaw = BodyJointMap.RobotFitArmYawOffsetDeg;
        if (Mathf.Abs(armYaw) > 1e-6f)
        {
            Quaternion Rz = MetaPicoMath.RpyDegToQuat(new Vector3(0f, 0f, armYaw));
            foreach (int role in ArmYawRoles)
            {
                if (!RoleValid(valid, role))
                {
                    continue;
                }

                var pose = poses[role];
                Vector3 pLoc = R0Inv * (pose.position - pH);
                pose.position = R0 * (Rz * pLoc) + pH;
                // R_new = R0 · Rz · R0ᵀ · R
                pose.rotation = R0 * Rz * R0Inv * pose.rotation;
                poses[role] = pose;
            }
        }

        float sBody = Mathf.Clamp(BodyJointMap.RobotFitBodyLengthScale, 0.1f, 5f);
        float sSh = Mathf.Clamp(BodyJointMap.RobotFitShoulderWidthScale, 0.1f, 5f);
        float sArm = Mathf.Clamp(BodyJointMap.RobotFitArmLengthScale, 0.1f, 5f);
        Vector3 off = BodyJointMap.RobotFitHumanToRobotOffsetXyz;

        bool identityScale =
            Mathf.Abs(sBody - 1f) < 1e-6f &&
            Mathf.Abs(sSh - 1f) < 1e-6f &&
            Mathf.Abs(sArm - 1f) < 1e-6f &&
            off.sqrMagnitude < 1e-12f;
        if (identityScale)
        {
            return;
        }

        if (!RoleValid(valid, 0) || !RoleValid(valid, 9))
        {
            return;
        }

        Vector3 InH(int role) => R0Inv * (poses[role].position - pH);
        void Write(int role, Vector3 pLoc)
        {
            var pose = poses[role];
            pose.position = R0 * pLoc + pH;
            poses[role] = pose;
        }

        Vector3 pelvis = InH(0);
        Vector3 spine3Raw = InH(9);
        Vector3 spine3 = pelvis + sBody * (spine3Raw - pelvis);
        Write(0, pelvis + off);
        Write(9, spine3 + off);

        if (RoleValid(valid, 15))
        {
            Vector3 headRaw = InH(15);
            Write(15, spine3 + sBody * (headRaw - spine3Raw) + off);
        }

        FitArmSide(valid, InH, Write, spine3, spine3Raw, sSh, sArm, off, 16, 13, 20, 22, 18);
        FitArmSide(valid, InH, Write, spine3, spine3Raw, sSh, sArm, off, 17, 14, 21, 23, 19);
    }

    private delegate Vector3 InHFn(int role);
    private delegate void WriteFn(int role, Vector3 pLoc);

    private static void FitArmSide(
        bool[] valid,
        InHFn inH, WriteFn write,
        Vector3 spine3, Vector3 spine3Raw,
        float sSh, float sArm, Vector3 off,
        int shoulder, int collar, int wrist, int hand, int elbow)
    {
        if (!RoleValid(valid, shoulder))
        {
            return;
        }

        Vector3 shRaw = inH(shoulder);
        Vector3 sh = spine3 + sSh * (shRaw - spine3Raw);
        write(shoulder, sh + off);

        if (RoleValid(valid, collar))
        {
            Vector3 cRaw = inH(collar);
            write(collar, spine3 + sSh * (cRaw - spine3Raw) + off);
        }

        foreach (int tip in new[] { wrist, hand, elbow })
        {
            if (!RoleValid(valid, tip))
            {
                continue;
            }

            Vector3 tipRaw = inH(tip);
            write(tip, sh + sArm * (tipRaw - shRaw) + off);
        }
    }

    private static bool RoleValid(bool[] valid, int role)
    {
        return valid != null && role >= 0 && role < valid.Length && valid[role];
    }
}
