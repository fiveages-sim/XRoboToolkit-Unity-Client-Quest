using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Loads Meta BoneId → Pico BodyTrackerRole (0..23) mapping + frame-pipeline knobs
/// from Resources/BodyJointMap.json (synced with fa-py meta_pico_map.yaml).
/// </summary>
public static class BodyJointMap
{
    public const int PicoRoleCount = 24;
    private const string ResourcePath = "BodyJointMap";

    public struct Entry
    {
        public int PicoRole;
        public string PicoName;
        /// <summary>Map name: Body_* or FullBody_*. Full mode remaps Body_* → FullBody_*.</summary>
        public string MetaBone;
        public Quaternion RotationOffset;
        public Vector3 PositionOffset;
        public bool Enabled;
    }

    private static Entry[] _byRole;
    private static bool _loaded;

    /// <summary>
    /// Enable trackerFit bake after name map (offsets + xy_remap + robot_fit). Default true.
    /// </summary>
    public static bool ApplyBoneOffsets { get; private set; } = true;

    public static bool WaistApplyDropRoll { get; private set; } = true;
    public static bool RobotFitEnable { get; private set; } = true;
    public static float RobotFitArmYawOffsetDeg { get; private set; } = 90f;
    public static float RobotFitBodyLengthScale { get; private set; } = 1f;
    public static float RobotFitShoulderWidthScale { get; private set; } = 1.2f;
    public static float RobotFitArmLengthScale { get; private set; } = 1.4f;
    public static Vector3 RobotFitHumanToRobotOffsetXyz { get; private set; } = new Vector3(0f, 0f, 0.2f);
    public static string FootprintActive { get; private set; } = "full";
    public static string FootprintFallback { get; private set; } = "hips";
    public static float FootprintFilterAlpha { get; private set; } = 0.1f;
    public static string FootprintXyRemap { get; private set; } = "rot90";
    public static float FootprintYawOffsetDeg { get; private set; }
    public static Vector3 FootprintOffsetXyz { get; private set; }
    /// <summary>Latch world-root H0 after settle; freeze xy/yaw/(z) and write back drivers for PC.</summary>
    public static bool FootprintFreezeWorldRoot { get; private set; }
    /// <summary>Seconds of valid pelvis+ankles+feet before latching H0.</summary>
    public static float FootprintFreezeLatchSec { get; private set; } = 0.4f;
    /// <summary>When true, H0.z stays at latch value (no foot-bob).</summary>
    public static bool FootprintFreezeLockZ { get; private set; } = true;

    public static IReadOnlyList<Entry> Entries
    {
        get
        {
            EnsureLoaded();
            return _byRole;
        }
    }

    public static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _byRole = new Entry[PicoRoleCount];
        for (int i = 0; i < PicoRoleCount; i++)
        {
            _byRole[i] = new Entry
            {
                PicoRole = i,
                PicoName = "role_" + i,
                MetaBone = null,
                RotationOffset = Quaternion.identity,
                PositionOffset = Vector3.zero,
                Enabled = true
            };
        }

        var asset = Resources.Load<TextAsset>(ResourcePath);
        if (asset == null || string.IsNullOrEmpty(asset.text))
        {
            Debug.LogWarning("[BodyJointMap] Resources/BodyJointMap.json missing; all slots identity.");
            _loaded = true;
            return;
        }

