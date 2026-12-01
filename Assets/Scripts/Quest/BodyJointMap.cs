using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Loads Meta BoneId → Pico BodyTrackerRole (0..23) mapping from Resources/BodyJointMap.json.
/// Wire format is always Pico 24; calibration edits the JSON, not PC post-process.
/// </summary>
public static class BodyJointMap
{
    public const int PicoRoleCount = 24;
    private const string ResourcePath = "BodyJointMap";

    public struct Entry
    {
        public int PicoRole;
        public string PicoName;
        /// <summary>Map name: Body_* or FullBody_*. Full mode remaps Body_* → FullBody_*.</summary>
        public string MetaBone;
    }

    private static Entry[] _byRole;
    private static bool _loaded;

    public static IReadOnlyList<Entry> Entries
    {
        get
        {
            EnsureLoaded();
            return _byRole;
        }
    }

    public static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _byRole = new Entry[PicoRoleCount];
        for (int i = 0; i < PicoRoleCount; i++)
        {
            _byRole[i] = new Entry
            {
                PicoRole = i,
                PicoName = "role_" + i,
                MetaBone = null
            };
        }

        var asset = Resources.Load<TextAsset>(ResourcePath);
        if (asset == null || string.IsNullOrEmpty(asset.text))
        {
            Debug.LogWarning("[BodyJointMap] Resources/BodyJointMap.json missing; all slots identity.");
            _loaded = true;
            return;
        }

        try
        {
            var root = JsonUtility.FromJson<MapFile>(asset.text);
            if (root?.entries == null)
            {
                Debug.LogWarning("[BodyJointMap] Failed to parse entries.");
                _loaded = true;
                return;
            }

            foreach (var e in root.entries)
            {
                if (e.picoRole < 0 || e.picoRole >= PicoRoleCount)
                {
                    continue;
                }

                _byRole[e.picoRole] = new Entry
                {
                    PicoRole = e.picoRole,
                    PicoName = string.IsNullOrEmpty(e.picoName) ? ("role_" + e.picoRole) : e.picoName,
                    MetaBone = e.metaBone
                };
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("[BodyJointMap] Parse error: " + ex.Message);
        }

        _loaded = true;
    }

    /// <summary>
    /// Resolve map bone name for current mode. Upper cannot use FullBody_* (returns false).
    /// Full remaps Body_X → FullBody_X.
    /// </summary>
    public static bool TryResolveBoneId(string metaBone, bool fullBody, out OVRPlugin.BoneId boneId)
    {
        boneId = OVRPlugin.BoneId.Invalid;
        if (string.IsNullOrEmpty(metaBone))
        {
            return false;
        }

        string resolved = metaBone;
        if (!fullBody)
        {
            if (metaBone.StartsWith("FullBody_", StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (metaBone.StartsWith("Body_", StringComparison.Ordinal))
        {
            resolved = "FullBody_" + metaBone.Substring("Body_".Length);
        }

        if (!Enum.TryParse(resolved, ignoreCase: false, out boneId))
        {
            Debug.LogWarning("[BodyJointMap] Unknown Meta bone: " + resolved);
            return false;
        }

        return boneId != OVRPlugin.BoneId.Invalid;
    }

    [Serializable]
    private class MapFile
    {
        public int picoRoleCount = PicoRoleCount;
        public MapEntry[] entries;
    }

    [Serializable]
    private class MapEntry
    {
        public int picoRole;
        public string picoName;
        public string metaBone;
    }
}
