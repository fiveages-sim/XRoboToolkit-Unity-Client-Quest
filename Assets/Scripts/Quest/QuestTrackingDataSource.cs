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
        var controller = handedness == Handedness.Left
            ? OVRInput.Controller.LTouch
            : OVRInput.Controller.RTouch;
        return SampleOvrWorldPose(controller);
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
