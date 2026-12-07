using LitJson;
using UnityEngine;
using Oculus.Interaction.Input;

namespace Robot
{
    public class TrackingData
    {
        public static bool HeadOn { get; private set; }
        public static bool ControllerOn { get; private set; }
        public static bool HandTrackingOn { get; private set; }
        public static BodyMode BodyModeValue { get; private set; }

        /// <summary>
        /// When true with body mode on: also send Meta raw 70/84 as <c>BodyMeta</c>
        /// (<c>source=meta_raw</c>). <c>Body</c> stays Pico-mapped 24 so PC SDK
        /// <c>get_body_joints_pose</c> (hard-capped at 24) keeps working.
        /// </summary>
        public static bool SendMetaRawBody { get; private set; }

        /// <summary>
        /// Teleop publish target for Head / Controller / Hand / Body (Hz panel).
        /// 0 = every Update / sampler tick (uncapped). Body unique rate is still
        /// limited by main-thread Meta IOBT; high-rate packets republish last Body/Hand.
        /// </summary>
        public static int TeleopSendHz { get; private set; } = 200;

        public static void SetTeleopSendHz(int hz)
        {
            TeleopSendHz = Mathf.Max(0, hz);
        }

        private JsonData _bodyTrackingJson = new JsonData();
        private JsonData _bodyMetaJson = new JsonData();
        private JsonData _bodyFootprintJson = new JsonData();
        private JsonData _controllerDataJson = new JsonData();
        private JsonData _leftControllerJson = new JsonData();
        private JsonData _rightControllerJson = new JsonData();
        private JsonData _headJson = new JsonData();

        private JsonData _stateData = new JsonData();
        private JsonData _handData = new JsonData();
        private JsonData _leftHandData = new JsonData();
        private JsonData _rightHandData = new JsonData();

        // Reused buffers to avoid per-frame GC (Pico path reuses JsonData the same way).
        private readonly Pose[] _jointPoseBuffer = new Pose[26];

        // Hand/Body follow TeleopSendHz (TcpHandler gate + high-rate attach).
        // Unchanged Head/Controller are omitted from JSON (Pico B0 style).
        private const string IdentityPoseStr = "0,0,0,0,0,0,1";
        private const string ZeroVaWvaStr = "0,0,0,0,0,0";
        // Quantize for publish gate / omit-unchanged (1 mm / ~0.05 quat unit).
        private const float ContentFpPosScale = 1000f;
        private const float ContentFpRotScale = 2000f;
        private const float ContentFpAxisScale = 100f;

        private bool _handJsonReady;
        private ulong _cachedHandContentFp;
        private double _nextBodySampleUnscaled = -1.0;
        private bool _bodyJsonReady;
        private ulong _cachedBodyContentFp;
        private ulong _lastPublishedHeadFp;
        private ulong _lastPublishedControllerFp;
        private ulong _lastPublishedHandFp;
        private ulong _lastPublishedBodyFp;
        private int _lastPublishedInput = int.MinValue;
        private bool _lastPublishedFocus = true;
        private bool _forceFullPublish = true;

        // Main-thread Hand/Body JSON snapshots for the high-rate publish thread.
        private readonly object _handBodyCacheLock = new object();
        private string _highRateHandJson;
        private string _highRateBodyJson;
        private string _highRateBodyMetaJson;
        private string _highRateBodyFootprintJson;
        private bool _highRateHandReady;
        private bool _highRateBodyReady;

        private QuestBodyTrackingSource _questBodyTrackingSource;

        // Per-side Meta PositionValid edge (Pico: no pose ⇒ no stick).
        private bool _hadValidLeftController;
        private bool _hadValidRightController;
        private bool _leftValidStateInited;
        private bool _rightValidStateInited;
        // Immediate high-rate valid can flicker; require a short hold before edge fires.
        private const float ControllerValidDebounceSeconds = 0.08f;
        private bool _leftValidCandidate;
        private bool _rightValidCandidate;
        private float _leftValidCandidateSince = -1f;
        private float _rightValidCandidateSince = -1f;

        // Lightweight on-device counters (log every ~2s) so probe vs source is debuggable.
        private float _gateLogDeadline;
        private int _gateSamples;
        private int _gatePublishes;
        private int _gateSkips;
        private int _gateHandAttached;

        private QuestTrackingDataSource _questTrackingDataSource;

        public QuestTrackingDataSource questTrackingDataSource
        {
            get
            {
                if (_questTrackingDataSource == null)
                {
                    _questTrackingDataSource = GameObject.FindObjectOfType<QuestTrackingDataSource>();
                }

                return _questTrackingDataSource;
            }
        }

        /// <summary>
        /// Sets whether head tracking is enabled
        /// </summary>
        /// <param name="on">True to enable head tracking, false to disable</param>
        public static void SetHeadOn(bool on)
        {
            HeadOn = on;
        }

        /// <summary>
        /// Sets whether controller tracking is enabled
        /// </summary>
        /// <param name="on">True to enable controller tracking, false to disable</param>
        public static void SetControllerOn(bool on)
        {
            ControllerOn = on;
        }

        /// <summary>
        /// Sets whether hand tracking is enabled
        /// </summary>
        /// <param name="on">True to enable hand tracking, false to disable</param>
        public static void SetHandTrackingOn(bool on)
        {
            HandTrackingOn = on;
        }

        /// <summary>
        /// Sets Meta body mode (None / Upper / Full).
        /// </summary>
        public static void SetBodyMode(BodyMode mode)
        {
            BodyModeValue = mode;
        }

        public static void SetSendMetaRawBody(bool on)
        {
            SendMetaRawBody = on;
        }

        /// <summary>Obsolete alias — prefer <see cref="SetBodyMode"/>.</summary>
        public static void SetTrackingType(BodyMode mode)
        {
            SetBodyMode(mode);
        }

