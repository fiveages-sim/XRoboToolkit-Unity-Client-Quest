using System;
using System.Diagnostics;
using System.Threading;
using Oculus.Interaction.Input;
using Robot;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Pico-style high-rate Head/Controller sampler for Quest.
/// Polls <see cref="OVRPlugin.GetNodePoseStateImmediate"/> on a background thread so
/// teleop can exceed headset display refresh (often 120 Hz). IMU/fusion state is the
/// source; this is not limited to the compositor lock.
/// Hand/Body: main thread refreshes caches; this thread attaches them to each packet.
/// </summary>
public class QuestHighRateTrackingSampler : MonoBehaviour
{
    public const string Tag = "[QuestHighRate] ";
    public static QuestHighRateTrackingSampler Instance { get; private set; }

    /// <summary>True while the Immediate sample thread is running.</summary>
    public static bool IsActive => Instance != null && Instance._threadRunning;

    private Thread _thread;
    private volatile bool _threadRunning;
    private volatile bool _wantThread;

    private readonly object _poseLock = new object();
    private Pose _headPose;
    private Pose _leftPose;
    private Pose _rightPose;
    private bool _headValid;
    private bool _leftValid;
    private bool _rightValid;
    private long _sampleSeq;
    private double _lastOvrTime;

    private readonly object _matrixLock = new object();
    private Matrix4x4 _trackingToWorld = Matrix4x4.identity;
    private bool _hasTrackingMatrix;

    private readonly object _inputLock = new object();
    private ControllerInputSnapshot _leftInput;
    private ControllerInputSnapshot _rightInput;
    private int _inputDevice;
    private bool _appFocused = true;

    private Transform _trackingSpace;
    private int _logSamples;
    private int _logPublishes;
    private float _nextLogRealtime;

    public long SampleSeq
    {
        get
        {
            lock (_poseLock)
            {
                return _sampleSeq;
            }
        }
    }

    public static QuestHighRateTrackingSampler EnsureExists()
    {
        if (Instance != null)
        {
            return Instance;
        }

        var existing = FindObjectOfType<QuestHighRateTrackingSampler>();
        if (existing != null)
        {
            Instance = existing;
            existing.StartSamplerThread();
            return existing;
        }

        var host = FindObjectOfType<QuestTrackingDataSource>();
        GameObject go = host != null
            ? host.gameObject
            : new GameObject("QuestHighRateTrackingSampler");
        var sampler = go.GetComponent<QuestHighRateTrackingSampler>();
        if (sampler == null)
        {
            sampler = go.AddComponent<QuestHighRateTrackingSampler>();
        }

        Instance = sampler;
        sampler.StartSamplerThread();
        return sampler;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            return;
        }

        Instance = this;
        StartSamplerThread();
    }

    private void OnEnable()
    {
        StartSamplerThread();
    }

    private void OnDisable()
    {
        StopSamplerThread();
    }

    private void OnDestroy()
    {
        StopSamplerThread();
        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void Update()
    {
        RefreshTrackingMatrix();
        SnapshotInputs();
        MaybeLogRates();
    }

    private void StartSamplerThread()
    {
        _wantThread = true;
        if (_thread != null && _thread.IsAlive)
        {
            return;
        }

        _threadRunning = true;
        _thread = new Thread(SampleLoop)
        {
            Name = "QuestHighRateTracking",
            IsBackground = true
        };
        _thread.Start();
        Debug.Log(Tag + "sample thread started (GetNodePoseStateImmediate)");
        LogWindow.Info("Quest high-rate sampler ON (Immediate pose)");
    }

    private void StopSamplerThread()
    {
        _wantThread = false;
        _threadRunning = false;
        if (_thread != null)
        {
            try
            {
                _thread.Join(500);
            }
            catch
            {
                // ignore
            }

            _thread = null;
        }
    }

    private void RefreshTrackingMatrix()
    {
        if (_trackingSpace == null)
        {
            var rig = FindObjectOfType<OVRCameraRig>();
            if (rig != null)
            {
                _trackingSpace = rig.trackingSpace;
            }
        }

        if (_trackingSpace == null)
        {
            return;
        }

        Matrix4x4 tw = _trackingSpace.localToWorldMatrix;
        lock (_matrixLock)
        {
            _trackingToWorld = tw;
            _hasTrackingMatrix = true;
        }
    }

    private void SnapshotInputs()
    {
        var src = FindObjectOfType<QuestTrackingDataSource>();
        ControllerInputSnapshot left = default;
        ControllerInputSnapshot right = default;
        int inputDevice = 0;
        if (src != null)
        {
            left = src.CaptureControllerInputSnapshot(Handedness.Left);
            right = src.CaptureControllerInputSnapshot(Handedness.Right);
            inputDevice = src.GetActiveInputDevice();
        }

        lock (_inputLock)
        {
            _leftInput = left;
            _rightInput = right;
            _inputDevice = inputDevice;
            _appFocused = Application.isFocused;
        }
    }

    private void SampleLoop()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            AndroidJNI.AttachCurrentThread();
        }
        catch (Exception e)
        {
            Debug.LogWarning(Tag + "AndroidJNI.AttachCurrentThread failed: " + e.Message);
        }
