using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using Oculus.Interaction.Input.Visuals;
using UnityEngine;

public class QuestTrackingDataSource : MonoBehaviour
{
    public Hmd headset;
    public HandVisual leftHandVisual;
    public HandVisual rightHandVisual;

    public List<Transform> leftHandJoints;
    public List<Transform> rightHandJoints;

    public Controller leftController;
    public Controller rightController;
    public OVRControllerVisual leftControllerVisual;
    public OVRControllerVisual rightControllerVisual;

    private const float RecoverHapticSeconds = 0.5f;
    private const float RecoverHapticFrequency = 0.4f;
    private const float RecoverHapticAmplitude = 0.55f;

    private Transform _trackingSpace;
    private float _leftHapticUntil = -1f;
    private float _rightHapticUntil = -1f;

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

    /// <summary>
    /// Determines the currently active input device type based on what's being used
    /// </summary>
    /// <returns>2 for hand tracking, 1 for controller, 0 for headset only</returns>
    public int GetActiveInputDevice()
    {
        // Prefer controllers when connected. Quest can keep HandVisual visible while
        // holding Touch controllers; reporting Input=2 makes the PC prefer Hand poses
        // while stick axes still come from Controller JSON → other-arm yaw symptom.
        if (OVRInput.IsControllerConnected(OVRInput.Controller.LTouch) ||
            OVRInput.IsControllerConnected(OVRInput.Controller.RTouch) ||
            leftController.IsConnected || rightController.IsConnected)
        {
            return 1; // controller
        }

        if (leftHandVisual.IsVisible || rightHandVisual.IsVisible)
        {
            return 2; // handtracking
        }

        return 0; // by default return headset
    }

    /// <summary>
    /// Gets the current pose of the VR headset
    /// </summary>
    /// <returns>Tuple containing validity flag and pose data</returns>
    public (bool, Pose) GetHeadsetPose()
    {
        // Prefer Immediate high-rate cache when the sample thread is running.
        if (QuestHighRateTrackingSampler.Instance != null &&
            QuestHighRateTrackingSampler.Instance.TryGetHeadPose(out Pose hrPose, out bool hrValid) &&
            QuestHighRateTrackingSampler.Instance.SampleSeq > 0)
        {
            return (hrValid, hrPose);
        }

        if (headset.TryGetRootPose(out Pose pose))
        {
            return (true, pose);
        }

        return (false, Pose.identity);
    }

    /// <summary>
    /// World-space controller pose from OVRInput LTouch/RTouch (same source as stick axes).
    /// Caller must gate on <see cref="IsControllerActive"/> — invalid samples are not held
    /// as live absolute teleop (Pico: no pose ⇒ no stick).
    /// Avoid Controller.TryGetPose / OVRControllerVisual for the teleop JSON path.
    /// </summary>
    public Pose GetControllerPose(Handedness handedness)
    {
        if (QuestHighRateTrackingSampler.Instance != null &&
            QuestHighRateTrackingSampler.Instance.TryGetControllerPose(
                handedness, out Pose hrPose, out bool hrValid) &&
            hrValid)
        {
            return hrPose;
        }

        var controller = handedness == Handedness.Left
            ? OVRInput.Controller.LTouch
            : OVRInput.Controller.RTouch;
        return SampleOvrWorldPose(controller);
    }