        public static bool HasTracking
        {
            get
            {
                return HeadOn || ControllerOn || HandTrackingOn ||
                       BodyModeValue != BodyMode.None;
            }
        }

        private QuestBodyTrackingSource BodySource
        {
            get
            {
                if (_questBodyTrackingSource == null)
                {
                    _questBodyTrackingSource = QuestBodyTrackingSource.EnsureExists();
                }

                return _questBodyTrackingSource;
            }
        }

        /// <summary>
        /// Clears the unchanged-publish gate so the next Get publishes a full bundle.
        /// Call when SendTrackingData turns on.
        /// </summary>
        public void ResetPublishGate()
        {
            _forceFullPublish = true;
            _handJsonReady = false;
            _bodyJsonReady = false;
            _nextBodySampleUnscaled = -1.0;
            _lastPublishedHeadFp = 0;
            _lastPublishedControllerFp = 0;
            _lastPublishedHandFp = 0;
            _lastPublishedBodyFp = 0;
            _lastPublishedInput = int.MinValue;
            lock (_handBodyCacheLock)
            {
                _highRateHandReady = false;
                _highRateBodyReady = false;
                _highRateHandJson = null;
                _highRateBodyJson = null;
                _highRateBodyMetaJson = null;
            }
        }

        /// <summary>
        /// Main-thread only: refresh Hand/Body caches so the high-rate sampler can attach
        /// them to Head/Controller packets (arriv follows TeleopSendHz; unique ≤ display).
        /// </summary>
        public void RefreshHandBodyCachesForHighRate()
        {
            if (HandTrackingOn)
            {
                _cachedHandContentFp = FillHandJsonData();
                _handJsonReady = true;
                string handJson = _handData.ToJson();
                lock (_handBodyCacheLock)
                {
                    _highRateHandJson = handJson;
                    _highRateHandReady = true;
                }
            }
            else
            {
                _handJsonReady = false;
                lock (_handBodyCacheLock)
                {
                    _highRateHandReady = false;
                    _highRateHandJson = null;
                }
            }

            if (BodyModeValue != BodyMode.None)
            {
                // Sample as often as TeleopSendHz allows on the main thread.
                TryRefreshBodyJson();
                if (_bodyJsonReady)
                {
                    string bodyJson = _bodyTrackingJson.ToJson();
                    string bodyMetaJson = SendMetaRawBody ? _bodyMetaJson.ToJson() : null;
                    string bodyFpJson =
                        _bodyFootprintJson.ContainsKey("v") && (int)_bodyFootprintJson["v"] == 1
                            ? _bodyFootprintJson.ToJson()
                            : null;
                    lock (_handBodyCacheLock)
                    {
                        _highRateBodyJson = bodyJson;
                        _highRateBodyMetaJson = bodyMetaJson;
                        _highRateBodyFootprintJson = bodyFpJson;
                        _highRateBodyReady = true;
                    }
                }
            }
            else
            {
                _bodyJsonReady = false;
                lock (_handBodyCacheLock)
                {
                    _highRateBodyReady = false;
                    _highRateBodyJson = null;
                    _highRateBodyMetaJson = null;
                    _highRateBodyFootprintJson = null;
                }
            }
        }

