using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// Loads Meta BoneId → Pico BodyTrackerRole (0..23) mapping + frame-pipeline knobs.
/// Load order (first hit wins):
/// <list type="number">
/// <item><see cref="OverridePath"/> under persistentDataPath (adb-push hot reload)</item>
/// <item>StreamingAssets/BodyJointMap.json</item>
/// <item>Resources/BodyJointMap.json (APK built-in)</item>
/// </list>
/// Call <see cref="Reload"/> after pushing a new file — no full rebuild required.
/// </summary>
public static class BodyJointMap
{
    public const int PicoRoleCount = 24;
    private const string ResourcePath = "BodyJointMap";
    private const string FileName = "BodyJointMap.json";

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
    private static string _loadedFrom = "";

    /// <summary>
    /// Default false: Body stays OpenXR wire for add_xr_tracker (PC does openxr_to_robot).
    /// Set true only when PC skips openxr_to_robot on Body (pico24_meta contract).
    /// </summary>
    public static bool ApplyFramePipeline { get; private set; }

    /// <summary>
    /// Apply per-slot rotation_offset / position_offset after name map (Pico-format align).
    /// Safe with add_xr_tracker: does not change world axes. Default true.
    /// </summary>
    public static bool ApplyBoneOffsets { get; private set; } = true;

    public static bool WaistApplyDropRoll { get; private set; }

    /// <summary>
    /// World-frame left-multiply RPY (deg) on all Pico slots in <b>OpenXR</b>
    /// before bone-local offsets. Path B product must stay <c>[0,0,0]</c>:
    /// yaml <c>[-90,90,0]</c> equals inv(openxr_to_robot) and cancels PC remap
    /// (body_* stuck Y-up / lying down in RViz).
    /// </summary>
    public static Vector3 WorldAlignRpy { get; private set; }

    public static Vector3 HandOrientRpyLeft { get; private set; }
    public static Vector3 HandOrientRpyRight { get; private set; }

    /// <summary>
    /// Bone-local right-multiply zero-pose RPY (deg), after robot_fit / handOrient.
    /// Relabels local axes only (<c>R'=R·R_off</c>); does not remap world ω.
    /// Skips ankles/feet so footprint H stays put.
    /// </summary>
    public static Vector3 OrientAlignTorsoRpy { get; private set; }

    public static Vector3 OrientAlignLeftRpy { get; private set; }
    public static Vector3 OrientAlignRightRpy { get; private set; }

    public static bool RobotFitEnable { get; private set; } = true;
    public static float RobotFitArmYawOffsetDeg { get; private set; }
    public static float RobotFitBodyLengthScale { get; private set; } = 1f;
    /// <summary>Scale spine3→head only (1 = unchanged). Does not move waist.</summary>
    public static float RobotFitHeadHeightScale { get; private set; } = 1f;
    public static float RobotFitShoulderWidthScale { get; private set; } = 1f;
    public static float RobotFitArmLengthScale { get; private set; } = 1f;
    public static Vector3 RobotFitHumanToRobotOffsetXyz { get; private set; }
    public static string FootprintActive { get; private set; } = "full";
    public static string FootprintFallback { get; private set; } = "hips";
    public static float FootprintFilterAlpha { get; private set; } = 0.1f;
    public static string FootprintXyRemap { get; private set; } = "identity";
    public static float FootprintYawOffsetDeg { get; private set; }
    public static Vector3 FootprintOffsetXyz { get; private set; }
    /// <summary>Latch world-root H0 after settle; freeze xy/yaw/(z) and write back drivers for PC.</summary>
    public static bool FootprintFreezeWorldRoot { get; private set; }
    /// <summary>Seconds of valid pelvis+ankles+feet before latching H0.</summary>
    public static float FootprintFreezeLatchSec { get; private set; } = 0.4f;
    /// <summary>When true, H0.z stays at latch value (no foot-bob).</summary>
    public static bool FootprintFreezeLockZ { get; private set; } = true;