    /// <summary>
    /// Main-thread snapshot of sticks/buttons for the high-rate sample thread JSON path.
    /// </summary>
    public QuestHighRateTrackingSampler.ControllerInputSnapshot CaptureControllerInputSnapshot(
        Handedness handedness)
    {
        bool isLeft = handedness == Handedness.Left;
        var controllerMask = isLeft ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
        var rawAxis = isLeft ? OVRInput.RawAxis2D.LThumbstick : OVRInput.RawAxis2D.RThumbstick;
        var rawClick = isLeft ? OVRInput.RawButton.LThumbstick : OVRInput.RawButton.RThumbstick;
        var rawGrip = isLeft ? OVRInput.RawAxis1D.LHandTrigger : OVRInput.RawAxis1D.RHandTrigger;
        var rawTrigger = isLeft ? OVRInput.RawAxis1D.LIndexTrigger : OVRInput.RawAxis1D.RIndexTrigger;
        var rawPrimary = isLeft ? OVRInput.RawButton.X : OVRInput.RawButton.A;
        var rawSecondary = isLeft ? OVRInput.RawButton.Y : OVRInput.RawButton.B;
        var rawMenu = isLeft ? OVRInput.RawButton.Start : OVRInput.RawButton.None;

        Vector2 axis2D = OVRInput.Get(rawAxis, controllerMask);
        return new QuestHighRateTrackingSampler.ControllerInputSnapshot
        {
            AxisX = axis2D.x,
            AxisY = axis2D.y,
            AxisClick = OVRInput.Get(rawClick, controllerMask),
            Grip = OVRInput.Get(rawGrip, controllerMask),
            Trigger = OVRInput.Get(rawTrigger, controllerMask),
            PrimaryButton = OVRInput.Get(rawPrimary, controllerMask),
            SecondaryButton = OVRInput.Get(rawSecondary, controllerMask),
            MenuButton = rawMenu != OVRInput.RawButton.None && OVRInput.Get(rawMenu, controllerMask)
        };
    }

    private Pose SampleOvrWorldPose(OVRInput.Controller controller)
    {
        Vector3 localPos = OVRInput.GetLocalControllerPosition(controller);
        Quaternion localRot = OVRInput.GetLocalControllerRotation(controller);

        var space = TrackingSpace;
        if (space != null)
        {
            return new Pose(space.TransformPoint(localPos), space.rotation * localRot);
        }

        return new Pose(localPos, localRot);
    }

    /// <summary>
    /// True when Meta reports a valid tracked position (Pico-style "has pose" gate).
    /// </summary>
    public bool IsControllerActive(Handedness handedness)
    {
        if (QuestHighRateTrackingSampler.Instance != null &&
            QuestHighRateTrackingSampler.Instance.TryGetControllerPose(
                handedness, out _, out bool hrValid) &&
            QuestHighRateTrackingSampler.Instance.SampleSeq > 0)
        {
            return hrValid;
        }

        var controller = handedness == Handedness.Left
            ? OVRInput.Controller.LTouch
            : OVRInput.Controller.RTouch;
        return OVRInput.GetControllerPositionValid(controller);
    }

    /// <summary>
    /// Short confirmation buzz (0.5s) as soon as tracking recovers (table → pick up).
    /// </summary>
    public void PulseRecoverHaptic(Handedness handedness)
    {
        float until = Time.unscaledTime + RecoverHapticSeconds;
        if (handedness == Handedness.Left)
        {
            _leftHapticUntil = until;
        }
        else
        {
            _rightHapticUntil = until;
        }
    }

    private void Update()
    {
        ApplyRecoverHaptic(OVRInput.Controller.LTouch, ref _leftHapticUntil);
        ApplyRecoverHaptic(OVRInput.Controller.RTouch, ref _rightHapticUntil);
    }

    private static void ApplyRecoverHaptic(OVRInput.Controller controller, ref float until)
    {
        if (until < 0f)
        {
            return;
        }

        if (Time.unscaledTime >= until)
        {
            OVRInput.SetControllerVibration(0f, 0f, controller);
            until = -1f;
            return;
        }

        OVRInput.SetControllerVibration(RecoverHapticFrequency, RecoverHapticAmplitude, controller);
    }

    private void OnDisable()
    {
        OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.LTouch);
        OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
        _leftHapticUntil = -1f;
        _rightHapticUntil = -1f;
    }

    /// <summary>
    /// Checks if hand tracking is currently active for the specified hand
    /// </summary>
    public bool IsHandTrackingActive(Handedness handedness)
    {
        if (handedness == Handedness.Left)
        {
            return leftHandVisual.IsVisible;
        }

        return rightHandVisual.IsVisible;
    }

    /// <summary>
    /// Gets all joint poses for the specified hand
    /// </summary>
    public void GetJoints(Handedness handedness, Pose[] poses)
    {
        var joints = handedness == Handedness.Left ? leftHandJoints : rightHandJoints;

        for (var i = 0; i < joints.Count; i++)
        {
            poses[i] = joints[i].GetPose();
        }
    }
}
