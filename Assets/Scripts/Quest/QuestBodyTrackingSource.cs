using Robot;
using UnityEngine;

/// <summary>
/// Meta IOBT → Pico24: StartBodyTracking2 → GetBodyState4 →
/// <see cref="BodyJointMap"/> + <see cref="MetaPicoBodyFramePipeline.ApplyPicoFormatAlign"/>
/// (OpenXR wire for add_xr_tracker).
/// </summary>
public class QuestBodyTrackingSource : MonoBehaviour
{
    public static QuestBodyTrackingSource Instance { get; private set; }

    private TrackingData.BodyMode _mode = TrackingData.BodyMode.None;
    private bool _highFidelity;
    private Transform _trackingSpace;
    private OVRPlugin.BodyState _bodyState;
    private readonly Pose[] _picoPoses = new Pose[BodyJointMap.PicoRoleCount];
    private readonly bool[] _picoValid = new bool[BodyJointMap.PicoRoleCount];
    private bool _hasSample;
    private string _statusMessage = "Body tracking off";

    public TrackingData.BodyMode Mode => _mode;
    public bool HasSample => _hasSample;
    public string StatusMessage => _statusMessage;
    public Pose[] PicoPoses => _picoPoses;
    public bool[] PicoValid => _picoValid;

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
<<<<<<< HEAD
=======
            MetaPicoBodyFramePipeline.ResetFootprintFreeze();
            ResetCoreBadTimer();
>>>>>>> fce054a (修改参考点为世界根而不是Hips)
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
        _statusMessage = "Body tracking " + mode + (_highFidelity ? " High" : " Low");
        Debug.Log("[QuestBodyTracking] Started " + mode);
        return true;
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

    /// <summary>Sample Meta body into Pico 24 (trackerFit bake, OpenXR wire).</summary>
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
            return false;
        }

        FillPicoMappedFromState();
        bool fitted = MetaPicoBodyFramePipeline.ApplyPicoFormatAlign(_picoPoses, _picoValid);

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
<<<<<<< HEAD
                         (fitted ? " trackerFit" : "");
=======
                         (_picoInRobotFrame ? " robotFrame" :
                             (boneAligned ? " trackerFit" : "")) +
                         (_footprintValid ? (" fp=" + _footprintVariant) : "") +
                         (MetaPicoBodyFramePipeline.FootprintFreezeLatched ? " fpFreeze" : "") +
                         (_rejectCountFrame > 0 ? (" rej=" + _rejectCountFrame) : "");
>>>>>>> fce054a (修改参考点为世界根而不是Hips)
        return true;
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
        for (int i = 0; i < BodyJointMap.PicoRoleCount; i++)
        {
            _picoPoses[i] = Pose.identity;
            _picoValid[i] = false;
        }
    }
}
