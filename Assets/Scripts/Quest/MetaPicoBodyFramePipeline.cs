using UnityEngine;

/// <summary>
/// Meta→Pico body post-process for Pico24 slots.
/// <list type="bullet">
/// <item><see cref="ApplyPicoFormatAlign"/> — bone-local offsets only (add_xr_tracker path).</item>
/// <item><see cref="Apply"/> — full robot-frame bridge (only if PC skips openxr_to_robot).</item>
/// </list>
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

    public static void ResetFootprintFilter()
    {
        _fpFilter = default;
    }

    /// <summary>
    /// Tracker-safe bake of bridge yaml (keeps OpenXR wire for add_xr_tracker):
    /// UnityLH → OpenXR → <b>robot</b> → offsets → dropRoll → footprint +
    /// <c>xy_remap</c> (H only, then whole-skeleton Δxy) → <c>robot_fit</c> →
    /// robot → OpenXR → UnityLH.
    /// PC still does one <c>openxr_to_robot</c>; do not also enable <see cref="Apply"/>.
    /// </summary>
    public static bool ApplyPicoFormatAlign(Pose[] poses, bool[] valid)
    {
        BodyJointMap.EnsureLoaded();
        string remap = (BodyJointMap.FootprintXyRemap ?? "identity").Trim().ToLowerInvariant();
        bool wantXyRemap = remap.Length > 0 && remap != "identity" && remap != "none";
        if (!BodyJointMap.ApplyBoneOffsets && !BodyJointMap.RobotFitEnable && !wantXyRemap)
        {
            return false;
        }

        // 1) Into robot frame (same as bridge after MetaBodyRosPublisher).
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

        // 3) robot_fit in H frame (arm_yaw + segment scales + human_to_robot_offset).
        if (BodyJointMap.RobotFitEnable)
        {
            ApplyRobotFit(poses, valid, hPos, hYaw);
        }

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