        /// <summary>
        /// Gathers tracking data into <paramref name="totalData"/>.
        /// Returns false when nothing needs publishing (all enabled sources unchanged).
        /// Unchanged Head/Controller are omitted from the JSON. Hand attaches on each
        /// teleop sample tick (rate is gated by <see cref="TeleopSendHz"/> in TcpHandler).
        /// Pass <paramref name="omitUnchangedSources"/> = false for local recording dumps
        /// that need a full bundle every call.
        /// </summary>
        public bool Get(ref JsonData totalData, bool omitUnchangedSources = true)
        {
            try
            {
                _gateSamples++;
                bool focus = Application.isFocused;
                int inputDevice = GetActiveInputDevice();

                ulong headFp = 0;
                bool headEnabled = HeadOn;
                if (headEnabled)
                {
                    headFp = FillHeadTrackingData();
                }

                ulong controllerFp = 0;
                bool controllerEnabled = ControllerOn;
                if (controllerEnabled)
                {
                    // May ResetPublishGate on PositionValid edge (regain/lose tracking).
                    controllerFp = FillLeftRightControllerJsonData();
                }

                bool handEnabled = HandTrackingOn;
                bool handSampledThisFrame = false;
                if (handEnabled)
                {
                    // Recording + teleop: sample Hand every Get(); TcpHandler throttles teleop Hz.
                    _cachedHandContentFp = FillHandJsonData();
                    _handJsonReady = true;
                    handSampledThisFrame = true;
                }
                else
                {
                    _handJsonReady = false;
                }

                bool bodyEnabled = BodyModeValue != BodyMode.None;
                bool bodySampledThisFrame = false;
                if (bodyEnabled)
                {
                    if (!omitUnchangedSources)
                    {
                        _cachedBodyContentFp = FillBodyJsonData();
                        _bodyJsonReady = true;
                        bodySampledThisFrame = true;
                    }
                    else
                    {
                        bodySampledThisFrame = TryRefreshBodyJson();
                    }
                }
                else
                {
                    _bodyJsonReady = false;
                }

                // Evaluate after controller fill so valid-edge ResetPublishGate applies same frame.
                bool force = _forceFullPublish || !omitUnchangedSources;

                bool includeHead = headEnabled &&
                                   (force || headFp != _lastPublishedHeadFp);
                bool includeController = controllerEnabled &&
                                         (force || controllerFp != _lastPublishedControllerFp);
                // Hand follows the same teleop tick as Head/Controller (TcpHandler Hz gate).
                bool includeHand = handEnabled &&
                                   (handSampledThisFrame || !omitUnchangedSources);
                bool includeBody = bodyEnabled &&
                                   (bodySampledThisFrame || !omitUnchangedSources);
                bool includeMeta = force ||
                                   focus != _lastPublishedFocus ||
                                   inputDevice != _lastPublishedInput;

                if (omitUnchangedSources &&
                    !includeHead && !includeController && !includeHand && !includeBody &&
                    !includeMeta)
                {
                    _gateSkips++;
                    MaybeLogGateStats();
                    return false;
                }

                double predictTime = Time.unscaledTimeAsDouble * 1000000;
                totalData["predictTime"] = predictTime;
                totalData["appState"] = _stateData;
                _stateData["focus"] = focus;
                totalData["timeStampNs"] = Utils.GetCurrentTimestamp();
                totalData["Input"] = inputDevice;

                if (includeHead)
                {
                    totalData["Head"] = _headJson;
                    _lastPublishedHeadFp = headFp;
                }
                else if (totalData.ContainsKey("Head"))
                {
                    totalData.Remove("Head");
                }

                if (includeController)
                {
                    // Pico-style: only sides present in _controllerDataJson are sent.
                    // Empty Controller {} is still published on lose-tracking edges so PC
                    // can drop stale sides; never emit left/right with null pose.
                    totalData["Controller"] = _controllerDataJson;
                    _lastPublishedControllerFp = controllerFp;
                }
                else if (totalData.ContainsKey("Controller"))
                {
                    totalData.Remove("Controller");
                }

                if (includeHand)
                {
                    totalData["Hand"] = _handData;
                    _lastPublishedHandFp = _cachedHandContentFp;
                    _gateHandAttached++;
                }
                else if (totalData.ContainsKey("Hand"))
                {
                    totalData.Remove("Hand");
                }

                if (includeBody)
                {
                    totalData["Body"] = _bodyTrackingJson;
                    _lastPublishedBodyFp = _cachedBodyContentFp;
                    if (_bodyFootprintJson.ContainsKey("v") && (int)_bodyFootprintJson["v"] == 1)
                    {
                        totalData["BodyFootprint"] = _bodyFootprintJson;
                    }
                    else if (totalData.ContainsKey("BodyFootprint"))
                    {
                        totalData.Remove("BodyFootprint");
                    }

                    if (SendMetaRawBody)
                    {
                        totalData["BodyMeta"] = _bodyMetaJson;
                        // Occasional on-device proof that BodyMeta is on the wire.
                        if (Time.frameCount % 180 == 0)
                        {
                            int metaLen = 0;
                            if (_bodyMetaJson.ContainsKey("len"))
                            {
                                metaLen = (int)_bodyMetaJson["len"];
                            }

                            Debug.Log(
                                "[TrackingData] publish Body+BodyMeta metaLen=" + metaLen +
                                " bodySource=" +
                                (_bodyTrackingJson.ContainsKey("source")
                                    ? _bodyTrackingJson["source"].ToString()
                                    : "?") +
                                " frame=" +
                                (_bodyTrackingJson.ContainsKey("frame")
                                    ? _bodyTrackingJson["frame"].ToString()
                                    : "?"));
                        }
                    }
                    else if (totalData.ContainsKey("BodyMeta"))
                    {
                        totalData.Remove("BodyMeta");
                    }

                    // Legacy key from earlier Meta-Raw-in-Body experiment.
                    if (totalData.ContainsKey("BodyPico"))
                    {
                        totalData.Remove("BodyPico");
                    }
                }
                else
                {
                    if (totalData.ContainsKey("Body"))
                    {
                        totalData.Remove("Body");
                    }

                    if (totalData.ContainsKey("BodyMeta"))
                    {
                        totalData.Remove("BodyMeta");
                    }

                    if (totalData.ContainsKey("BodyFootprint"))
                    {
                        totalData.Remove("BodyFootprint");
                    }

                    if (totalData.ContainsKey("BodyPico"))
                    {
                        totalData.Remove("BodyPico");
                    }
                }

                // Quest has no Pico Motion (external tracker SN) path.
                if (totalData.ContainsKey("Motion"))
                {
                    totalData.Remove("Motion");
                }

                _lastPublishedFocus = focus;
                _lastPublishedInput = inputDevice;
                _forceFullPublish = false;
                _gatePublishes++;
                MaybeLogGateStats();
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogError($"TrackingData.Get() failed: {e.StackTrace}");
                if (!totalData.ContainsKey("predictTime"))
                    totalData["predictTime"] = Time.unscaledTimeAsDouble * 1000000;
                if (!totalData.ContainsKey("timeStampNs"))
                    totalData["timeStampNs"] = System.DateTime.UtcNow.Ticks;
                if (!totalData.ContainsKey("Input"))
                    totalData["Input"] = 0;
                _forceFullPublish = true;
                return true;
            }
        }

