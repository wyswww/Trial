using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

// UGUI presentation only: WaveManager owns the rules and applies the choice.
public sealed class UpgradeMenu : MonoBehaviour
{
    private GameObject panel;
    private Text subtitle;
    private Text healthHint;
    private Button healButton;
    private Action<int> onChoice;

    public static UpgradeMenu Create(Action<int> onChoice)
    {
        var root = new GameObject("UpgradeCanvas", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(UpgradeMenu));
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;
        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;

        var menu = root.GetComponent<UpgradeMenu>();
        menu.onChoice = onChoice;
        menu.Build();

        // The current scene has no EventSystem. Reuse an existing one if present.
        if (FindAnyObjectByType<EventSystem>() == null)
        {
            var events = new GameObject("UpgradeEventSystem", typeof(EventSystem),
                typeof(InputSystemUIInputModule));
            events.transform.SetParent(root.transform, false);
        }
        return menu;
    }

    private void Build()
    {
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        panel = new GameObject("UpgradePanel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(transform, false);
        RectTransform overlay = panel.GetComponent<RectTransform>();
        Stretch(overlay);
        panel.GetComponent<Image>().color = new Color(0.015f, 0.025f, 0.045f, 0.88f);

        RectTransform frame = MakeImage("Frame", overlay, new Color(0.055f, 0.075f, 0.11f, 0.98f));
        frame.anchorMin = new Vector2(0.5f, 0.5f);
        frame.anchorMax = new Vector2(0.5f, 0.5f);
        frame.sizeDelta = new Vector2(960, 720);

        RectTransform accent = MakeImage("Accent", frame, new Color(0.76f, 0.57f, 0.27f));
        Place(accent, 0, 315, 720, 3);
        MakeText("Eyebrow", frame, font, "RELIC TRIAL  /  UPGRADE", 25,
            new Color(0.85f, 0.67f, 0.37f), 0, 275, 780, 35);
        MakeText("Title", frame, font, "CHOOSE YOUR REWARD", 48,
            new Color(0.97f, 0.95f, 0.89f), 0, 220, 800, 60);
        subtitle = MakeText("Subtitle", frame, font, "", 26,
            new Color(0.66f, 0.72f, 0.77f), 0, 170, 800, 35);

        MakeChoice(frame, font, "ATTACK DAMAGE  +5", "Increase your basic attack damage", 95, 0);
        healButton = MakeChoice(frame, font, "RESTORE  30 HP", "Recover health up to your maximum", -30, 1);
        MakeChoice(frame, font, "SKILL COOLDOWN  -15%", "Reduce skill cooldown, minimum 1 second", -155, 2);
        healthHint = MakeText("HealthHint", frame, font, "", 23,
            new Color(0.68f, 0.74f, 0.78f), 0, -270, 800, 35);
        MakeText("Footer", frame, font, "SELECT ONE REWARD TO CONTINUE", 22,
            new Color(0.55f, 0.61f, 0.66f), 0, -315, 800, 30);
        panel.SetActive(false);
    }

    private Button MakeChoice(RectTransform parent, Font font, string title, string description, float y, int choice)
    {
        RectTransform rect = MakeImage("Choice" + choice, parent, new Color(0.11f, 0.15f, 0.20f));
        Place(rect, 0, y, 720, 100);
        Button button = rect.gameObject.AddComponent<Button>();
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.3f, 1.2f, 1.05f);
        colors.pressedColor = new Color(0.75f, 0.68f, 0.55f);
        colors.disabledColor = new Color(0.42f, 0.42f, 0.42f, 0.7f);
        button.colors = colors;
        button.onClick.AddListener(() => onChoice?.Invoke(choice));
        MakeText("Title", rect, font, title, 30, Color.white, 0, 17, 680, 40);
        MakeText("Description", rect, font, description, 22,
            new Color(0.72f, 0.77f, 0.80f), 0, -18, 680, 28);
        return button;
    }

    public void Show(int completedWave, int waveCount, Health player)
    {
        bool canHeal = player != null && !player.IsDead && player.CurrentHealth < player.MaxHealth;
        subtitle.text = $"Wave {completedWave} / {waveCount} cleared";
        healButton.interactable = canHeal;
        healthHint.text = player == null ? "" :
            $"HP {player.CurrentHealth} / {player.MaxHealth}" + (canHeal ? "" : "   |   Health is full");
        panel.SetActive(true);
    }

    public void Hide()
    {
        if (panel != null) panel.SetActive(false);
    }

    private static RectTransform MakeImage(string name, Transform parent, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = color;
        return go.GetComponent<RectTransform>();
    }

    private static Text MakeText(string name, Transform parent, Font font, string value,
        int size, Color color, float x, float y, float width, float height)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        Text text = go.GetComponent<Text>();
        text.font = font;
        text.text = value;
        text.fontSize = size;
        text.color = color;
        text.alignment = TextAnchor.MiddleCenter;
        text.raycastTarget = false;
        Place(go.GetComponent<RectTransform>(), x, y, width, height);
        return text;
    }

    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }
}