#endif

        long nextTicks = Stopwatch.GetTimestamp();
        while (_wantThread)
        {
            int hz = TrackingData.TeleopSendHz;
            // 0 = run as fast as practical (cap effort ~1000 Hz sleep schedule).
            int targetHz = hz <= 0 ? 1000 : Mathf.Clamp(hz, 1, 1000);

            try
            {
                SampleOnce();
                Interlocked.Increment(ref _logSamples);

                if (TcpHandler.SendTrackingData &&
                    (TrackingData.HeadOn || TrackingData.ControllerOn) &&
                    TcpHandler.TryPublishHighRateTracking())
                {
                    Interlocked.Increment(ref _logPublishes);
                }
            }
            catch (Exception e)
            {
                Debug.LogError(Tag + "sample error: " + e);
                Thread.Sleep(50);
            }

            long intervalTicks = Math.Max(1, (long)Math.Round(Stopwatch.Frequency / (double)targetHz));
            nextTicks += intervalTicks;
            long remaining = nextTicks - Stopwatch.GetTimestamp();
            if (remaining > 0)
            {
                int sleepMs = (int)(remaining * 1000 / Stopwatch.Frequency);
                if (sleepMs > 0)
                {
                    Thread.Sleep(sleepMs);
                }
                else
                {
                    Thread.Yield();
                }
            }
            else
            {
                nextTicks = Stopwatch.GetTimestamp();
                Thread.Yield();
            }
        }

        _threadRunning = false;
    }

    private void SampleOnce()
    {
        Matrix4x4 tw;
        bool hasTw;
        lock (_matrixLock)
        {
            tw = _trackingToWorld;
            hasTw = _hasTrackingMatrix;
        }

        Pose head = ReadNodeWorldPose(OVRPlugin.Node.Head, tw, hasTw, out bool headValid);
        Pose left = ReadNodeWorldPose(OVRPlugin.Node.ControllerLeft, tw, hasTw, out bool leftValid);
        // Fall back to HandLeft node if ControllerLeft invalid (some runtimes).
        if (!leftValid)
        {
            left = ReadNodeWorldPose(OVRPlugin.Node.HandLeft, tw, hasTw, out leftValid);
        }

        Pose right = ReadNodeWorldPose(OVRPlugin.Node.ControllerRight, tw, hasTw, out bool rightValid);
        if (!rightValid)
        {
            right = ReadNodeWorldPose(OVRPlugin.Node.HandRight, tw, hasTw, out rightValid);
        }

        // Prefer Meta PositionValid when available.
        if (!OVRPlugin.GetNodePositionValid(OVRPlugin.Node.Head))
        {
            headValid = false;
        }

        if (!OVRPlugin.GetNodePositionValid(OVRPlugin.Node.ControllerLeft) &&
            !OVRPlugin.GetNodePositionValid(OVRPlugin.Node.HandLeft))
        {
            leftValid = false;
        }

        if (!OVRPlugin.GetNodePositionValid(OVRPlugin.Node.ControllerRight) &&
            !OVRPlugin.GetNodePositionValid(OVRPlugin.Node.HandRight))
        {
            rightValid = false;
        }

        lock (_poseLock)
        {
            _headPose = head;
            _leftPose = left;
            _rightPose = right;
            _headValid = headValid;
            _leftValid = leftValid;
            _rightValid = rightValid;
            _sampleSeq++;
            _lastOvrTime = OVRPlugin.GetNodePoseStateImmediate(OVRPlugin.Node.Head).Time;
        }
    }

    private static Pose ReadNodeWorldPose(
        OVRPlugin.Node node, Matrix4x4 trackingToWorld, bool hasTw, out bool valid)
    {
        valid = false;
        try
        {
            OVRPlugin.PoseStatef state = OVRPlugin.GetNodePoseStateImmediate(node);
            Vector3 localPos = state.Pose.Position.FromFlippedZVector3f();
            Quaternion localRot = state.Pose.Orientation.FromFlippedZQuatf();
            if (localPos.sqrMagnitude < 1e-12f &&
                localRot == Quaternion.identity &&
                state.Time <= 0.0)
            {
                return Pose.identity;
            }

            valid = true;
            if (hasTw)
            {
                Vector3 worldPos = trackingToWorld.MultiplyPoint3x4(localPos);
                Quaternion worldRot = trackingToWorld.rotation * localRot;
                return new Pose(worldPos, worldRot);
            }

            return new Pose(localPos, localRot);
        }
        catch
        {
            return Pose.identity;
        }
    }

    public bool TryGetHeadPose(out Pose pose, out bool valid)
    {
        lock (_poseLock)
        {
            pose = _headPose;
            valid = _headValid && _sampleSeq > 0;
            return _sampleSeq > 0;
        }
    }

    public bool TryGetControllerPose(Handedness handedness, out Pose pose, out bool valid)
    {
        lock (_poseLock)
        {
            if (handedness == Handedness.Left)
            {
                pose = _leftPose;
                valid = _leftValid && _sampleSeq > 0;
            }
            else
            {
                pose = _rightPose;
                valid = _rightValid && _sampleSeq > 0;
            }

            return _sampleSeq > 0;
        }
    }

    public bool TryCopySnapshot(out HighRatePoseSnapshot snapshot)
    {
        lock (_poseLock)
        {
            if (_sampleSeq <= 0)
            {
                snapshot = default;
                return false;
            }

            snapshot = new HighRatePoseSnapshot
            {
                Head = _headPose,
                HeadValid = _headValid,
                Left = _leftPose,
                LeftValid = _leftValid,
                Right = _rightPose,
                RightValid = _rightValid,
                SampleSeq = _sampleSeq,
                OvrTime = _lastOvrTime
            };
        }

        lock (_inputLock)
        {
            snapshot.LeftInput = _leftInput;
            snapshot.RightInput = _rightInput;
            snapshot.InputDevice = _inputDevice;
            snapshot.AppFocused = _appFocused;
        }

        return true;
    }

    private void MaybeLogRates()
    {
        float now = Time.realtimeSinceStartup;
        if (_nextLogRealtime <= 0f)
        {
            _nextLogRealtime = now + 2f;
            return;
        }

        if (now < _nextLogRealtime)
        {
            return;
        }

        int samples = Interlocked.Exchange(ref _logSamples, 0);
        int pubs = Interlocked.Exchange(ref _logPublishes, 0);
        float dt = 2f;
        Debug.Log(
            Tag +
            $"sample={samples / dt:F0}/s publish={pubs / dt:F0}/s " +
            $"targetHz={TrackingData.TeleopSendHz} seq={SampleSeq}");
        _nextLogRealtime = now + 2f;
    }

    public struct HighRatePoseSnapshot
    {
        public Pose Head;
        public bool HeadValid;
        public Pose Left;
        public bool LeftValid;
        public Pose Right;
        public bool RightValid;
        public long SampleSeq;
        public double OvrTime;
        public ControllerInputSnapshot LeftInput;
        public ControllerInputSnapshot RightInput;
        public int InputDevice;
        public bool AppFocused;
    }

    public struct ControllerInputSnapshot
    {
        public float AxisX;
        public float AxisY;
        public bool AxisClick;
        public float Grip;
        public float Trigger;
        public bool PrimaryButton;
        public bool SecondaryButton;
        public bool MenuButton;
    }
}
