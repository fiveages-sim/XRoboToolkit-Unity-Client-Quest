using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Body UI: Edit ↔ Play must match.
///
/// Rules:
/// - Any enabled parent LayoutGroup drives child Pos (and often Size) → Inspector edits
///   look fine in Edit until Play rebuilds layout.
/// - This helper ONLY disables LayoutGroups under Body. It never writes Pos / Size /
///   anchors, so whatever you save in the scene is what Play uses.
/// - Set usable Width/Height in Edit (not 0), disable Layout Group on Body/Panel/Mode/
///   Accuracy/BodyTracking, then Ctrl+S. Do not rely on this script to invent layout.
/// </summary>
public static class BodyRowLayoutFix
{
    public static void Apply(Transform togglesRoot)
    {
        if (togglesRoot == null)
        {
            return;
        }

        Transform body = togglesRoot.Find("Body");
        if (body == null)
        {
            Debug.LogWarning("[BodyRowLayoutFix] Body row not found under Toggles.");
            return;
        }

        DisableLayoutGroupRecursive(body);

        // Hide leftover "Coming soon" chrome only — do not move Mode/Accuracy.
        Transform panel = body.Find("Panel");
        if (panel != null)
        {
            Transform comingSoon = panel.Find("Label (1)");
            if (comingSoon != null)
            {
                comingSoon.gameObject.SetActive(false);
            }

            foreach (Transform child in panel)
            {
                if (child.name == "Panel" && child.GetComponent<Dropdown>() == null)
                {
                    child.gameObject.SetActive(false);
                }
            }
        }

        Debug.Log("[BodyRowLayoutFix] LayoutGroups disabled under Body; scene RectTransforms untouched.");
    }

    private static void DisableLayoutGroupRecursive(Transform root)
    {
        if (root == null)
        {
            return;
        }

        DisableLayoutGroup(root);
        for (int i = 0; i < root.childCount; i++)
        {
            DisableLayoutGroupRecursive(root.GetChild(i));
        }
    }

    private static void DisableLayoutGroup(Transform t)
    {
        if (t == null)
        {
            return;
        }

        var hlg = t.GetComponent<HorizontalLayoutGroup>();
        if (hlg != null)
        {
            hlg.enabled = false;
        }

        var vlg = t.GetComponent<VerticalLayoutGroup>();
        if (vlg != null)
        {
            vlg.enabled = false;
        }

        var glg = t.GetComponent<GridLayoutGroup>();
        if (glg != null)
        {
            glg.enabled = false;
        }
    }
}
