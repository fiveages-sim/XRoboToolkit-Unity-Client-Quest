using System;
using System.Collections.Generic;
using System.Net;
using Robot;
using Robot.Conf;
// using Unity.XR.PICO.TOBSupport;
// using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.Android;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;
using UnityEngine.UI;

public class UIOperate : MonoBehaviour
{
    /// <summary>
    /// Quest wired path via PC-side <c>adb reverse tcp:63901 tcp:63901</c>.
    /// Loopback never changes; only the reverse mapping can drop after unplug/reboot.
    /// </summary>
    private const string UsbLoopbackAddress = "127.0.0.1";
    private const string PreferUsbPrefsKey = "UIOperate.PreferUsb";
    private const float AutoConnectRetrySeconds = 2.0f;

    public Text SN;
    public Text LocalIP;
    public Text TargetIP;
    public Text TrackNum;
    public Toggle HeadTog;
    public Toggle ControllerTog;
    public Toggle HandTrackingTog;
    public Toggle SendTog;
    public Toggle AcontrolerTog;
    public Dropdown bodyModeDrop;
    public TcpHandler TcpHandler;
    public Text BodyInfo;
    public Toggle HighAccuracy;
    [Tooltip("Scene toggle under Body/Accuracy (MetaRawBody). Also sends BodyMeta 70/84; Body stays Pico24.")]
    public Toggle MetaRawBodyTog;
    public Text Version;
    public Button ReconnectBtn;
    public Toggle NetshareTog;

    public GameObject Simulator;
    public GameObject CameraObj;
    public GameObject IpInputDialog;
    public GameObject ExtDevPanel;
    public InputActionProperty SendDataAction;

    [Space(30)][Header("Refactoring")] public VideoSourceManager videoSource;
    public VideoSourceConfigManager sourceConfig => videoSource.videoSourceConfigManager;

    public Dropdown videoSourceDropdown;

    private float _nextAutoConnectTime;
    private int _teleopHz = TrackingHzControls.DefaultHz;
    private TrackingHzControls _hzControls;

    /// <summary>True when Prefer USB (adb reverse) is checked.</summary>
    public bool PreferUsbEnabled => NetshareTog != null && NetshareTog.isOn;

