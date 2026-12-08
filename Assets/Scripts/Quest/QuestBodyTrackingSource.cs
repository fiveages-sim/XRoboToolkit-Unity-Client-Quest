using Robot;
using UnityEngine;

/// <summary>
/// Meta IOBT sample path: StartBodyTracking2(Upper/Full) → GetBodyState4 →
/// Pico 24 slots via <see cref="BodyJointMap"/>.
/// Rejects joints without PositionValid or with absurd |p|; auto-restarts IOBT
/// if pelvis/spine3 stay bad past a debounce (with cooldown).
/// </summary>
public class QuestBodyTrackingSource : MonoBehaviour
{
    public static QuestBodyTrackingSource Instance { get; private set; }

    [Header("Sanity gates")]
    [Tooltip("Require Meta PositionValid (do not publish pose from OrientationValid alone).")]
    public bool requirePositionValid = true;

    [Tooltip("Reject joint if |position| (tracking-space) exceeds this many metres.")]
    public float maxAbsPositionM = 10f;

    [Header("IOBT auto-restart")]
    [Tooltip("If pelvis or spine3 stay invalid this long, Stop+Start body tracking.")]
    public float coreBadRestartSec = 1.5f;

    [Tooltip("Minimum seconds between automatic IOBT restarts.")]
    public float iobtRestartCooldownSec = 5f;

    private TrackingData.BodyMode _mode = TrackingData.BodyMode.None;
    private bool _highFidelity;
    private Transform _trackingSpace;
    private OVRPlugin.BodyState _bodyState;
    private readonly Pose[] _picoPoses = new Pose[BodyJointMap.PicoRoleCount];
    private readonly bool[] _picoValid = new bool[BodyJointMap.PicoRoleCount];
    private bool _hasSample;
    private bool _picoInRobotFrame;
    private Pose _footprintPose = Pose.identity;
    private bool _footprintValid;
    private string _footprintVariant;
    private string _statusMessage = "Body tracking off";

    private float _coreBadSinceUnscaled = -1f;
    private float _nextIobtRestartUnscaled;
    private float _nextRejectLogUnscaled;
    private int _rejectCountFrame;

    public TrackingData.BodyMode Mode => _mode;
    public bool HasSample => _hasSample;
    public string StatusMessage => _statusMessage;
    public Pose[] PicoPoses => _picoPoses;
    public bool[] PicoValid => _picoValid;
    /// <summary>True when Pico24 already includes OpenXR→robot + yaml frame pipeline.</summary>
    public bool PicoInRobotFrame => _picoInRobotFrame;
    public bool FootprintValid => _footprintValid;
    public Pose FootprintPose => _footprintPose;
    public string FootprintVariant => _footprintVariant;

    private Transform TrackingSpace
    {
        get
        {
            if (_trackingSpace == null)
            {
                var rig = FindObjectOfType<OVRCameraRig>();
                if (rig != null)
                {
                    _trackingSpace = rig.trackingSpace;
                }
            }

            return _trackingSpace;
        }
    }

    private void Awake()
    {
        Instance = this;
        BodyJointMap.EnsureLoaded();
        if (GetComponent<BodyJointMapHotReload>() == null)
        {
            gameObject.AddComponent<BodyJointMapHotReload>();
        }

        ClearPicoSlots();
    }

    /// <summary>Find or create on the QuestTrackingDataSource object (or a dedicated GO).</summary>
    public static QuestBodyTrackingSource EnsureExists()
    {
        if (Instance != null)
        {
            return Instance;
        }

        var existing = FindObjectOfType<QuestBodyTrackingSource>();
        if (existing != null)
        {
            Instance = existing;
            return existing;
        }

        var host = FindObjectOfType<QuestTrackingDataSource>();
        GameObject go = host != null ? host.gameObject : new GameObject("QuestBodyTracking");
        var src = go.GetComponent<QuestBodyTrackingSource>();
        if (src == null)
        {
            src = go.AddComponent<QuestBodyTrackingSource>();
        }

        Instance = src;
        return src;
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        if (_mode != TrackingData.BodyMode.None)
        {
            OVRPlugin.StopBodyTracking();
            _mode = TrackingData.BodyMode.None;
        }
    }

    public void SetHighFidelity(bool high)
    {
        _highFidelity = high;
        if (_mode != TrackingData.BodyMode.None)
        {
            ApplyFidelity();
        }
    }