    public static bool HasWorldAlign => WorldAlignRpy.sqrMagnitude > 1e-8f;
    public static bool HasHandOrient =>
        HandOrientRpyLeft.sqrMagnitude > 1e-8f || HandOrientRpyRight.sqrMagnitude > 1e-8f;
    public static bool HasOrientAlign =>
        OrientAlignTorsoRpy.sqrMagnitude > 1e-8f ||
        OrientAlignLeftRpy.sqrMagnitude > 1e-8f ||
        OrientAlignRightRpy.sqrMagnitude > 1e-8f;
    /// <summary>Nonzero <see cref="FootprintYawOffsetDeg"/> — bake into ankle/foot orients for PC H.</summary>
    public static bool HasFootprintYawOffset => Mathf.Abs(FootprintYawOffsetDeg) > 1e-6f;

    /// <summary>Where the last successful load came from (for logcat / UI).</summary>
    public static string LoadedFrom => _loadedFrom;

    /// <summary>adb push target: persistentDataPath/BodyJointMap.json</summary>
    public static string OverridePath =>
        Path.Combine(Application.persistentDataPath, FileName);

    public static string StreamingAssetsPath =>
        Path.Combine(Application.streamingAssetsPath, FileName);

    public static IReadOnlyList<Entry> Entries
    {
        get
        {
            EnsureLoaded();
            return _byRole;
        }
    }

    /// <summary>Force re-read override / StreamingAssets / Resources.</summary>
    public static void Reload()
    {
        _loaded = false;
        EnsureLoaded();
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

        string json = null;
        string from = null;

        if (TryReadFile(OverridePath, out json))
        {
            from = "override:" + OverridePath;
        }
        else if (TryReadStreamingAssets(out json))
        {
            from = "streaming:" + StreamingAssetsPath;
        }
        else
        {
            var asset = Resources.Load<TextAsset>(ResourcePath);
            if (asset != null && !string.IsNullOrEmpty(asset.text))
            {
                json = asset.text;
                from = "resources:" + ResourcePath;
            }
        }

        if (string.IsNullOrEmpty(json))
        {
            Debug.LogWarning("[BodyJointMap] no JSON found; all slots identity.");
            _loadedFrom = "none";
            _loaded = true;
            return;
        }

        try
        {
            ApplyJson(json);
            _loadedFrom = from;
            Debug.Log(
                "[BodyJointMap] loaded from " + from +
                " pipeline=" + ApplyFramePipeline +
                " boneOffsets=" + ApplyBoneOffsets +
                " dropRoll=" + WaistApplyDropRoll +
                " worldAlign=" + WorldAlignRpy +
                " orientT/L/R=" + OrientAlignTorsoRpy + "/" +
                OrientAlignLeftRpy + "/" + OrientAlignRightRpy +
                " handL=" + HandOrientRpyLeft +
                " handR=" + HandOrientRpyRight +
                " robotFit=" + RobotFitEnable +
                " scale=" + RobotFitBodyLengthScale + "/" +
                RobotFitShoulderWidthScale + "/" + RobotFitArmLengthScale +
                " headH=" + RobotFitHeadHeightScale +
                " offset=" + RobotFitHumanToRobotOffsetXyz +
                " armYaw=" + RobotFitArmYawOffsetDeg +
                " xyRemap=" + FootprintXyRemap +
                " yawOff=" + FootprintYawOffsetDeg +
                " fpFreeze=" + FootprintFreezeWorldRoot +
                " latchSec=" + FootprintFreezeLatchSec +
                " lockZ=" + FootprintFreezeLockZ);
        }
        catch (Exception ex)
        {
            Debug.LogError("[BodyJointMap] Parse error: " + ex.Message);
            _loadedFrom = "error:" + from;
        }

        _loaded = true;
    }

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
        public bool applyFramePipeline;
        public bool applyBoneOffsets = true;
        public float[] worldAlignRpy;
        public float[] roughAlignRpy;
        public float[] handOrientRpyLeft;
        public float[] handOrientRpyRight;
        public OrientAlignCfg orientAlign;
        public WaistCfg waist;
        public RobotFitCfg robotFit;
        public FootprintCfg footprint;
        public MapEntry[] entries;
    }

    [Serializable]
    private class OrientAlignCfg
    {
        public float[] torsoRpy;
        public float[] leftRpy;
        public float[] rightRpy;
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
        public float headHeightScale = 1f;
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
