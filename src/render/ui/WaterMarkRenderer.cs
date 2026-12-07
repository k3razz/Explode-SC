using System;
using UnityEngine;

namespace MyDynamicESP;

public static class Watermark
{
    private const float Height = 30f;
    private const float HorizontalPadding = 12f;
    private const float Radius = 7f;

    private static readonly Color Background = new Color32(0x16, 0x17, 0x1B, 238);
    private static readonly Color Border = new Color32(0x32, 0x33, 0x39, 255);
    private static readonly Color Accent = new Color32(0xFF, 0x8C, 0x1A, 255);
    private static readonly Color TextColor = new Color32(0xE8, 0xE8, 0xEA, 255);
    private static readonly Color Muted = new Color32(0xA0, 0xA1, 0xA8, 255);

    public static bool ShowFps = true;
    public static bool ShowTime = false;
    public static bool ShowDate = false;
    public static bool ShowSession = false;

    private static GUIStyle _style;
    private static float _fps = 60f;
    private static string _display = "explode  •  beta  •  60 FPS";
    private static float _lastRefresh = -1f;
    private static float _width = 190f;

    private static void EnsureStyle()
    {
        if (_style != null) return;
        _style = new GUIStyle()
        {
            alignment = TextAnchor.MiddleLeft,
            fontSize = 12,
            fontStyle = FontStyle.Normal,
            wordWrap = false,
            clipping = TextClipping.Clip
        };
    }

    private static void Refresh()
    {
        EnsureStyle();
        if (Time.unscaledTime - _lastRefresh < 0.2f) return;
        _lastRefresh = Time.unscaledTime;

        if (Time.unscaledDeltaTime > 0f)
            _fps = Mathf.Lerp(_fps, 1f / Time.unscaledDeltaTime, 0.35f);

        var parts = new System.Collections.Generic.List<string> { "explode", "beta" };
        if (ShowFps) parts.Add($"{Mathf.RoundToInt(_fps)} FPS");
        if (ShowTime) parts.Add(DateTime.Now.ToString("HH:mm:ss"));
        if (ShowDate) parts.Add(DateTime.Now.ToString("dd.MM.yyyy"));
        if (ShowSession)
        {
            var elapsed = TimeSpan.FromSeconds(Mathf.Max(0f, Time.realtimeSinceStartup));
            parts.Add($"Session {elapsed:hh\\:mm\\:ss}");
        }
        _display = string.Join("  •  ", parts);
        _width = _style.CalcSize(new GUIContent(_display)).x + HorizontalPadding * 2f;
    }

    public static Rect GetRect()
    {
        Refresh();
        Vector2 position = WatermarkModule.Position;
        float x = Mathf.Clamp(position.x - _width * 0.5f, 0f, Mathf.Max(0f, Screen.width - _width));
        float y = Mathf.Clamp(position.y - Height * 0.5f, 0f, Mathf.Max(0f, Screen.height - Height));
        return new Rect(x, y, _width, Height);
    }

    public static void DrawBackground(Texture2D whiteTex)
    {
        if (!WatermarkModule.Enabled || Event.current.type != EventType.Repaint) return;

        Rect rect = GetRect();
        MenuRenderer.DrawRect(new Rect(rect.x - 1f, rect.y - 1f, rect.width + 2f, rect.height + 2f), Border, Radius + 1f);
        MenuRenderer.DrawRect(rect, Background, Radius);
        MenuRenderer.DrawRect(new Rect(rect.x + 9f, rect.y + 9f, 3f, rect.height - 18f), Accent, 1.5f);
    }

    public static void DrawText()
    {
        if (!WatermarkModule.Enabled || Event.current.type != EventType.Repaint) return;

        Refresh();
        Rect rect = GetRect();
        EnsureStyle();

        GUI.color = Muted;
        GUI.color = TextColor;
        GUI.Label(new Rect(rect.x + HorizontalPadding + 4f, rect.y,
            rect.width - HorizontalPadding * 2f, rect.height), _display, _style);
        GUI.color = Color.white;
    }

    public static void HandleDrag()
    {
        if (!WatermarkModule.Enabled) return;
        Event e = Event.current;
        if (e == null) return;

        Rect rect = GetRect();
        Vector2 mouse = e.mousePosition;

        if (e.type == EventType.MouseDown && e.button == 0)
        {
            if (rect.Contains(mouse) && !UiDragState.AnyDragging)
            {
                WatermarkModule.IsDragging = true;
                UiDragState.AnyDragging = true;
                WatermarkModule.DragOffset = mouse - new Vector2(rect.x, rect.y);
                e.Use();
            }
        }
        else if (e.type == EventType.MouseDrag && WatermarkModule.IsDragging)
        {
            Vector2 topLeft = mouse - WatermarkModule.DragOffset;
            topLeft.x = Mathf.Clamp(topLeft.x, 0f, Mathf.Max(0f, Screen.width - rect.width));
            topLeft.y = Mathf.Clamp(topLeft.y, 0f, Mathf.Max(0f, Screen.height - rect.height));
            WatermarkModule.Position = new Vector2(topLeft.x + rect.width * 0.5f, topLeft.y + rect.height * 0.5f);
            e.Use();
        }

        if (WatermarkModule.IsDragging && e.rawType == EventType.MouseUp)
        {
            WatermarkModule.IsDragging = false;
            UiDragState.AnyDragging = false;
            if (Plugin.CfgWatermarkX != null) Plugin.CfgWatermarkX.Value = WatermarkModule.Position.x;
            if (Plugin.CfgWatermarkY != null) Plugin.CfgWatermarkY.Value = WatermarkModule.Position.y;
            if (e.type == EventType.MouseUp) e.Use();
        }
    }
}