    public bool SetMode(TrackingData.BodyMode mode)
    {
        if (mode == _mode)
        {
            return true;
        }

        // StartBodyTracking2 ignores a second start while already running — always stop first.
        if (_mode != TrackingData.BodyMode.None)
        {
            OVRPlugin.StopBodyTracking();
            _mode = TrackingData.BodyMode.None;
            _hasSample = false;
        }

        if (mode == TrackingData.BodyMode.None)
        {
            _statusMessage = "Body tracking off";
            ClearPicoSlots();
            MetaPicoBodyFramePipeline.ResetFootprintFilter();
            MetaPicoBodyFramePipeline.ResetFootprintFreeze();
            ResetCoreBadTimer();
            return true;
        }

        MetaPicoBodyFramePipeline.ResetFootprintFilter();
        MetaPicoBodyFramePipeline.ResetFootprintFreeze();

        var jointSet = mode == TrackingData.BodyMode.Full
            ? OVRPlugin.BodyJointSet.FullBody
            : OVRPlugin.BodyJointSet.UpperBody;

        if (!OVRPlugin.StartBodyTracking2(jointSet))
        {
            _statusMessage = "StartBodyTracking2 failed (" + mode + ")";
            Debug.LogError("[QuestBodyTracking] " + _statusMessage);
            ClearPicoSlots();
            return false;
        }

        _mode = mode;
        ApplyFidelity();
        ResetCoreBadTimer();
        _statusMessage = "Body tracking " + mode + ApplyFidelityOkLabel();
        Debug.Log("[QuestBodyTracking] Started " + mode);
        return true;
    }

    private string ApplyFidelityOkLabel()
    {
        return _highFidelity ? " High" : " Low";
    }

    private void ApplyFidelity()
    {
        var fidelity = _highFidelity
            ? OVRPlugin.BodyTrackingFidelity2.High
            : OVRPlugin.BodyTrackingFidelity2.Low;
        if (!OVRPlugin.RequestBodyTrackingFidelity(fidelity))
        {
            Debug.LogWarning("[QuestBodyTracking] RequestBodyTrackingFidelity(" + fidelity + ") failed");
        }
    }

    /// <summary>
    /// Sample Meta body into Pico 24 slots.
    /// </summary>
    public bool TrySample()
    {
        if (_mode == TrackingData.BodyMode.None)
        {
            _hasSample = false;
            return false;
        }

        var jointSet = _mode == TrackingData.BodyMode.Full
            ? OVRPlugin.BodyJointSet.FullBody
            : OVRPlugin.BodyJointSet.UpperBody;

        if (!OVRPlugin.GetBodyState4(OVRPlugin.Step.Render, jointSet, ref _bodyState) ||
            _bodyState.JointLocations == null)
        {
            _statusMessage = "GetBodyState4 failed / no joints";
            _hasSample = false;
            ClearPicoSlots();
            NoteCoreBad(true);
            MaybeAutoRestartIobt("GetBodyState4 failed");
            return false;
        }

        _rejectCountFrame = 0;
        FillPicoMappedFromState();
        NoteCoreBad(!RoleValid(0) || !RoleValid(9));
        MaybeAutoRestartIobt("core pelvis/spine3 invalid");

        // Full robot-frame bridge only when PC skips openxr_to_robot.
        _picoInRobotFrame = MetaPicoBodyFramePipeline.Apply(
            _picoPoses,
            _picoValid,
            out _footprintPose,
            out _footprintValid,
            out _footprintVariant);

        // Default path for add_xr_tracker: name map + bone-local offsets, stay OpenXR wire.
        bool boneAligned = false;
        if (!_picoInRobotFrame)
        {
            boneAligned = MetaPicoBodyFramePipeline.ApplyPicoFormatAlign(
                _picoPoses, _picoValid);
        }

        _hasSample = true;
        int picoValid = 0;
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            if (_picoValid[i])
            {
                picoValid++;
            }
        }

