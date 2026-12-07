using Robot;
using UnityEngine;

/// <summary>
/// Meta IOBT sample path: StartBodyTracking2(Upper/Full) → GetBodyState4 →
/// Pico 24 slots via <see cref="BodyJointMap"/>, plus optional full Meta raw (70/84).
/// </summary>
public class QuestBodyTrackingSource : MonoBehaviour
{
    public const int MetaUpperJointCount = 70; // Body_End
    public const int MetaFullJointCount = 84; // FullBody_End

    public static QuestBodyTrackingSource Instance { get; private set; }

    private TrackingData.BodyMode _mode = TrackingData.BodyMode.None;
    private bool _highFidelity;
    private Transform _trackingSpace;
    private OVRPlugin.BodyState _bodyState;
    private readonly Pose[] _picoPoses = new Pose[BodyJointMap.PicoRoleCount];
    private readonly bool[] _picoValid = new bool[BodyJointMap.PicoRoleCount];
    private readonly Pose[] _metaPoses = new Pose[MetaFullJointCount];
    private readonly bool[] _metaValid = new bool[MetaFullJointCount];
    private int _metaCount;
    private bool _hasSample;
    private bool _picoInRobotFrame;
    private Pose _footprintPose = Pose.identity;
    private bool _footprintValid;
    private string _footprintVariant;
    private string _statusMessage = "Body tracking off";

    public TrackingData.BodyMode Mode => _mode;
    public bool HasSample => _hasSample;
    public string StatusMessage => _statusMessage;
    public Pose[] PicoPoses => _picoPoses;
    public bool[] PicoValid => _picoValid;
    /// <summary>True when Pico24 already includes OpenXR→robot + yaml frame pipeline.</summary>
    public bool PicoInRobotFrame => _picoInRobotFrame;
    public Pose[] MetaPoses => _metaPoses;
    public bool[] MetaValid => _metaValid;
    public int MetaCount => _metaCount;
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
        ClearMetaSlots();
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
            ClearMetaSlots();
            MetaPicoBodyFramePipeline.ResetFootprintFilter();
            return true;
        }

        MetaPicoBodyFramePipeline.ResetFootprintFilter();

        var jointSet = mode == TrackingData.BodyMode.Full
            ? OVRPlugin.BodyJointSet.FullBody
            : OVRPlugin.BodyJointSet.UpperBody;

        if (!OVRPlugin.StartBodyTracking2(jointSet))
        {
            _statusMessage = "StartBodyTracking2 failed (" + mode + ")";
            Debug.LogError("[QuestBodyTracking] " + _statusMessage);
            ClearPicoSlots();
            ClearMetaSlots();
            return false;
        }

        _mode = mode;
        ApplyFidelity();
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
    /// Sample Meta body into Pico 24 + full Meta raw buffers.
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
            ClearMetaSlots();
            return false;
        }

        FillMetaRawFromState();
        FillPicoMappedFromState();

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

        _statusMessage = "OK " + _mode + " pico=" + picoValid + "/24 meta=" + _metaCount +
                         (_picoInRobotFrame ? " robotFrame" :
                             (boneAligned ? " trackerFit" : "")) +
                         (_footprintValid ? (" fp=" + _footprintVariant) : "");
        return true;
    }

    private void FillMetaRawFromState()
    {
        ClearMetaSlots();
        int want = _mode == TrackingData.BodyMode.Full ? MetaFullJointCount : MetaUpperJointCount;
        int available = _bodyState.JointLocations.Length;
        _metaCount = Mathf.Min(want, available, MetaFullJointCount);
        var space = TrackingSpace;

        for (int i = 0; i < _metaCount; i++)
        {
            var loc = _bodyState.JointLocations[i];
            if (!loc.PositionValid && !loc.OrientationValid)
            {
                continue;
            }

            Vector3 localPos = loc.Pose.Position.FromFlippedZVector3f();
            Quaternion localRot = loc.Pose.Orientation.FromFlippedZQuatf();
            if (space != null)
            {
                _metaPoses[i] = new Pose(space.TransformPoint(localPos), space.rotation * localRot);
            }
            else
            {
                _metaPoses[i] = new Pose(localPos, localRot);
            }

            _metaValid[i] = true;
        }
    }

    private void FillPicoMappedFromState()
    {
        var entries = BodyJointMap.Entries;
        var space = TrackingSpace;
        bool fullBody = _mode == TrackingData.BodyMode.Full;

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
            if (!loc.PositionValid && !loc.OrientationValid)
            {
                continue;
            }

            Vector3 localPos = loc.Pose.Position.FromFlippedZVector3f();
            Quaternion localRot = loc.Pose.Orientation.FromFlippedZQuatf();
            if (space != null)
            {
                _picoPoses[role] = new Pose(
                    space.TransformPoint(localPos),
                    space.rotation * localRot);
            }
            else
            {
                _picoPoses[role] = new Pose(localPos, localRot);
            }

            _picoValid[role] = true;
        }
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

    private void ClearMetaSlots()
    {
        _metaCount = 0;
        for (int i = 0; i < MetaFullJointCount; i++)
        {
            _metaPoses[i] = Pose.identity;
            _metaValid[i] = false;
        }
    }
}