        try
        {
            var root = JsonUtility.FromJson<MapFile>(asset.text);
            if (root == null)
            {
                Debug.LogWarning("[BodyJointMap] Failed to parse root.");
                _loaded = true;
                return;
            }

            ApplyBoneOffsets = root.applyBoneOffsets;
            if (root.waist != null)
            {
                WaistApplyDropRoll = root.waist.applyDropRoll;
            }

            if (root.robotFit != null)
            {
                var rf = root.robotFit;
                RobotFitEnable = rf.enable;
                RobotFitArmYawOffsetDeg = rf.armYawOffsetDeg;
                RobotFitBodyLengthScale = rf.bodyLengthScale;
                RobotFitShoulderWidthScale = rf.shoulderWidthScale;
                RobotFitArmLengthScale = rf.armLengthScale;
                RobotFitHumanToRobotOffsetXyz = ToVec3(rf.humanToRobotOffsetXyz, new Vector3(0f, 0f, 0.2f));
                if (!RobotFitEnable &&
                    (Mathf.Abs(RobotFitArmYawOffsetDeg) > 1e-6f ||
                     Mathf.Abs(RobotFitBodyLengthScale - 1f) > 1e-6f ||
                     Mathf.Abs(RobotFitShoulderWidthScale - 1f) > 1e-6f ||
                     Mathf.Abs(RobotFitArmLengthScale - 1f) > 1e-6f ||
                     RobotFitHumanToRobotOffsetXyz.sqrMagnitude > 1e-12f))
                {
                    RobotFitEnable = true;
                }
            }

            if (root.footprint != null)
            {
                var fp = root.footprint;
                FootprintActive = string.IsNullOrEmpty(fp.active) ? "full" : fp.active;
                FootprintFallback = string.IsNullOrEmpty(fp.fallback) ? "hips" : fp.fallback;
                FootprintFilterAlpha = fp.filterAlpha;
                FootprintXyRemap = string.IsNullOrEmpty(fp.xyRemap) ? "rot90" : fp.xyRemap;
                FootprintYawOffsetDeg = fp.yawOffsetDeg;
                FootprintOffsetXyz = ToVec3(fp.offsetXyz, Vector3.zero);
            }

            Vector3 rough = ToVec3(root.roughAlignRpy, Vector3.zero);

            if (root.entries != null)
            {
                foreach (var e in root.entries)
                {
                    if (e.picoRole < 0 || e.picoRole >= PicoRoleCount)
                    {
                        continue;
                    }

                    Vector3 rpy = e.rotationOffsetRpy != null && e.rotationOffsetRpy.Length == 3
                        ? new Vector3(e.rotationOffsetRpy[0], e.rotationOffsetRpy[1], e.rotationOffsetRpy[2])
                        : rough;
                    Vector3 pOff = ToVec3(e.positionOffset, Vector3.zero);

                    _byRole[e.picoRole] = new Entry
                    {
                        PicoRole = e.picoRole,
                        PicoName = string.IsNullOrEmpty(e.picoName) ? ("role_" + e.picoRole) : e.picoName,
                        MetaBone = e.metaBone,
                        RotationOffset = MetaPicoMath.RpyDegToQuat(rpy),
                        PositionOffset = pOff,
                        Enabled = e.enabled
                    };
                }
            }

            Debug.Log(
                "[BodyJointMap] loaded boneOffsets=" + ApplyBoneOffsets +
                " dropRoll=" + WaistApplyDropRoll +
                " robotFit=" + RobotFitEnable +
                " armYaw=" + RobotFitArmYawOffsetDeg +
<<<<<<< HEAD
                " xyRemap=" + FootprintXyRemap);
=======
                " xyRemap=" + FootprintXyRemap +
                " yawOff=" + FootprintYawOffsetDeg +
                " fpFreeze=" + FootprintFreezeWorldRoot +
                " latchSec=" + FootprintFreezeLatchSec +
                " lockZ=" + FootprintFreezeLockZ);
>>>>>>> fce054a (修改参考点为世界根而不是Hips)
        }
        catch (Exception ex)
        {
            Debug.LogError("[BodyJointMap] Parse error: " + ex.Message);
        }

        _loaded = true;
    }