    // Start is called before the first frame update
    private void Awake()
    {
#if UNITY_EDITOR
        if (Simulator != null)
        {
            Simulator.SetActive(true);
        }
#endif
        // ReconnectBtn.gameObject.SetActive(false);

        if (bodyModeDrop != null)
        {
            bodyModeDrop.onValueChanged.AddListener(OnBodyModeDrop);
        }

        HeadTog.onValueChanged.AddListener(OnHeadTog);
        ControllerTog.onValueChanged.AddListener(OnControllerTog);
        HandTrackingTog.onValueChanged.AddListener(OnHandTrackingTog);

        SendTog.onValueChanged.AddListener(OnSendTog);
        Version.text = "v: " + Application.version;
        if (HighAccuracy != null)
        {
            // Always visible; only meaningful when Body mode is Upper/Full.
            HighAccuracy.gameObject.SetActive(true);
            if (HighAccuracy.transform.parent != null)
            {
                HighAccuracy.transform.parent.gameObject.SetActive(true);
            }

            HighAccuracy.onValueChanged.AddListener(OnHighAccuracy);
            RefreshHighAccuracyInteractable();
        }

        if (MetaRawBodyTog != null)
        {
            MetaRawBodyTog.onValueChanged.AddListener(OnMetaRawBodyTog);
            TrackingData.SetSendMetaRawBody(MetaRawBodyTog.isOn);
            RefreshMetaRawInteractable();
        }
        else
        {
            Debug.LogWarning(
                "[UIOperate] MetaRawBodyTog is not assigned in the scene. " +
                "Assign Accuracy/MetaRawBody in the Inspector.");
        }

        ReconnectBtn.onClick.AddListener(OnReconnectBtn);

        // Prefer USB (adb reverse): always available on Quest (unlike Pico enterprise tether).
        if (NetshareTog != null)
        {
            NetshareTog.gameObject.SetActive(true);
            bool preferUsb = PlayerPrefs.GetInt(PreferUsbPrefsKey, 0) == 1;
            NetshareTog.SetIsOnWithoutNotify(preferUsb);
            NetshareTog.onValueChanged.AddListener(OnNetShareTog);
            if (preferUsb)
            {
                _nextAutoConnectTime = 0f;
            }
        }

        // Bypass getting sn via enterprise service to enable data transport
        SetDeviceSN("TestDevice");
        // bool intEnterprise = PXR_Enterprise.InitEnterpriseService();
        // Debug.Log("---InitEnterpriseService :" + intEnterprise);
        // PXR_Enterprise.BindEnterpriseService(OnBindEnterpriseService);

        // if (CameraObj != null)
        // {
        //     CameraObj.SetActive(false);
        // }

        AndroidProxy.CallBack += OnAndroidCallBack;
#if UNITY_EDITOR
        SetDeviceSN("TestDevice");
#endif
        // Refactoring
        sourceConfig.OnInitialized += OnSourceConfigOnOnInitialized;
        // Initialize video source configuration
        sourceConfig.Initialize();

        // Enable SendDataAction for Quest controllers
        if (SendDataAction != null)
        {
            SendDataAction.action.Enable();
            Debug.Log("SendDataAction enabled successfully");
        }
        else
        {
            Debug.LogWarning("SendDataAction.action is null - input action not properly configured");
        }

        // Body row: only disable LayoutGroups so Edit-mode Pos/Size match Play.
        ApplyBodyRowLayoutFix();

        // TrackingPanel title: − / + teleop Hz (0–1000 step 50, default 200) → Head/Controller/Hand/Body.
        ApplyTrackingHzControls();
        TrackingData.SetTeleopSendHz(_teleopHz);
        // Pico-style Immediate pose sample thread (can exceed display refresh).
        QuestHighRateTrackingSampler.EnsureExists();
        ApplyDisplayFrequency(_teleopHz);

        // Apply initial body dropdown (None / Upper / Full).
        if (bodyModeDrop != null)
        {
            UpdateBodyTracking();
        }
    }

    private void ApplyBodyRowLayoutFix()
    {
        // Toggles lives under TrackingPanel in Main.unity.
        Transform toggles = null;
        if (bodyModeDrop != null)
        {
            // bodyModeDrop → … → Mode → Panel → Body → Toggles
            Transform t = bodyModeDrop.transform;
            while (t != null)
            {
                if (t.name == "Toggles")
                {
                    toggles = t;
                    break;
                }

                t = t.parent;
            }
        }

        if (toggles == null)
        {
            var panel = GameObject.Find("TrackingPanel");
            if (panel != null)
            {
                toggles = panel.transform.Find("Toggles");
            }
        }

        BodyRowLayoutFix.Apply(toggles);
    }

    private void ApplyTrackingHzControls()
    {
        Transform title = null;
        var panel = GameObject.Find("TrackingPanel");
        if (panel != null)
        {
            title = panel.transform.Find("Title");
        }

        _hzControls = TrackingHzControls.EnsureOnTitle(title, OnTeleopHzChanged);
        if (_hzControls != null)
        {
            _teleopHz = _hzControls.CurrentHz;
        }
    }

    private void OnTeleopHzChanged(int hz)
    {
        _teleopHz = hz;
        TrackingData.SetTeleopSendHz(_teleopHz);
        if (TcpHandler != null)
        {
            TcpHandler.ResetTrackingPublishGate();
        }

        ApplyDisplayFrequency(_teleopHz);
    }

