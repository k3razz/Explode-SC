using System;
using UnityEngine;

namespace MyDynamicESP;

public static class Watermark
{
    private const float Height = 26f;
    private const float HorizontalPadding = 14f;

    private static readonly Color Background = new Color32(0x00, 0x00, 0x00, 235);
    private static readonly Color TextColor = new Color32(0xFF, 0xFF, 0xFF, 255);
    private static readonly Color32 GradientColor = new Color32(0x2E, 0x7D, 0xFF, 255);

    private static GUIStyle _style;
    private static Texture2D _gradient;
    private static string _display = "Explode | BETA";
    private static float _width = 190f;

    private static void EnsureStyle()
    {
        if (_style != null) return;
        _style = new GUIStyle
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 13,
            fontStyle = FontStyle.Bold,
            richText = false,
            wordWrap = false,
            clipping = TextClipping.Overflow
        };
        _style.normal.textColor = Color.white;
        _width = _style.CalcSize(new GUIContent(_display)).x + HorizontalPadding * 2f;
    }

    private static void EnsureGradient()
    {
        if (_gradient != null) return;

        const int width = 256;
        _gradient = new Texture2D(width, 1, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        var px = new Color32[width];
        float half = (width - 1) * 0.5f;
        for (int x = 0; x < width; x++)
        {
            float t = Mathf.Abs(x - half) / half;
            float alpha = Mathf.Pow(1f - Mathf.Clamp01(t), 1.8f);
            px[x] = new Color32(GradientColor.r, GradientColor.g, GradientColor.b, (byte)(alpha * 255f));
        }

        _gradient.SetPixels32(px);
        _gradient.Apply();
    }

    public static Rect GetRect()
    {
        EnsureStyle();

        Vector2 position = WatermarkModule.Position;
        float x = Mathf.Clamp(position.x - _width * 0.5f, 0f, Mathf.Max(0f, Screen.width - _width));
        float y = Mathf.Clamp(position.y - Height * 0.5f, 0f, Mathf.Max(0f, Screen.height - Height));
        return new Rect(x, y, _width, Height);
    }

    private static bool IsVisible => WatermarkModule.Enabled && UiState.HudWatermark;

    public static void DrawBackground(Texture2D whiteTex)
    {
        if (!IsVisible || Event.current == null || Event.current.type != EventType.Repaint) return;

        Rect rect = GetRect();

        // Square panel, no rounded corners.
        MenuRenderer.DrawRect(rect, Background);

        // Blue gradient pinned to the bottom edge, fading out towards the sides.
        EnsureGradient();
        if (_gradient != null)
        {
            GUI.color = Color.white;
<<<<<<< HEAD
            // Half thickness (was 5px) so the accent bar stays subtle.
=======
>>>>>>> e67f87bf026dfe09cbf30fc70e1ca1806f99be07
            GUI.DrawTexture(new Rect(rect.x, rect.yMax - 2.5f, rect.width, 2.5f), _gradient);
            GUI.color = Color.white;
        }
    }

    public static void DrawText()
    {
        if (!IsVisible || Event.current == null || Event.current.type != EventType.Repaint) return;

        EnsureStyle();
        Rect rect = GetRect();

        GUI.color = TextColor;
        GUI.Label(rect, _display, _style);
        GUI.color = Color.white;
    }

    public static void HandleDrag()
    {
        if (!IsVisible || !UiState.MenuVisible) return;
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