<<<<<<< HEAD
=======
    private static bool TryReadFile(string path, out string json)
    {
        json = null;
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }

            json = File.ReadAllText(path);
            return !string.IsNullOrEmpty(json);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[BodyJointMap] read failed " + path + ": " + ex.Message);
            return false;
        }
    }

    private static bool TryReadStreamingAssets(out string json)
    {
        json = null;
        // Android StreamingAssets may be inside jar; File.Exists often fails.
        // Prefer UnityWebRequest-style only if needed — on Quest APK, StreamingAssets
        // is usually extractable via File on newer Unity; fall back silently.
        try
        {
            string path = StreamingAssetsPath;
            if (!File.Exists(path))
            {
                return false;
            }

            json = File.ReadAllText(path);
            return !string.IsNullOrEmpty(json);
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyJson(string json)
    {
        var root = JsonUtility.FromJson<MapFile>(json);
        if (root == null)
        {
            throw new InvalidOperationException("Failed to parse root.");
        }

        ApplyFramePipeline = root.applyFramePipeline;
        ApplyBoneOffsets = root.applyBoneOffsets;
        WorldAlignRpy = ToVec3(root.worldAlignRpy, Vector3.zero);
        HandOrientRpyLeft = ToVec3(root.handOrientRpyLeft, Vector3.zero);
        HandOrientRpyRight = ToVec3(root.handOrientRpyRight, Vector3.zero);

        OrientAlignTorsoRpy = Vector3.zero;
        OrientAlignLeftRpy = Vector3.zero;
        OrientAlignRightRpy = Vector3.zero;
        if (root.orientAlign != null)
        {
            OrientAlignTorsoRpy = ToVec3(root.orientAlign.torsoRpy, Vector3.zero);
            OrientAlignLeftRpy = ToVec3(root.orientAlign.leftRpy, Vector3.zero);
            OrientAlignRightRpy = ToVec3(root.orientAlign.rightRpy, Vector3.zero);
        }

        if (root.waist != null)
        {
            WaistApplyDropRoll = root.waist.applyDropRoll;
        }

        if (root.robotFit != null)
        {
            var rf = root.robotFit;
            RobotFitEnable = rf.enable;
            RobotFitArmYawOffsetDeg = rf.armYawOffsetDeg;
            RobotFitBodyLengthScale = rf.bodyLengthScale;
            // Missing JSON field → Unity default 0; treat ≤0 as "unset" → 1.
            RobotFitHeadHeightScale = rf.headHeightScale > 1e-6f ? rf.headHeightScale : 1f;
            RobotFitShoulderWidthScale = rf.shoulderWidthScale;
            RobotFitArmLengthScale = rf.armLengthScale;
            RobotFitHumanToRobotOffsetXyz = ToVec3(rf.humanToRobotOffsetXyz, Vector3.zero);
            if (!RobotFitEnable &&
                (Mathf.Abs(RobotFitArmYawOffsetDeg) > 1e-6f ||
                 Mathf.Abs(RobotFitBodyLengthScale - 1f) > 1e-6f ||
                 Mathf.Abs(RobotFitHeadHeightScale - 1f) > 1e-6f ||
                 Mathf.Abs(RobotFitShoulderWidthScale - 1f) > 1e-6f ||
                 Mathf.Abs(RobotFitArmLengthScale - 1f) > 1e-6f ||
                 RobotFitHumanToRobotOffsetXyz.sqrMagnitude > 1e-12f))
            {
                RobotFitEnable = true;
            }
        }

        if (root.footprint != null)
        {
            var fp = root.footprint;
            FootprintActive = string.IsNullOrEmpty(fp.active) ? "full" : fp.active;
            FootprintFallback = string.IsNullOrEmpty(fp.fallback) ? "hips" : fp.fallback;
            FootprintFilterAlpha = fp.filterAlpha;
            FootprintXyRemap = string.IsNullOrEmpty(fp.xyRemap) ? "identity" : fp.xyRemap;
            FootprintYawOffsetDeg = fp.yawOffsetDeg;
            FootprintOffsetXyz = ToVec3(fp.offsetXyz, Vector3.zero);
            FootprintFreezeWorldRoot = fp.freezeWorldRoot;
            FootprintFreezeLatchSec = fp.freezeLatchSec > 1e-6f ? fp.freezeLatchSec : 0.4f;
            FootprintFreezeLockZ = fp.freezeLockZ;
        }

        Vector3 rough = ToVec3(root.roughAlignRpy, Vector3.zero);

        if (root.entries != null)
        {
            foreach (var e in root.entries)
            {
                if (e.picoRole < 0 || e.picoRole >= PicoRoleCount)
                {
                    continue;
                }

                Vector3 rpy = e.rotationOffsetRpy != null && e.rotationOffsetRpy.Length == 3
                    ? new Vector3(e.rotationOffsetRpy[0], e.rotationOffsetRpy[1], e.rotationOffsetRpy[2])
                    : rough;
                Vector3 pOff = ToVec3(e.positionOffset, Vector3.zero);

                _byRole[e.picoRole] = new Entry
                {
                    PicoRole = e.picoRole,
                    PicoName = string.IsNullOrEmpty(e.picoName) ? ("role_" + e.picoRole) : e.picoName,
                    MetaBone = e.metaBone,
                    RotationOffset = MetaPicoMath.RpyDegToQuat(rpy),
                    PositionOffset = pOff,
                    Enabled = e.enabled
                };
            }
        }
    }

>>>>>>> fce054a (修改参考点为世界根而不是Hips)
    /// <summary>
    /// Resolve map bone name for current mode. Upper cannot use FullBody_* (returns false).
    /// Full remaps Body_X → FullBody_X.
    /// </summary>
    public static bool TryResolveBoneId(string metaBone, bool fullBody, out OVRPlugin.BoneId boneId)
    {
        boneId = OVRPlugin.BoneId.Invalid;
        if (string.IsNullOrEmpty(metaBone))
        {
            return false;
        }

        string resolved = metaBone;
        if (!fullBody)
        {
            if (metaBone.StartsWith("FullBody_", StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (metaBone.StartsWith("Body_", StringComparison.Ordinal))
        {
            resolved = "FullBody_" + metaBone.Substring("Body_".Length);
        }

        if (!Enum.TryParse(resolved, ignoreCase: false, out boneId))
        {
            Debug.LogWarning("[BodyJointMap] Unknown Meta bone: " + resolved);
            return false;
        }

        return boneId != OVRPlugin.BoneId.Invalid;
    }

    private static Vector3 ToVec3(float[] arr, Vector3 fallback)
    {
        if (arr == null || arr.Length < 3)
        {
            return fallback;
        }

        return new Vector3(arr[0], arr[1], arr[2]);
    }

    [Serializable]
    private class MapFile
    {
        public int picoRoleCount = PicoRoleCount;
        public bool applyBoneOffsets = true;
        public float[] roughAlignRpy;
        public WaistCfg waist;
        public RobotFitCfg robotFit;
        public FootprintCfg footprint;
        public MapEntry[] entries;
    }

    [Serializable]
    private class WaistCfg
    {
        public bool applyDropRoll = true;
        public float filterAlpha = 1f;
    }

    [Serializable]
    private class RobotFitCfg
    {
        public bool enable = true;
        public float armYawOffsetDeg = 90f;
        public float bodyLengthScale = 1f;
        public float shoulderWidthScale = 1.2f;
        public float armLengthScale = 1.4f;
        public float[] humanToRobotOffsetXyz;
    }

    [Serializable]
    private class FootprintCfg
    {
        public string active = "full";
        public string fallback = "hips";
        public float filterAlpha = 0.1f;
        public string xyRemap = "rot90";
        public float yawOffsetDeg;
        public float[] offsetXyz;
        public bool freezeWorldRoot;
        public float freezeLatchSec = 0.4f;
        public bool freezeLockZ = true;
    }

    [Serializable]
    private class MapEntry
    {
        public int picoRole;
        public string picoName;
        public string metaBone;
        public int metaBoneIdx;
        public float[] rotationOffsetRpy;
        public float[] positionOffset;
        public bool enabled = true;
    }
}