    /// <summary>
    /// Wires Hz panel → <see cref="TrackingData.TeleopSendHz"/> (Head/Controller/Hand/Body)
    /// and raises Unity/XR tick ceiling. Display refresh may still top out at device max;
    /// that no longer caps the teleop send target.
    /// </summary>
    private static void ApplyDisplayFrequency(float preferredHz)
    {
        QualitySettings.vSyncCount = 0;
        TrackingData.SetTeleopSendHz(Mathf.RoundToInt(preferredHz));

        // 0 = every Update (uncapped teleop + uncapped targetFrameRate).
        if (preferredHz <= 0.1f)
        {
            Application.targetFrameRate = -1;
            Debug.Log("Teleop Hz set to 0 (send every Update, targetFrameRate uncapped).");
            LogWindow.Info("Teleop Hz: 0 (uncapped)");
            return;
        }

        float[] available = null;
        try
        {
            available = OVRPlugin.systemDisplayFrequenciesAvailable;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"OVRPlugin.systemDisplayFrequenciesAvailable failed: {e.Message}");
        }

        // Pick highest available display ≤ preferred, else highest overall (no 120 hard cap
        // on teleop — only on what the headset can refresh).
        float selected = preferredHz;
        if (available != null && available.Length > 0)
        {
            selected = available[0];
            float bestAtOrBelow = -1f;
            float bestOverall = available[0];
            for (int i = 0; i < available.Length; i++)
            {
                float hz = available[i];
                if (hz > bestOverall)
                {
                    bestOverall = hz;
                }

                if (hz <= preferredHz + 0.1f && hz > bestAtOrBelow)
                {
                    bestAtOrBelow = hz;
                }
            }

            selected = bestAtOrBelow > 0f ? bestAtOrBelow : bestOverall;
            Debug.Log(
                $"Display frequencies available=[{string.Join(", ", available)}], " +
                $"teleopPreferred={preferredHz}, displaySelected={selected}");
        }
        else
        {
            Debug.LogWarning(
                $"No OVR display frequencies reported; targetFrameRate={preferredHz} only.");
        }

