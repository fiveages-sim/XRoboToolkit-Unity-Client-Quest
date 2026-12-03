using UnityEngine;

/// <summary>
/// SE(3) helpers for Meta→Pico body frame pipeline.
/// Mirrors fa-py <c>vr_pose_publisher.meta_pico_math</c>.
/// </summary>
public static class MetaPicoMath
{
    /// <summary>
    /// OpenXR (X right, Y up, Z back) → robot (X forward, Y left, Z up).
    /// Numpy R rows: [[0,0,-1],[-1,0,0],[0,1,0]]; Unity columns below.
    /// </summary>
    public static readonly Matrix4x4 RRobotFromOpenXr = new Matrix4x4(
        new Vector4(0f, -1f, 0f, 0f),
        new Vector4(0f, 0f, 1f, 0f),
        new Vector4(-1f, 0f, 0f, 0f),
        new Vector4(0f, 0f, 0f, 1f));

    /// <summary>Same Z-flip as <c>TrackingData.ConvertHandedness</c> (Unity LH ↔ OpenXR RH).</summary>
    public static void ConvertHandedness(ref Vector3 position, ref Quaternion rotation)
    {
        position.z *= -1f;
        rotation.z *= -1f;
        rotation.w *= -1f;
    }

    public static Pose UnityLhToOpenXr(Pose unityLh)
    {
        var p = unityLh.position;
        var r = unityLh.rotation;
        ConvertHandedness(ref p, ref r);
        return new Pose(p, r);
    }

    public static Pose OpenXrToRobot(Pose openXr)
    {
        Vector3 p = RRobotFromOpenXr.MultiplyPoint3x4(openXr.position);
        Quaternion qR = QuaternionFromMatrix(RRobotFromOpenXr);
        Quaternion q = qR * openXr.rotation * Quaternion.Inverse(qR);
        return new Pose(p, q);
    }

    /// <summary>Inverse of <see cref="OpenXrToRobot"/> (for App bake-then-wire round-trip).</summary>
    public static Pose RobotToOpenXr(Pose robot)
    {
        Matrix4x4 rInv = RRobotFromOpenXr.transpose;
        Vector3 p = rInv.MultiplyPoint3x4(robot.position);
        Quaternion qR = QuaternionFromMatrix(RRobotFromOpenXr);
        Quaternion qRInv = Quaternion.Inverse(qR);
        Quaternion q = qRInv * robot.rotation * qR;
        return new Pose(p, q);
    }

    public static Pose OpenXrToUnityLh(Pose openXr)
    {
        var p = openXr.position;
        var r = openXr.rotation;
        ConvertHandedness(ref p, ref r);
        return new Pose(p, r);
    }

    /// <summary>Fixed-axis RPY degrees → quaternion, <c>R = Rz·Ry·Rx</c> (URDF / fa-py).</summary>
    public static Quaternion RpyDegToQuat(Vector3 rpyDeg)
    {
        float r = rpyDeg.x * Mathf.Deg2Rad;
        float p = rpyDeg.y * Mathf.Deg2Rad;
        float y = rpyDeg.z * Mathf.Deg2Rad;
        float cr = Mathf.Cos(r), sr = Mathf.Sin(r);
        float cp = Mathf.Cos(p), sp = Mathf.Sin(p);
        float cy = Mathf.Cos(y), sy = Mathf.Sin(y);

        // Rx
        var rx = Mat3(
            1f, 0f, 0f,
            0f, cr, -sr,
            0f, sr, cr);
        // Ry
        var ry = Mat3(
            cp, 0f, sp,
            0f, 1f, 0f,
            -sp, 0f, cp);
        // Rz
        var rz = Mat3(
            cy, -sy, 0f,
            sy, cy, 0f,
            0f, 0f, 1f);
        return QuaternionFromMatrix(Mul3(Mul3(rz, ry), rx));
    }

    /// <summary>Right-multiply bone-local offset: R = R_bone · R_offset.</summary>
    public static Quaternion ApplyRotationOffset(Quaternion bone, Quaternion offset)
    {
        return bone * offset;
    }

    /// <summary>Yaw about robot Z: atan2(R10, R00).</summary>
    public static float YawOf(Quaternion q)
    {
        Matrix4x4 m = Matrix4x4.Rotate(q);
        return Mathf.Atan2(m.m10, m.m00);
    }

