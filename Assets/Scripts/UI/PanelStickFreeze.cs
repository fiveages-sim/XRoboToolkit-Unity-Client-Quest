using UnityEngine;

/// <summary>
/// World-locks the panel root (<see cref="Target"/>) so it does not follow HMD
/// lateral motion. Position is pinned after the one-shot Awake snap; rotation may
/// still change via MoveButton long-press drag. While either thumbstick is active,
/// rotation is also frozen (teleop sticks = data only).
/// </summary>
public class PanelStickFreeze : MonoBehaviour
{
    public Transform Target;

    [Tooltip("Stick magnitude above this also freezes panel yaw/pitch.")]
    public float StickDeadzone = 0.12f;

    private Vector3 _worldPos;
    private Quaternion _lockedRot;
    private bool _hasWorldPos;
    private bool _hasRotLock;

    /// <summary>Call after placing <see cref="Target"/> in the room (e.g. Awake snap).</summary>
    public void CaptureWorldPosition()
    {
        if (Target == null)
        {
            return;
        }

        _worldPos = Target.position;
        _hasWorldPos = true;
        _lockedRot = Target.rotation;
        _hasRotLock = true;
    }

    private void LateUpdate()
    {
        if (Target == null)
        {
            return;
        }

        if (!_hasWorldPos)
        {
            CaptureWorldPosition();
        }

        // Always pin translation in Unity world space (decouple from HMD strafe).
        Target.position = _worldPos;

        Vector2 left = OVRInput.Get(OVRInput.RawAxis2D.LThumbstick, OVRInput.Controller.LTouch);
        Vector2 right = OVRInput.Get(OVRInput.RawAxis2D.RThumbstick, OVRInput.Controller.RTouch);
        bool stickActive = left.sqrMagnitude >= StickDeadzone * StickDeadzone
                           || right.sqrMagnitude >= StickDeadzone * StickDeadzone;

        if (stickActive)
        {
            if (!_hasRotLock)
            {
                _lockedRot = Target.rotation;
                _hasRotLock = true;
            }

            Target.rotation = _lockedRot;
        }
        else
        {
            // Allow MoveButton long-press yaw; remember for the next stick lock.
            _lockedRot = Target.rotation;
            _hasRotLock = true;
        }
    }
}
