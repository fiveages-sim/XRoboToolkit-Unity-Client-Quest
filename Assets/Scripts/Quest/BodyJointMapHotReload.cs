using System.IO;
using UnityEngine;

/// <summary>
/// Polls persistentDataPath/BodyJointMap.json and calls <see cref="BodyJointMap.Reload"/>
/// when the file changes. Attach to any active scene object (e.g. QuestTrackingDataSource).
/// One APK rebuild needed for this component; afterwards tune via adb push — no rebuild.
/// </summary>
public class BodyJointMapHotReload : MonoBehaviour
{
    [Tooltip("Seconds between mtime checks. 0 = disable polling (manual Reload only).")]
    public float pollSec = 1.0f;

    [Tooltip("Log override path once at Start (for adb push).")]
    public bool logPathOnStart = true;

    private float _nextPoll;
    private long _lastWriteTicks = -1;

    private void Start()
    {
        BodyJointMap.EnsureLoaded();
        if (logPathOnStart)
        {
            Debug.Log(
                "[BodyJointMapHotReload] override=" + BodyJointMap.OverridePath +
                " loadedFrom=" + BodyJointMap.LoadedFrom +
                " — adb push BodyJointMap.json there, wait ~1s for reload");
        }

        RememberMtime();
        _nextPoll = Time.unscaledTime + Mathf.Max(0.2f, pollSec);
    }

    private void Update()
    {
        if (pollSec <= 0f || Time.unscaledTime < _nextPoll)
        {
            return;
        }

        _nextPoll = Time.unscaledTime + pollSec;
        string path = BodyJointMap.OverridePath;
        if (!File.Exists(path))
        {
            return;
        }

        long ticks = File.GetLastWriteTimeUtc(path).Ticks;
        if (ticks == _lastWriteTicks)
        {
            return;
        }

        _lastWriteTicks = ticks;
        BodyJointMap.Reload();
        Debug.Log("[BodyJointMapHotReload] reloaded from " + BodyJointMap.LoadedFrom);
    }

    /// <summary>Optional: hook from a debug UI button.</summary>
    public void ReloadNow()
    {
        BodyJointMap.Reload();
        RememberMtime();
        Debug.Log("[BodyJointMapHotReload] manual reload → " + BodyJointMap.LoadedFrom);
    }

    private void RememberMtime()
    {
        string path = BodyJointMap.OverridePath;
        _lastWriteTicks = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : -1;
    }
}
