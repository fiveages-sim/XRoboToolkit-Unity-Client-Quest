using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Teleop Hz − / + beside TrackingPanel/Title.
/// Prefers scene-baked children (HzMinus / HzPlus / HzLabel); creates them only if missing.
/// Layout: title (5) − (5) + (10) hzLabel — height 20; step 50; range 0–1000; default 200.
/// </summary>
public class TrackingHzControls : MonoBehaviour
{
    public const int DefaultHz = 200;
    public const int StepHz = 50;
    public const int MinHz = 0;
    public const int MaxHz = 1000;

    [SerializeField] private TextMeshProUGUI titleTmp;
    [SerializeField] private Text freqLabel;
    [SerializeField] private Button minusButton;
    [SerializeField] private Button plusButton;

    private int _hz = DefaultHz;
    private System.Action<int> _onHzChanged;

    public int CurrentHz => _hz;

    public static TrackingHzControls EnsureOnTitle(Transform trackingPanelTitle, System.Action<int> onHzChanged)
    {
        if (trackingPanelTitle == null)
        {
            Debug.LogWarning("[TrackingHzControls] TrackingPanel/Title not found.");
            return null;
        }

        var existing = trackingPanelTitle.GetComponent<TrackingHzControls>();
        if (existing == null)
        {
            existing = trackingPanelTitle.gameObject.AddComponent<TrackingHzControls>();
        }

        existing.Bind(trackingPanelTitle, onHzChanged);
        return existing;
    }

    public void Bind(Transform titleRoot, System.Action<int> onHzChanged)
    {
        _onHzChanged = onHzChanged;

        if (titleTmp == null)
        {
            titleTmp = titleRoot.GetComponentInChildren<TextMeshProUGUI>(true);
        }

        bool sceneBaked = titleRoot.Find("HzMinus") != null && titleRoot.Find("HzPlus") != null
                          && titleRoot.Find("HzLabel") != null;

        // Scene already has controls: only wire clicks. Do not rewrite RectTransforms /
        // HLG padding (that was overwriting Inspector tweaks on Play).
        if (!sceneBaked)
        {
            ConfigureTitleLayout(titleRoot);
            EnsureSpacer(titleRoot, "HzGapA", 5f);
            minusButton = EnsureHzButton(titleRoot, "HzMinus", "−", minusButton);
            EnsureSpacer(titleRoot, "HzGapB", 5f);
            plusButton = EnsureHzButton(titleRoot, "HzPlus", "+", plusButton);
            EnsureSpacer(titleRoot, "HzGapC", 10f);
            freqLabel = EnsureFreqLabel(titleRoot, freqLabel);
            OrderHzSiblings(titleRoot);
        }
        else
        {
            if (minusButton == null)
            {
                var t = titleRoot.Find("HzMinus");
                if (t != null)
                {
                    minusButton = t.GetComponent<Button>();
                }
            }

            if (plusButton == null)
            {
                var t = titleRoot.Find("HzPlus");
                if (t != null)
                {
                    plusButton = t.GetComponent<Button>();
                }
            }

            if (freqLabel == null)
            {
                var t = titleRoot.Find("HzLabel");
                if (t != null)
                {
                    freqLabel = t.GetComponent<Text>();
                }
            }
        }

        if (minusButton != null)
        {
            minusButton.onClick.RemoveListener(OnMinus);
            minusButton.onClick.AddListener(OnMinus);
            minusButton.gameObject.SetActive(true);
        }

        if (plusButton != null)
        {
            plusButton.onClick.RemoveListener(OnPlus);
            plusButton.onClick.AddListener(OnPlus);
            plusButton.gameObject.SetActive(true);
        }

        if (freqLabel != null)
        {
            freqLabel.gameObject.SetActive(true);
        }

        SetHz(_hz > 0 ? _hz : DefaultHz, notify: false);
        Debug.Log($"[TrackingHzControls] Bound on {titleRoot.name}, hz={_hz}, sceneBaked={sceneBaked}");
    }

    private void OrderHzSiblings(Transform titleRoot)
    {
        int i = 0;
        if (titleTmp != null)
        {
            titleTmp.transform.SetSiblingIndex(i++);
        }

        SetSibling(titleRoot, "HzGapA", i++);
        SetSibling(titleRoot, "HzMinus", i++);
        SetSibling(titleRoot, "HzGapB", i++);
        SetSibling(titleRoot, "HzPlus", i++);
        SetSibling(titleRoot, "HzGapC", i++);
        SetSibling(titleRoot, "HzLabel", i++);
    }