        _statusMessage = "OK " + _mode + " pico=" + picoValid + "/24" +
                         (_picoInRobotFrame ? " robotFrame" :
                             (boneAligned ? " trackerFit" : "")) +
                         (_footprintValid ? (" fp=" + _footprintVariant) : "") +
                         (MetaPicoBodyFramePipeline.FootprintFreezeLatched ? " fpFreeze" : "") +
                         (_rejectCountFrame > 0 ? (" rej=" + _rejectCountFrame) : "");
        return true;
    }

    private void FillPicoMappedFromState()
    {
        var entries = BodyJointMap.Entries;
        var space = TrackingSpace;
        bool fullBody = _mode == TrackingData.BodyMode.Full;
        float maxAbs = Mathf.Max(0.5f, maxAbsPositionM);

        for (int role = 0; role < BodyJointMap.PicoRoleCount; role++)
        {
            _picoValid[role] = false;
            _picoPoses[role] = Pose.identity;

            if (!entries[role].Enabled)
            {
                continue;
            }

            string metaName = entries[role].MetaBone;
            if (!BodyJointMap.TryResolveBoneId(metaName, fullBody, out var boneId))
            {
                continue;
            }

            int index = (int)boneId;
            if (index < 0 || index >= _bodyState.JointLocations.Length)
            {
                continue;
            }

            var loc = _bodyState.JointLocations[index];
            if (requirePositionValid)
            {
                if (!loc.PositionValid)
                {
                    CountReject(role, "no PositionValid");
                    continue;
                }
            }
            else if (!loc.PositionValid && !loc.OrientationValid)
            {
                continue;
            }

            Vector3 localPos = loc.Pose.Position.FromFlippedZVector3f();
            if (!IsFinite(localPos) || AbsMax(localPos) > maxAbs)
            {
                CountReject(role, "local |p|=" + AbsMax(localPos).ToString("G3"));
                continue;
            }

            Quaternion localRot = loc.OrientationValid
                ? loc.Pose.Orientation.FromFlippedZQuatf()
                : Quaternion.identity;
            if (loc.OrientationValid && !IsFinite(localRot))
            {
                CountReject(role, "bad orientation");
                continue;
            }

            Pose world;
            if (space != null)
            {
                world = new Pose(
                    space.TransformPoint(localPos),
                    loc.OrientationValid ? space.rotation * localRot : space.rotation);
            }
            else
            {
                world = new Pose(localPos, localRot);
            }

            if (!IsFinite(world.position) || AbsMax(world.position) > maxAbs)
            {
                CountReject(role, "world |p|=" + AbsMax(world.position).ToString("G3"));
                continue;
            }

            _picoPoses[role] = world;
            _picoValid[role] = true;
        }
    }

    private void NoteCoreBad(bool bad)
    {
        if (!bad)
        {
            ResetCoreBadTimer();
            return;
        }

        if (_coreBadSinceUnscaled < 0f)
        {
            _coreBadSinceUnscaled = Time.unscaledTime;
        }
    }

    private void ResetCoreBadTimer()
    {
        _coreBadSinceUnscaled = -1f;
    }

    private void MaybeAutoRestartIobt(string reason)
    {
        if (_mode == TrackingData.BodyMode.None || coreBadRestartSec <= 0f)
        {
            return;
        }

        if (_coreBadSinceUnscaled < 0f)
        {
            return;
        }

        float now = Time.unscaledTime;
        if (now - _coreBadSinceUnscaled < coreBadRestartSec)
        {
            return;
        }

        if (now < _nextIobtRestartUnscaled)
        {
            return;
        }

        var keep = _mode;
        Debug.LogWarning(
            "[QuestBodyTracking] Auto-restart IOBT after " +
            (now - _coreBadSinceUnscaled).ToString("F1") + "s core-bad (" + reason + ")");
        _nextIobtRestartUnscaled = now + Mathf.Max(1f, iobtRestartCooldownSec);
        ResetCoreBadTimer();

        if (!SetMode(TrackingData.BodyMode.None) || !SetMode(keep))
        {
            Debug.LogError("[QuestBodyTracking] Auto-restart IOBT failed to restore " + keep);
            _statusMessage = "IOBT restart failed";
            return;
        }

        _statusMessage = "IOBT restarted (" + keep + ")";
    }

    private void CountReject(int role, string why)
    {
        _rejectCountFrame++;
        float now = Time.unscaledTime;
        if (now < _nextRejectLogUnscaled)
        {
            return;
        }

        _nextRejectLogUnscaled = now + 2f;
        Debug.LogWarning(
            "[QuestBodyTracking] reject role=" + role + " " + why +
            " (throttle 2s; more rejects may be silent)");
    }

    private bool RoleValid(int role)
    {
        return role >= 0 && role < _picoValid.Length && _picoValid[role];
    }

    private static float AbsMax(Vector3 v)
    {
        return Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));
    }

    private static bool IsFinite(Vector3 v)
    {
        return IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
    }

    private static bool IsFinite(Quaternion q)
    {
        return IsFinite(q.x) && IsFinite(q.y) && IsFinite(q.z) && IsFinite(q.w);
    }

    private static bool IsFinite(float f)
    {
        return !float.IsNaN(f) && !float.IsInfinity(f);
    }

    private void ClearPicoSlots()
    {
        _picoInRobotFrame = false;
        _footprintValid = false;
        _footprintVariant = null;
        _footprintPose = Pose.identity;
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            _picoPoses[i] = Pose.identity;
            _picoValid[i] = false;
        }
    }
}