        /// <returns>True when Body (Pico 24) was rebuilt on this call (follows TeleopSendHz).</returns>
        private bool TryRefreshBodyJson()
        {
            double now = Time.unscaledTimeAsDouble;
            int hz = TeleopSendHz;
            double interval = hz <= 0 ? 0.0 : 1.0 / hz;
            if (!_bodyJsonReady || interval <= 0.0 || now >= _nextBodySampleUnscaled)
            {
                _cachedBodyContentFp = FillBodyJsonData();
                _bodyJsonReady = true;
                _nextBodySampleUnscaled = interval <= 0.0 ? now : now + interval;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Always fill Pico-shaped <c>Body.joints[24]</c> for PC SDK / teleop.
        /// When frame pipeline is on, Body is already robot-frame (skip Z-flip).
        /// Meta Raw on: also fill <c>BodyMeta</c> with Meta 70/84 (<c>source=meta_raw</c>).
        /// </summary>
        private ulong FillBodyJsonData()
        {
            var source = BodySource;
            source.TrySample();
            long tNs = Utils.GetCurrentTimestamp();
            ulong fp = 14695981039346656037UL;
            fp = MixContentFp(fp, (long)BodyModeValue);
            fp = MixContentFp(fp, SendMetaRawBody ? 1L : 0L);
            fp = MixContentFp(fp, source.PicoInRobotFrame ? 1L : 0L);

            // Robot-frame Body already went UnityLH→OpenXR→robot + yaml pipeline.
            bool bodyAlreadyRobot = source.PicoInRobotFrame;
            FillJointArrayJson(
                ref _bodyTrackingJson,
                source.PicoPoses,
                source.PicoValid,
                BodyJointMap.PicoRoleCount,
                tNs,
                ref fp,
                omitVaWva: false,
                convertHandedness: !bodyAlreadyRobot);
            _bodyTrackingJson["len"] = BodyJointMap.PicoRoleCount;
            _bodyTrackingJson["source"] = bodyAlreadyRobot ? "pico24_meta" : "pico24";
            _bodyTrackingJson["frame"] = bodyAlreadyRobot ? "robot" : "openxr";
            if (_bodyTrackingJson.ContainsKey("jointSet"))
            {
                _bodyTrackingJson.Remove("jointSet");
            }

            if (source.FootprintValid)
            {
                var fpPose = source.FootprintPose;
                // Footprint is already robot-frame yaw-only.
                _bodyFootprintJson["p"] = GetPoseStr(fpPose.position, fpPose.rotation);
                _bodyFootprintJson["v"] = 1;
                _bodyFootprintJson["source"] = "meta_bridge";
                _bodyFootprintJson["variant"] = source.FootprintVariant ?? "";
                fp = MixPoseContentFp(fp, fpPose.position, fpPose.rotation);
            }
            else if (_bodyFootprintJson.ContainsKey("v"))
            {
                _bodyFootprintJson["v"] = 0;
                _bodyFootprintJson["p"] = IdentityPoseStr;
            }

            if (SendMetaRawBody)
            {
                // Compact Meta joints (no va/wva) — PC SDK stateJson was only 16KiB;
                // full Body+BodyMeta with va/wva overflows and truncates mid-JSON.
                // BodyMeta stays OpenXR wire (ConvertHandedness) for bridge/calibration.
                FillJointArrayJson(
                    ref _bodyMetaJson,
                    source.MetaPoses,
                    source.MetaValid,
                    source.MetaCount,
                    tNs,
                    ref fp,
                    omitVaWva: true,
                    convertHandedness: true);
                _bodyMetaJson["len"] = source.MetaCount;
                _bodyMetaJson["source"] = "meta_raw";
                _bodyMetaJson["jointSet"] =
                    BodyModeValue == BodyMode.Full ? "FullBody" : "UpperBody";
            }

            return fp;
        }

        private void FillJointArrayJson(
            ref JsonData root,
            Pose[] poses,
            bool[] valid,
            int count,
            long tNs,
            ref ulong fp,
            bool omitVaWva = false,
            bool convertHandedness = true)
        {
            JsonData joints;
            if (root.ContainsKey("joints"))
            {
                joints = root["joints"];
            }
            else
            {
                joints = new JsonData();
                joints.SetJsonType(JsonType.Array);
                root["joints"] = joints;
            }

            // Shrink leftover longer arrays when switching Meta raw → Pico24.
            while (joints.Count > count)
            {
                joints.Remove(joints[joints.Count - 1]);
            }

            for (int i = 0; i < count; i++)
            {
                JsonData joint;
                if (i < joints.Count)
                {
                    joint = joints[i];
                }
                else
                {
                    joint = new JsonData();
                    joints.Add(joint);
                }

                if (valid != null && i < valid.Length && valid[i] &&
                    poses != null && i < poses.Length)
                {
                    var position = poses[i].position;
                    var rotation = poses[i].rotation;
                    if (convertHandedness)
                    {
                        ConvertHandedness(ref position, ref rotation);
                    }

                    joint["p"] = GetPoseStr(position, rotation);
                    joint["v"] = 1;
                    fp = MixPoseContentFp(fp, position, rotation);
                }
                else
                {
                    joint["p"] = IdentityPoseStr;
                    joint["v"] = 0;
                    fp = MixContentFp(fp, 0L);
                }

                joint["t"] = tNs;
                joint["i"] = i;
                if (omitVaWva)
                {
                    if (joint.ContainsKey("va"))
                    {
                        joint.Remove("va");
                    }

                    if (joint.ContainsKey("wva"))
                    {
                        joint.Remove("wva");
                    }
                }
                else
                {
                    joint["va"] = ZeroVaWvaStr;
                    joint["wva"] = ZeroVaWvaStr;
                }
            }
        }

        private void MaybeLogGateStats()
        {
            float t = Time.unscaledTime;
            if (_gateLogDeadline <= 0f)
            {
                _gateLogDeadline = t + 2f;
                return;
            }

            if (t < _gateLogDeadline)
            {
                return;
            }

            float dt = Mathf.Max(0.001f, 2f);
            Debug.Log(
                $"[TrackingGate] samples={_gateSamples / dt:F0}/s publish={_gatePublishes / dt:F0}/s " +
                $"skip={_gateSkips / dt:F0}/s handAttach={_gateHandAttached / dt:F0}/s " +
                $"(teleopHz={TeleopSendHz}; omit unchanged Head/Controller)");
            _gateSamples = 0;
            _gatePublishes = 0;
            _gateSkips = 0;
            _gateHandAttached = 0;
            _gateLogDeadline = t + 2f;
        }

        private static ulong MixContentFp(ulong fp, long value)
        {
            return MixContentFp(fp, unchecked((ulong)value));
        }

        private static ulong MixContentFp(ulong fp, ulong value)
        {
            unchecked
            {
                fp ^= value;
                fp *= 1099511628211UL; // FNV prime
                return fp;
            }
        }

        private static ulong MixPoseContentFp(ulong fp, Vector3 position, Quaternion rotation)
        {
            fp = MixContentFp(fp, (long)(position.x * ContentFpPosScale));
            fp = MixContentFp(fp, (long)(position.y * ContentFpPosScale));
            fp = MixContentFp(fp, (long)(position.z * ContentFpPosScale));
            fp = MixContentFp(fp, (long)(rotation.x * ContentFpRotScale));
            fp = MixContentFp(fp, (long)(rotation.y * ContentFpRotScale));
            fp = MixContentFp(fp, (long)(rotation.z * ContentFpRotScale));
            fp = MixContentFp(fp, (long)(rotation.w * ContentFpRotScale));
            return fp;
        }
        
        /// <summary>
        /// Converts coordinate system handedness by flipping Z-axis and adjusting rotation
        /// Unity uses left-handed coordinates, but output needs right-handed coordinates,
        /// but the output needs to match PICO's right-handed (the same as OpenXR and Robot) system.
        /// This method can convert left-handed coordinates to right-handed, and vice versa.
        /// </summary>
        /// <param name="position">Position vector to convert</param>
        /// <param name="rotation">Rotation quaternion to convert</param>
        void ConvertHandedness(ref Vector3 position, ref Quaternion rotation)
        {
            position.z *= -1;
            rotation.z *= -1;
            rotation.w *= -1;
        }

        /// <summary>
        /// Fills head JSON and returns a quantized content fingerprint contribution.
        /// </summary>
        private ulong FillHeadTrackingData()
        {
            ulong fp = 14695981039346656037UL;
            var (valid, pose) = questTrackingDataSource.GetHeadsetPose();
            if (valid)
            {
                var position = pose.position;
                var rotation = pose.rotation;
                ConvertHandedness(ref position, ref rotation);
                _headJson["pose"] = GetPoseStr(position, rotation);
                _headJson["status"] = 3; // Match PICO
                fp = MixPoseContentFp(fp, position, rotation);
                fp = MixContentFp(fp, 3);
            }
            else
            {
                _headJson["status"] = 0;
                fp = MixContentFp(fp, 0);
            }

            return fp;
        }

        /// <summary>
        /// Gets the currently active input device type
        /// </summary>
        /// <returns>Integer representing the active input device</returns>
        private int GetActiveInputDevice()
        {
            return questTrackingDataSource.GetActiveInputDevice();
        }

        /// <summary>
        /// Fills one controller side only when Meta PositionValid (pose string always present).
        /// Invalid sides are omitted from Controller JSON (Pico: no data ⇒ do not send;
        /// never emit null pose — fa-py requires pose string).
        /// </summary>
        private ulong FillControllerJson(Handedness handedness, ref JsonData json)
        {
            ulong fp = FillControllerButtons(handedness, ref json);
            Pose pose = questTrackingDataSource.GetControllerPose(handedness);
            var position = pose.position;
            var rotation = pose.rotation;
            ConvertHandedness(ref position, ref rotation);
            json["pose"] = GetPoseStr(position, rotation);
            // Drop Quest-only status if a prior build added it (keep Pico-shaped payload).
            if (json.ContainsKey("status"))
            {
                json.Remove("status");
            }

            fp = MixPoseContentFp(fp, position, rotation);
            return fp;
        }

        /// <summary>
        /// Main-thread only. High-rate teleop skips <see cref="Get"/>, so call this each
        /// frame while the Immediate sampler owns Head/Controller publishing.
        /// </summary>
        public void PollControllerValidEdgesForHighRate()
        {
            if (!ControllerOn || questTrackingDataSource == null)
            {
                return;
            }

            HandleControllerValidEdge(
                Handedness.Left, questTrackingDataSource.IsControllerActive(Handedness.Left));
            HandleControllerValidEdge(
                Handedness.Right, questTrackingDataSource.IsControllerActive(Handedness.Right));
        }

        private void HandleControllerValidEdge(Handedness handedness, bool valid)
        {
            bool isLeft = handedness == Handedness.Left;
            bool inited = isLeft ? _leftValidStateInited : _rightValidStateInited;
            if (!inited)
            {
                if (isLeft)
                {
                    _hadValidLeftController = valid;
                    _leftValidCandidate = valid;
                    _leftValidCandidateSince = Time.unscaledTime;
                    _leftValidStateInited = true;
                }
                else
                {
                    _hadValidRightController = valid;
                    _rightValidCandidate = valid;
                    _rightValidCandidateSince = Time.unscaledTime;
                    _rightValidStateInited = true;
                }

                return;
            }

            // Debounce raw valid so Immediate flicker does not spam gate reset / haptic.
            if (isLeft)
            {
                if (valid != _leftValidCandidate)
                {
                    _leftValidCandidate = valid;
                    _leftValidCandidateSince = Time.unscaledTime;
                    return;
                }

                if (Time.unscaledTime - _leftValidCandidateSince < ControllerValidDebounceSeconds)
                {
                    return;
                }
            }
            else
            {
                if (valid != _rightValidCandidate)
                {
                    _rightValidCandidate = valid;
                    _rightValidCandidateSince = Time.unscaledTime;
                    return;
                }

                if (Time.unscaledTime - _rightValidCandidateSince < ControllerValidDebounceSeconds)
                {
                    return;
                }
            }

            bool wasValid = isLeft ? _hadValidLeftController : _hadValidRightController;
            if (wasValid == valid)
            {
                return;
            }

            // Force a Tracking packet on lose/regain so PC drops or refreshes that side.
            ResetPublishGate();

            if (!wasValid && valid && questTrackingDataSource != null)
            {
                // Auto-resume live pose/stick publish without Connect/Reconnect.
                questTrackingDataSource.PulseRecoverHaptic(handedness);
            }

            if (isLeft)
            {
                _hadValidLeftController = valid;
            }
            else
            {
                _hadValidRightController = valid;
            }
        }

        /// <summary>
        /// Builds Controller left/right. Invalid side keys are removed (not sent as null/empty pose).
        /// If both invalid, Controller object is empty and Get() still may publish on edge via gate.
        /// </summary>
        private ulong FillLeftRightControllerJsonData()
        {
            ulong fp = 14695981039346656037UL;

            bool leftValid = questTrackingDataSource != null &&
                             questTrackingDataSource.IsControllerActive(Handedness.Left);
            HandleControllerValidEdge(Handedness.Left, leftValid);
            if (leftValid)
            {
                fp = MixContentFp(fp, FillControllerJson(Handedness.Left, ref _leftControllerJson));
                _controllerDataJson["left"] = _leftControllerJson;
            }
            else
            {
                if (_controllerDataJson.ContainsKey("left"))
                {
                    _controllerDataJson.Remove("left");
                }

                fp = MixContentFp(fp, 1L); // absent left
            }

            bool rightValid = questTrackingDataSource != null &&
                              questTrackingDataSource.IsControllerActive(Handedness.Right);
            HandleControllerValidEdge(Handedness.Right, rightValid);
            if (rightValid)
            {
                fp = MixContentFp(fp, FillControllerJson(Handedness.Right, ref _rightControllerJson));
                _controllerDataJson["right"] = _rightControllerJson;
            }
            else
            {
                if (_controllerDataJson.ContainsKey("right"))
                {
                    _controllerDataJson.Remove("right");
                }

                fp = MixContentFp(fp, 2L); // absent right
            }

            return fp;
        }

        /// <summary>
        /// Meta Quest thumbstick/buttons via OVRInput raw LTouch/RThumbstick masks.
        /// Avoids Interaction ControllerInput (extra frame latency) and Unity XR InputDevice
        /// (can bind the wrong node when hand tracking is on).
        ///
        /// Same Pico / PROTOCOL basis: axisX = left/right (right+), axisY = forward/back (forward+).
        /// PC wrapper negates Y; Z+Yaw mode then uses axisX→yaw, axisY→Z.
        /// </summary>
        private static ulong FillControllerButtons(Handedness handedness, ref JsonData json)
        {
            bool isLeft = handedness == Handedness.Left;
            var controllerMask = isLeft ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
            var rawAxis = isLeft ? OVRInput.RawAxis2D.LThumbstick : OVRInput.RawAxis2D.RThumbstick;
            var rawClick = isLeft ? OVRInput.RawButton.LThumbstick : OVRInput.RawButton.RThumbstick;
            var rawGrip = isLeft ? OVRInput.RawAxis1D.LHandTrigger : OVRInput.RawAxis1D.RHandTrigger;
            var rawTrigger = isLeft ? OVRInput.RawAxis1D.LIndexTrigger : OVRInput.RawAxis1D.RIndexTrigger;
            // Touch face buttons: left X/Y, right A/B.
            var rawPrimary = isLeft ? OVRInput.RawButton.X : OVRInput.RawButton.A;
            var rawSecondary = isLeft ? OVRInput.RawButton.Y : OVRInput.RawButton.B;
            var rawMenu = isLeft ? OVRInput.RawButton.Start : OVRInput.RawButton.None;

            Vector2 axis2D = OVRInput.Get(rawAxis, controllerMask);
            bool axisClick = OVRInput.Get(rawClick, controllerMask);
            float grip = OVRInput.Get(rawGrip, controllerMask);
            float trigger = OVRInput.Get(rawTrigger, controllerMask);
            bool primary = OVRInput.Get(rawPrimary, controllerMask);
            bool secondary = OVRInput.Get(rawSecondary, controllerMask);
            bool menu = rawMenu != OVRInput.RawButton.None && OVRInput.Get(rawMenu, controllerMask);

            json["axisX"] = axis2D.x;
            json["axisY"] = axis2D.y;
            json["axisClick"] = axisClick;
            json["grip"] = grip;
            json["trigger"] = trigger;
            json["primaryButton"] = primary;
            json["secondaryButton"] = secondary;
            json["menuButton"] = menu;

            ulong fp = 14695981039346656037UL;
            fp = MixContentFp(fp, (long)(axis2D.x * ContentFpAxisScale));
            fp = MixContentFp(fp, (long)(axis2D.y * ContentFpAxisScale));
            fp = MixContentFp(fp, axisClick ? 1L : 0L);
            fp = MixContentFp(fp, (long)(grip * ContentFpAxisScale));
            fp = MixContentFp(fp, (long)(trigger * ContentFpAxisScale));
            fp = MixContentFp(fp, primary ? 1L : 0L);
            fp = MixContentFp(fp, secondary ? 1L : 0L);
            fp = MixContentFp(fp, menu ? 1L : 0L);
            return fp;
        }

        /// <summary>
        /// Rebuilds both hands' joint JSON; returns a quantized fingerprint of joints/active.
        /// </summary>
        private ulong FillHandJsonData()
        {
            ulong fp = 14695981039346656037UL;
            fp = MixContentFp(fp, FillOVRHandTrackingData(Handedness.Left, ref _leftHandData));
            _handData["leftHand"] = _leftHandData;

            fp = MixContentFp(fp, FillOVRHandTrackingData(Handedness.Right, ref _rightHandData));
            _handData["rightHand"] = _rightHandData;
            return fp;
        }

        /// <summary>
        /// Gets hand tracking data for a specific hand using OVR hand tracking system
        /// </summary>
        private ulong FillOVRHandTrackingData(Handedness handedness, ref JsonData json)
        {
            var isActive = questTrackingDataSource.IsHandTrackingActive(handedness);

            json["isActive"] = isActive ? 1U : 0U;
            json["count"] = 26; // Total number of bones
            json["scale"] = 1.0f;

            JsonData jointLocationsJson;
            if (json.ContainsKey("HandJointLocations"))
            {
                jointLocationsJson = json["HandJointLocations"];
            }
            else
            {
                jointLocationsJson = new JsonData();
                jointLocationsJson.SetJsonType(JsonType.Array);
                json["HandJointLocations"] = jointLocationsJson;
            }

            questTrackingDataSource.GetJoints(handedness, _jointPoseBuffer);
            float status = isActive ? 15.0f : 0.0f;

            ulong fp = 14695981039346656037UL;
            fp = MixContentFp(fp, isActive ? 1L : 0L);

            for (int i = 0; i < _jointPoseBuffer.Length; i++)
            {
                JsonData jointJson;
                if (i < jointLocationsJson.Count)
                {
                    jointJson = jointLocationsJson[i];
                }
                else
                {
                    jointJson = new JsonData();
                    jointLocationsJson.Add(jointJson);
                }

                var position = _jointPoseBuffer[i].position;
                var rotation = _jointPoseBuffer[i].rotation;
                ConvertHandedness(ref position, ref rotation);

                jointJson["p"] = GetPoseStr(position, rotation);
                jointJson["s"] = status;
                // Comply with PICO 4U output
                jointJson["r"] = 0.0f;

                fp = MixPoseContentFp(fp, position, rotation);
            }

            return fp;
        }

        // /// <summary>
        // /// Maps OVRPlugin hand status to OpenXR-compatible status flags
        // /// </summary>
        // private uint GetOVRTrackingStatus(OVRPlugin.HandStatus handStatus)
        // {
        //     uint status = 0;
        //
        //     // Bit layout (semantic mapping based on HandLocationStatus):
        //     // Bit 0: Position valid           => 0x01
        //     // Bit 1: Position tracked         => 0x02
        //     // Bit 2: Orientation valid        => 0x04
        //     // Bit 3: Orientation tracked      => 0x08
        //
        //     if (handStatus == OVRPlugin.HandStatus.HandTracked)
        //     {
        //         status |= 0x01; // Position valid
        //         status |= 0x02; // Position tracked
        //         status |= 0x04; // Orientation valid
        //         status |= 0x08; // Orientation tracked
        //     }
        //
        //     return status;
        // }

        // /// <summary>
        // /// Provides default radius values for OVRPlugin bone types
        // /// </summary>
        // private float GetDefaultJointRadiusForOVRBone(OVRPlugin.BoneId boneId)
        // {
        //     // Default radii based on typical hand joint sizes (in meters)
        //     switch (boneId)
        //     {
        //         case OVRPlugin.BoneId.Hand_WristRoot:
        //             return 0.025f;
        //
        //         // Thumb joints
        //         case OVRPlugin.BoneId.Hand_Thumb0:
        //         case OVRPlugin.BoneId.Hand_Thumb1:
        //         case OVRPlugin.BoneId.Hand_Thumb2:
        //         case OVRPlugin.BoneId.Hand_Thumb3:
        //             return 0.012f;
        //
        //         // Index finger joints
        //         case OVRPlugin.BoneId.Hand_Index1:
        //         case OVRPlugin.BoneId.Hand_Index2:
        //         case OVRPlugin.BoneId.Hand_Index3:
        //             return 0.008f;
        //
        //         // Middle finger joints
        //         case OVRPlugin.BoneId.Hand_Middle1:
        //         case OVRPlugin.BoneId.Hand_Middle2:
        //         case OVRPlugin.BoneId.Hand_Middle3:
        //             return 0.008f;
        //
        //         // Ring finger joints
        //         case OVRPlugin.BoneId.Hand_Ring1:
        //         case OVRPlugin.BoneId.Hand_Ring2:
        //         case OVRPlugin.BoneId.Hand_Ring3:
        //             return 0.007f;
        //
        //         // Little finger joints
        //         case OVRPlugin.BoneId.Hand_Pinky0:
        //         case OVRPlugin.BoneId.Hand_Pinky1:
        //         case OVRPlugin.BoneId.Hand_Pinky2:
        //         case OVRPlugin.BoneId.Hand_Pinky3:
        //             return 0.006f;
        //
        //         default:
        //             return 0.01f; // Generic default
        //     }
        // }

        // /// <summary>
        // /// Provides default radius values for different joint types based on OpenXR recommendations
        // /// </summary>
        // private float GetDefaultJointRadius(XRHandJointID jointID)
        // {
        //     // Default radii based on typical hand joint sizes (in meters)
        //     switch (jointID)
        //     {
        //         case XRHandJointID.Wrist:
        //             return 0.025f;
        //         case XRHandJointID.Palm:
        //             return 0.03f;
        //
        //         // Thumb joints
        //         case XRHandJointID.ThumbMetacarpal:
        //         case XRHandJointID.ThumbProximal:
        //         case XRHandJointID.ThumbDistal:
        //         case XRHandJointID.ThumbTip:
        //             return 0.012f;
        //
        //         // Index finger joints
        //         case XRHandJointID.IndexMetacarpal:
        //         case XRHandJointID.IndexProximal:
        //         case XRHandJointID.IndexIntermediate:
        //         case XRHandJointID.IndexDistal:
        //         case XRHandJointID.IndexTip:
        //             return 0.008f;
        //
        //         // Middle finger joints
        //         case XRHandJointID.MiddleMetacarpal:
        //         case XRHandJointID.MiddleProximal:
        //         case XRHandJointID.MiddleIntermediate:
        //         case XRHandJointID.MiddleDistal:
        //         case XRHandJointID.MiddleTip:
        //             return 0.008f;
        //
        //         // Ring finger joints
        //         case XRHandJointID.RingMetacarpal:
        //         case XRHandJointID.RingProximal:
        //         case XRHandJointID.RingIntermediate:
        //         case XRHandJointID.RingDistal:
        //         case XRHandJointID.RingTip:
        //             return 0.007f;
        //
        //         // Little finger joints
        //         case XRHandJointID.LittleMetacarpal:
        //         case XRHandJointID.LittleProximal:
        //         case XRHandJointID.LittleIntermediate:
        //         case XRHandJointID.LittleDistal:
        //         case XRHandJointID.LittleTip:
        //             return 0.006f;
        //
        //         default:
        //             return 0.01f; // Generic default
        //     }
        // }


        /// <summary>
        /// Converts position and rotation data into a comma-separated string format
        /// </summary>
        /// <param name="position">3D position vector</param>
        /// <param name="rotation">Rotation quaternion</param>
        /// <returns>String representation of pose in format: x,y,z,qx,qy,qz,qw</returns>
        private static string GetPoseStr(Vector3 position, Quaternion rotation)
        {
            return position.x.ToString("R") + "," + position.y.ToString("R") + "," + position.z.ToString("R") + "," +
                   rotation.x.ToString("R") + "," + rotation.y.ToString("R") + "," + rotation.z.ToString("R") + "," +
                   rotation.w.ToString("R");
        }

        /// <summary>
        /// Thread-safe Tracking.value JSON from the high-rate Immediate sampler.
        /// Attaches last main-thread Hand/Body snapshots when available so they keep
        /// publishing at TeleopSendHz (unique still ≤ display / IOBT).
        /// </summary>
        public bool TryBuildHighRateTrackingJson(out string trackingValueJson)
        {
            trackingValueJson = null;
            var sampler = QuestHighRateTrackingSampler.Instance;
            if (sampler == null ||
                !sampler.TryCopySnapshot(out QuestHighRateTrackingSampler.HighRatePoseSnapshot snap))
            {
                return false;
            }

            if (!HeadOn && !ControllerOn)
            {
                return false;
            }

            string handJson = null;
            string bodyJson = null;
            string bodyMetaJson = null;
            string bodyFootprintJson = null;
            bool attachHand;
            bool attachBody;
            lock (_handBodyCacheLock)
            {
                attachHand = HandTrackingOn && _highRateHandReady && !string.IsNullOrEmpty(_highRateHandJson);
                attachBody = BodyModeValue != BodyMode.None && _highRateBodyReady &&
                             !string.IsNullOrEmpty(_highRateBodyJson);
                if (attachHand)
                {
                    handJson = _highRateHandJson;
                }

                if (attachBody)
                {
                    bodyJson = _highRateBodyJson;
                    bodyMetaJson = _highRateBodyMetaJson;
                    bodyFootprintJson = _highRateBodyFootprintJson;
                }
            }

            try
            {
                var total = new JsonData();
                total.SetJsonType(JsonType.Object);
                total["predictTime"] = Time.realtimeSinceStartupAsDouble * 1e6;
                total["timeStampNs"] = Utils.GetCurrentTimestamp();
                total["Input"] = snap.InputDevice;

                var appState = new JsonData();
                appState.SetJsonType(JsonType.Object);
                appState["focus"] = snap.AppFocused;
                total["appState"] = appState;

                if (HeadOn)
                {
                    var head = new JsonData();
                    head.SetJsonType(JsonType.Object);
                    if (snap.HeadValid)
                    {
                        Vector3 p = snap.Head.position;
                        Quaternion r = snap.Head.rotation;
                        ConvertHandedness(ref p, ref r);
                        head["pose"] = GetPoseStr(p, r);
                        head["status"] = 3;
                    }
                    else
                    {
                        head["status"] = 0;
                    }

                    total["Head"] = head;
                }

                if (ControllerOn)
                {
                    var controller = new JsonData();
                    controller.SetJsonType(JsonType.Object);
                    if (snap.LeftValid)
                    {
                        controller["left"] = BuildHighRateControllerSide(snap.Left, snap.LeftInput);
                    }

                    if (snap.RightValid)
                    {
                        controller["right"] = BuildHighRateControllerSide(snap.Right, snap.RightInput);
                    }

                    total["Controller"] = controller;
                }

                if (attachHand)
                {
                    total["Hand"] = JsonMapper.ToObject(handJson);
                }

                if (attachBody)
                {
                    total["Body"] = JsonMapper.ToObject(bodyJson);
                    if (!string.IsNullOrEmpty(bodyMetaJson))
                    {
                        total["BodyMeta"] = JsonMapper.ToObject(bodyMetaJson);
                    }

                    if (!string.IsNullOrEmpty(bodyFootprintJson))
                    {
                        total["BodyFootprint"] = JsonMapper.ToObject(bodyFootprintJson);
                    }
                }

                trackingValueJson = total.ToJson();
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[TrackingData] TryBuildHighRateTrackingJson failed: " + e.Message);
                return false;
            }
        }

        private JsonData BuildHighRateControllerSide(
            Pose pose, QuestHighRateTrackingSampler.ControllerInputSnapshot input)
        {
            var json = new JsonData();
            json.SetJsonType(JsonType.Object);
            json["axisX"] = input.AxisX;
            json["axisY"] = input.AxisY;
            json["axisClick"] = input.AxisClick;
            json["grip"] = input.Grip;
            json["trigger"] = input.Trigger;
            json["primaryButton"] = input.PrimaryButton;
            json["secondaryButton"] = input.SecondaryButton;
            json["menuButton"] = input.MenuButton;

            Vector3 p = pose.position;
            Quaternion r = pose.rotation;
            ConvertHandedness(ref p, ref r);
            json["pose"] = GetPoseStr(p, r);
            return json;
        }

        public enum HandMode
        {
            Non = 0,
            Controller = 1,
            Hand = 2
        }

        /// <summary>
        /// Meta body tracking mode. Dropdown: None / Upper / Full.
        /// Body JSON is always Pico 24; Meta Raw toggle also sends Meta 70/84 as BodyMeta.
        /// </summary>
        public enum BodyMode
        {
            None = 0,
            Upper = 1,
            Full = 2
        }

        /// <summary>Obsolete alias for <see cref="BodyMode"/> (dropdown indices).</summary>
        public enum TrackingType
        {
            None = 0,
            Upper = 1,
            Full = 2
        }
    }
}