    private static void ConfigureTitleLayout(Transform titleRoot)
    {
        var hlg = titleRoot.GetComponent<HorizontalLayoutGroup>();
        if (hlg == null)
        {
            hlg = titleRoot.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(10, 4, 0, 0);
        }

        hlg.enabled = true;
        hlg.spacing = 0f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;
        hlg.childControlWidth = false;
        hlg.childControlHeight = false;
        hlg.childScaleWidth = false;
        hlg.childScaleHeight = false;
    }

    private static void SetSibling(Transform parent, string name, int index)
    {
        Transform t = parent.Find(name);
        if (t != null)
        {
            t.SetSiblingIndex(index);
        }
    }

    private void OnMinus()
    {
        SetHz(_hz - StepHz, notify: true);
    }

    private void OnPlus()
    {
        SetHz(_hz + StepHz, notify: true);
    }

    public void SetHz(int hz, bool notify)
    {
        _hz = Mathf.Clamp(hz, MinHz, MaxHz);
        _hz = (_hz / StepHz) * StepHz;
        if (freqLabel != null)
        {
            freqLabel.text = _hz + " Hz";
        }

        if (notify && _onHzChanged != null)
        {
            _onHzChanged.Invoke(_hz);
        }
    }

    private static Button EnsureHzButton(Transform parent, string name, string caption, Button cached)
    {
        if (cached == null)
        {
            Transform t = parent.Find(name);
            if (t != null)
            {
                cached = t.GetComponent<Button>();
            }
        }

        GameObject go;
        if (cached == null)
        {
            go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button),
                typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            cached = go.GetComponent<Button>();
        }
        else
        {
            go = cached.gameObject;
        }

        var rt = go.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(20f, 20f);
        var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
        le.preferredWidth = 20f;
        le.preferredHeight = 20f;
        le.minWidth = 20f;
        le.minHeight = 20f;
        le.flexibleWidth = 0f;
        le.flexibleHeight = 0f;

        var img = go.GetComponent<Image>();
        if (img != null)
        {
            img.color = new Color(0.9f, 0.9f, 0.9f, 1f);
            if (img.sprite == null)
            {
                img.sprite = Resources.GetBuiltinResource<Sprite>("UI/Skin/UISprite.psd");
            }

            cached.targetGraphic = img;
        }

        Transform labelT = go.transform.Find("Label");
        Text label;
        if (labelT == null)
        {
            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            labelGo.transform.SetParent(go.transform, false);
            label = labelGo.GetComponent<Text>();
            var lrt = labelGo.GetComponent<RectTransform>();
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = Vector2.zero;
            lrt.offsetMax = Vector2.zero;
        }
        else
        {
            label = labelT.GetComponent<Text>();
        }

        if (label != null)
        {
            label.text = caption;
            label.alignment = TextAnchor.MiddleCenter;
            label.fontSize = 16;
            label.color = Color.black;
            label.raycastTarget = false;
            if (label.font == null)
            {
                label.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
        }

        return cached;
    }

    private static Text EnsureFreqLabel(Transform parent, Text cached)
    {
        if (cached == null)
        {
            Transform t = parent.Find("HzLabel");
            if (t != null)
            {
                cached = t.GetComponent<Text>();
            }
        }

        GameObject go;
        if (cached == null)
        {
            go = new GameObject("HzLabel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text),
                typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            cached = go.GetComponent<Text>();
        }
        else
        {
            go = cached.gameObject;
        }

        var rt = go.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(80f, 20f);
        var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
        le.preferredWidth = 80f;
        le.preferredHeight = 20f;
        le.minWidth = 64f;
        le.minHeight = 20f;

        cached.alignment = TextAnchor.MiddleLeft;
        cached.fontSize = 14;
        cached.color = Color.white;
        cached.raycastTarget = false;
        if (cached.font == null)
        {
            cached.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        if (string.IsNullOrEmpty(cached.text))
        {
            cached.text = DefaultHz + " Hz";
        }

        return cached;
    }

    private static void EnsureSpacer(Transform parent, string name, float width)
    {
        Transform t = parent.Find(name);
        GameObject go;
        if (t == null)
        {
            go = new GameObject(name, typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
        }
        else
        {
            go = t.gameObject;
        }

        go.SetActive(true);
        var rt = go.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(width, 20f);
        var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
        le.preferredWidth = width;
        le.minWidth = width;
        le.preferredHeight = 20f;
        le.minHeight = 20f;
        le.flexibleWidth = 0f;
    }

    private static void EnsureLayoutElement(GameObject go, float preferredWidth, float preferredHeight)
    {
        var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
        if (preferredWidth >= 0f)
        {
            le.preferredWidth = preferredWidth;
            le.minWidth = preferredWidth;
        }

        le.preferredHeight = preferredHeight;
        le.minHeight = preferredHeight;
        le.flexibleWidth = 0f;
        le.flexibleHeight = 0f;
    }
}