        try
        {
            OVRPlugin.systemDisplayFrequency = selected;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"OVRPlugin.systemDisplayFrequency set failed: {e.Message}");
        }

        // Do not clamp Unity loop to 120 — follow Hz panel (device may still sync lower).
        Application.targetFrameRate = Mathf.RoundToInt(preferredHz);

        float actual = selected;
        try
        {
            actual = OVRPlugin.systemDisplayFrequency;
        }
        catch
        {
            // ignore
        }

        string availStr = available != null && available.Length > 0
            ? string.Join("/", available)
            : "n/a";
        Debug.Log(
            $"Applied teleopSendHz={preferredHz}, headsetDisplay≈{actual} Hz " +
            $"(OVR available={availStr}), targetFrameRate={Application.targetFrameRate}. " +
            "display=120 is Quest headset refresh max from OVRPlugin, not an app teleop clamp.");
        // Log panel: keep teleop vs headset display distinct so "display=120" is not mistaken
        // for a send-rate cap. Quest typically only exposes ≤120 Hz display modes.
        LogWindow.Info(
            $"Teleop send={preferredHz:F0}Hz | headset display={actual:F0}Hz " +
            $"(OVR offers [{availStr}]; not an app 120 cap)");
    }

    private void OnSourceConfigOnOnInitialized()
    {
        // Update videoSourceDropdown options
        print("OnSourceConfigOnOnInitialized");
        videoSourceDropdown.ClearOptions();
        videoSourceDropdown.AddOptions(sourceConfig.GetVideoSourceNames());
    }

    private void OnAndroidCallBack(string key, string value)
    {
        if (key == "RequestPermissionsBack")
        {
            if (value == "0")
            {
                if (CameraObj != null)
                {
                    CameraObj.SetActive(true);
                }
            }
            else
            {
                Toast.Show("Permission denied!");
            }
        }
    }

    private void OnReconnectBtn()
    {
        // Pico community style: Connect with Prefer USB → 127.0.0.1 (no Enter IP).
        if (PreferUsbEnabled)
        {
            TcpConnect(UsbLoopbackAddress);
            return;
        }

        TcpHandler.Reconnect();
    }

    public void TcpConnect(string ip)
    {
        TargetIP.text = FormatTargetIpLabel(ip);
        ReconnectBtn.gameObject.SetActive(true);
        TcpHandler.Connect(ip);
        ConnectSuccess();
    }

    public void ConnectSuccess()
    {
        TargetIP.text = FormatTargetIpLabel(TcpHandler.GetTargetIP);
    }

    private static string FormatTargetIpLabel(string ip)
    {
        if (IsUsbLoopback(ip))
        {
            return "PC Service: " + UsbLoopbackAddress + " (USB)";
        }

        return "PC Service: " + ip;
    }

    private static bool IsUsbLoopback(string ip)
    {
        return !string.IsNullOrEmpty(ip) &&
               IPAddress.TryParse(ip, out var parsed) &&
               IPAddress.IsLoopback(parsed);
    }

    private void OnBindEnterpriseService(bool bind)
    {
        Debug.Log("OnBindEnterpriseService " + bind);
        // Quest: Prefer USB toggle is always shown in Awake (adb reverse path).
    }

    private void SetDeviceSN(string sn)
    {
        TcpHandler.SetDeviceSn(sn);
        Debug.Log("SN: " + sn);
        SN.text = "SN: " + sn;
    }

    private void OnNetShareTog(bool ison)
    {
        Debug.Log("OnNetShareTog (Prefer USB):" + ison);
        PlayerPrefs.SetInt(PreferUsbPrefsKey, ison ? 1 : 0);
        PlayerPrefs.Save();

        if (ison)
        {
            LogWindow.Info(
                "Prefer USB on: pose " + UsbAdbTeleop.LoopbackAddress + ":" +
                UsbAdbTeleop.PosePort + ", camera cmd :" + UsbAdbTeleop.CameraCommandPort +
                " + video forward :" + UsbAdbTeleop.CameraVideoPort +
                " (auto tunnels via PC Service USB hook). " +
                "Enter IP LAN address is kept while connected.");
            _nextAutoConnectTime = 0f;
        }
        else
        {
            LogWindow.Info(
                "Prefer USB off: use Enter IP with the PC LAN address (e.g. 192.168.110.37).");
        }
    }

    /// <summary>
    /// Prefer USB: only auto-connect loopback when pose is NOT already on a working
    /// explicit LAN IP. Enter IP 192.168.x.x must stick (hybrid); never steal Wi‑Fi.
    /// </summary>
    private void EnsureUsbTcpConnected()
    {
        if (!PreferUsbEnabled || TcpHandler == null)
        {
            return;
        }

        if (TcpHandler.State == SocketState.CONNECTING)
        {
            return;
        }

        // Working LAN (or any non-loopback) wins until user hits Connect / toggles USB.
        if (TcpHandler.State == SocketState.WORKING &&
            !IsUsbLoopback(TcpHandler.GetTargetIP))
        {
            return;
        }

        if (TcpHandler.State == SocketState.WORKING && IsUsbLoopback(TcpHandler.GetTargetIP))
        {
            return;
        }

        if (Time.realtimeSinceStartup < _nextAutoConnectTime)
        {
            return;
        }

        _nextAutoConnectTime = Time.realtimeSinceStartup + AutoConnectRetrySeconds;
        Debug.Log("USB auto-connect: " + UsbLoopbackAddress + ":" + TcpHandler.TCP_PORT);
        TcpConnect(UsbLoopbackAddress);
    }

    public void OnQuit()
    {
        Application.Quit();
    }

    public void OnExtraDevBtn()
    {
        ExtDevPanel.SetActive(true);
    }

    public void OnWriteIpBtn()
    {
        IpInputDialog.SetActive(true);
    }

    private void OnBodyModeDrop(int index)
    {
        UpdateBodyTracking();
    }


    public void OnOpenCameraOperate()
    {
        if (CameraObj != null)
        {
            if (Permission.HasUserAuthorizedPermission(Permission.Camera) &&
                Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                CameraObj.SetActive(!CameraObj.activeSelf);
            }
            else if (!CameraObj.activeSelf)
            {
                var permissionCallbacks = new PermissionCallbacks();
                permissionCallbacks.PermissionGranted += PermissionGranted;
                permissionCallbacks.PermissionDenied += PermissionDenied;

                string[] permissions = { Permission.Camera, Permission.Microphone };
                Permission.RequestUserPermissions(permissions, permissionCallbacks);
            }

            if (!Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead))
            {
                Permission.RequestUserPermission(Permission.ExternalStorageRead);
            }

            if (!Permission.HasUserAuthorizedPermission(Permission.ExternalStorageWrite))
            {
                Permission.RequestUserPermission(Permission.ExternalStorageWrite);
            }
        }
    }

    private void PermissionDenied(string obj)
    {
        Toast.Show("Permission denied!");
    }

    private void PermissionGranted(string obj)
    {
        if (CameraObj != null)
        {
            CameraObj.SetActive(true);
        }
    }

    private void RefreshLocalIP()
    {
        string localIP = Utils.GetLocalIPv4();
        LocalIP.text = localIP;
    }

    // Obtain the local IPv6 address
    private string GetLocalIPv6()
    {
        string localIP = "Not found";
        foreach (IPAddress ip in Dns.GetHostAddresses(Dns.GetHostName()))
        {
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                localIP = ip.ToString();
                break;
            }
        }

        return localIP;
    }


    private void OnHeadTog(bool on)
    {
        TrackingData.SetHeadOn(on);
    }

    private void OnControllerTog(bool on)
    {
        TrackingData.SetControllerOn(on);

        // Disable on quest for now
        // // Ensure mutual exclusivity with HandTrackingTog
        // if (on && HandTrackingTog.isOn)
        // {
        //     HandTrackingTog.SetIsOnWithoutNotify(false);
        //     TrackingData.SetHandTrackingOn(false);
        // }
    }

    private void OnHandTrackingTog(bool on)
    {
        TrackingData.SetHandTrackingOn(on);

        // Disable on quest for now
        // // Ensure mutual exclusivity with ControllerTog
        // if (on && ControllerTog.isOn)
        // {
        //     ControllerTog.SetIsOnWithoutNotify(false);
        //     TrackingData.SetControllerOn(false);
        // }
    }

    private void OnSendTog(bool on)
    {
        TcpHandler.SendTrackingData = on;
        if (on)
        {
            // Ensure PC gets a fresh packet after re-enabling send.
            TcpHandler.ResetTrackingPublishGate();
        }
        else
        {
            FPSDisplay.Reset();
        }
    }

    private void OnHighAccuracy(bool on)
    {
        var body = QuestBodyTrackingSource.EnsureExists();
        body.SetHighFidelity(on);
        if (BodyInfo != null)
        {
            BodyInfo.text = body.StatusMessage;
            BodyInfo.color = Color.white;
        }
    }

    private void OnMetaRawBodyTog(bool on)
    {
        TrackingData.SetSendMetaRawBody(on);
        RefreshBodyTrackNumLabel();
        if (TcpHandler != null)
        {
            TcpHandler.ResetTrackingPublishGate();
        }

        Debug.Log("MetaRawBody=" + on);
    }

    /// <summary>
    /// High-Acc stays visible; greyed out while Body mode is None (fidelity only applies to body).
    /// </summary>
    private void RefreshHighAccuracyInteractable()
    {
        if (HighAccuracy == null)
        {
            return;
        }

        bool bodyOn = bodyModeDrop != null && bodyModeDrop.value > 0;
        HighAccuracy.interactable = bodyOn;
    }

    private void RefreshMetaRawInteractable()
    {
        if (MetaRawBodyTog == null)
        {
            return;
        }

        bool bodyOn = bodyModeDrop != null && bodyModeDrop.value > 0;
        MetaRawBodyTog.interactable = bodyOn;
        if (!bodyOn && MetaRawBodyTog.isOn)
        {
            MetaRawBodyTog.SetIsOnWithoutNotify(false);
            TrackingData.SetSendMetaRawBody(false);
        }
    }

    private void RefreshBodyTrackNumLabel()
    {
        if (TrackNum == null || bodyModeDrop == null)
        {
            return;
        }

        if (bodyModeDrop.value <= 0)
        {
            TrackNum.text = "";
            return;
        }

        bool raw = TrackingData.SendMetaRawBody;
        var mode = (TrackingData.BodyMode)bodyModeDrop.value;
        if (raw)
        {
            int n = mode == TrackingData.BodyMode.Full
                ? QuestBodyTrackingSource.MetaFullJointCount
                : QuestBodyTrackingSource.MetaUpperJointCount;
            TrackNum.text = "Body Pico24 + Meta " + n;
        }
        else
        {
            TrackNum.text = "Pico24 map";
        }
    }

    private void UpdateBodyTracking()
    {
        if (bodyModeDrop == null)
        {
            return;
        }

        int value = bodyModeDrop.value;
        if (value < 0 || value > 2)
        {
            value = 0;
        }

        var mode = (TrackingData.BodyMode)value;

        var body = QuestBodyTrackingSource.EnsureExists();
        if (HighAccuracy != null)
        {
            HighAccuracy.gameObject.SetActive(true);
            if (HighAccuracy.transform.parent != null)
            {
                HighAccuracy.transform.parent.gameObject.SetActive(true);
            }

            body.SetHighFidelity(HighAccuracy.isOn);
        }

        bool ok = body.SetMode(mode);
        TrackingData.SetBodyMode(ok ? mode : TrackingData.BodyMode.None);
        if (!ok && mode != TrackingData.BodyMode.None && bodyModeDrop != null)
        {
            bodyModeDrop.SetValueWithoutNotify(0);
            value = 0;
            mode = TrackingData.BodyMode.None;
        }

        RefreshHighAccuracyInteractable();
        RefreshMetaRawInteractable();
        RefreshBodyTrackNumLabel();

        if (BodyInfo != null)
        {
            BodyInfo.text = body.StatusMessage;
            BodyInfo.color = ok ? Color.white : Color.red;
        }

        Debug.Log("UpdateBodyTracking " + mode + " ok=" + ok +
                  " metaRaw=" + TrackingData.SendMetaRawBody);
        if (TcpHandler != null)
        {
            TcpHandler.ResetTrackingPublishGate();
        }
    }

    private float _lastTime = 0;

    // Update is called once per frame
    void Update()
    {
        if (TcpHandler.State != SocketState.WORKING)
        {
            if (Time.time - _lastTime > 2)
            {
                _lastTime = Time.time;
                RefreshLocalIP();
            }
        }

        EnsureUsbTcpConnected();

        if (AcontrolerTog != null && AcontrolerTog.isOn)
        {
            // Use Input Actions only
            if (SendDataAction != null && SendDataAction.action.WasReleasedThisFrame())
            {
                SendTog.isOn = !SendTog.isOn;
                LogWindow.Info("Sending data: " + SendTog.isOn);
                Debug.Log("SendDataAction triggered - Sending data: " + SendTog.isOn);
            }
        }
    }

    public void OnQuitBtn()
    {
        Application.Quit();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        // Quest may reset refresh rate after focus changes; re-assert user-selected teleop Hz.
        if (hasFocus)
        {
            ApplyDisplayFrequency(_teleopHz);
        }
    }

    private void OnDestroy()
    {
        // Disable SendDataAction when object is destroyed
        if (SendDataAction != null)
        {
            SendDataAction.action.Disable();
        }
    }
}