    /// <summary>Drop roll; keep yaw+pitch via Rz·Ry (ATM / fa-py dropRoll).</summary>
    public static Quaternion DropRoll(Quaternion q)
    {
        Matrix4x4 m = Matrix4x4.Rotate(q);
        float yaw = Mathf.Atan2(m.m10, m.m00);
        float pitch = Mathf.Atan2(-m.m20, Mathf.Sqrt(m.m21 * m.m21 + m.m22 * m.m22));
        float cy = Mathf.Cos(yaw), sy = Mathf.Sin(yaw);
        float cp = Mathf.Cos(pitch), sp = Mathf.Sin(pitch);
        var rz = Mat3(cy, -sy, 0f, sy, cy, 0f, 0f, 0f, 1f);
        var ry = Mat3(cp, 0f, sp, 0f, 1f, 0f, -sp, 0f, cp);
        return QuaternionFromMatrix(Mul3(rz, ry));
    }

    public static Quaternion YawOnly(float yawRad)
    {
        float half = 0.5f * yawRad;
        return new Quaternion(0f, 0f, Mathf.Sin(half), Mathf.Cos(half));
    }

    public static Vector3 RemapXy(Vector3 p, string remap)
    {
        float x = p.x, y = p.y;
        switch ((remap ?? "identity").Trim().ToLowerInvariant())
        {
            case "identity":
            case "none":
            case "":
                break;
            case "neg_yx":
                p.x = -y;
                p.y = -x;
                break;
            case "neg_xy":
                p.x = -x;
                p.y = -y;
                break;
            case "swap_xy":
                p.x = y;
                p.y = x;
                break;
            case "rot90":
                p.x = -y;
                p.y = x;
                break;
            case "rot_neg90":
                p.x = y;
                p.y = -x;
                break;
            default:
                Debug.LogWarning("[MetaPicoMath] Unknown xy_remap=" + remap);
                break;
        }

        return p;
    }

    private static Matrix4x4 Mat3(
        float m00, float m01, float m02,
        float m10, float m11, float m12,
        float m20, float m21, float m22)
    {
        // Unity Matrix4x4 is column-major; SetRow fills (m0c, m1c, m2c).
        var m = Matrix4x4.identity;
        m.SetRow(0, new Vector4(m00, m01, m02, 0f));
        m.SetRow(1, new Vector4(m10, m11, m12, 0f));
        m.SetRow(2, new Vector4(m20, m21, m22, 0f));
        return m;
    }

    private static Matrix4x4 Mul3(Matrix4x4 a, Matrix4x4 b)
    {
        return a * b;
    }

    private static Quaternion QuaternionFromMatrix(Matrix4x4 m)
    {
        // Shepperd from rotation matrix (row-major access via m.mIJ).
        float t = m.m00 + m.m11 + m.m22;
        float x, y, z, w;
        if (t > 0f)
        {
            float s = 2f * Mathf.Sqrt(t + 1f);
            w = 0.25f * s;
            x = (m.m21 - m.m12) / s;
            y = (m.m02 - m.m20) / s;
            z = (m.m10 - m.m01) / s;
        }
        else if (m.m00 > m.m11 && m.m00 > m.m22)
        {
            float s = 2f * Mathf.Sqrt(Mathf.Max(1f + m.m00 - m.m11 - m.m22, 1e-12f));
            w = (m.m21 - m.m12) / s;
            x = 0.25f * s;
            y = (m.m01 + m.m10) / s;
            z = (m.m02 + m.m20) / s;
        }
        else if (m.m11 > m.m22)
        {
            float s = 2f * Mathf.Sqrt(Mathf.Max(1f + m.m11 - m.m00 - m.m22, 1e-12f));
            w = (m.m02 - m.m20) / s;
            x = (m.m01 + m.m10) / s;
            y = 0.25f * s;
            z = (m.m12 + m.m21) / s;
        }
        else
        {
            float s = 2f * Mathf.Sqrt(Mathf.Max(1f + m.m22 - m.m00 - m.m11, 1e-12f));
            w = (m.m10 - m.m01) / s;
            x = (m.m02 + m.m20) / s;
            y = (m.m12 + m.m21) / s;
            z = 0.25f * s;
        }

        var q = new Quaternion(x, y, z, w);
        float n = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        if (n < 1e-12f)
        {
            return Quaternion.identity;
        }

        q.x /= n;
        q.y /= n;
        q.z /= n;
        q.w /= n;
        return q;
    }
}
