using System.Collections.Generic;
using UnityEngine;

namespace MyDynamicESP;

// Small stacked feed for hit confirmations above the crosshair.
public static class HitNotification
{
    private sealed class Entry
    {
        public string Text;
        public bool Headshot;
        public float Time;
    }

    private static readonly List<Entry> Entries = new List<Entry>();
    private static GUIStyle _style;

    private const float Lifetime = 2.8f;
    private const float RowHeight = 24f;
    private const float Width = 380f;

    private static readonly Color HeadshotColor = new Color32(0xFF, 0x5B, 0x5B, 255);
    private static readonly Color BodyColor = new Color32(0xFF, 0x8C, 0x1A, 255);

    public static void Push(string text, bool headshot)
    {
        if (string.IsNullOrEmpty(text)) return;
        Entries.Add(new Entry { Text = text, Headshot = headshot, Time = Time.unscaledTime });
        if (Entries.Count > 5) Entries.RemoveAt(0);
    }

    public static void Clear() => Entries.Clear();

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
    }

    public static void Draw(Texture2D whiteTexture)
    {
        if (Entries.Count == 0 || whiteTexture == null) return;
        if (Event.current == null || Event.current.type != EventType.Repaint) return;

        float now = Time.unscaledTime;
        Entries.RemoveAll(e => now - e.Time > Lifetime);
        if (Entries.Count == 0) return;

        EnsureStyle();

        int index = 0;
        foreach (var entry in Entries)
        {
            float age = now - entry.Time;
            float fadeIn = Mathf.Clamp01(age / 0.12f);
            float fadeOut = Mathf.Clamp01((Lifetime - age) / 0.6f);
            float alpha = Mathf.Min(fadeIn, fadeOut);
            if (alpha <= 0.001f) { index++; continue; }

            Rect rect = new Rect((Screen.width - Width) * 0.5f, 58f + index * (RowHeight + 4f), Width, RowHeight);

            GUI.color = new Color(0.03f, 0.03f, 0.04f, 0.82f * alpha);
            GUI.DrawTexture(rect, whiteTexture);

            Color accent = entry.Headshot ? HeadshotColor : BodyColor;
            GUI.color = new Color(accent.r, accent.g, accent.b, alpha);
            GUI.DrawTexture(new Rect(rect.x, rect.y, 3f, rect.height), whiteTexture);

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(rect, entry.Text, _style);

            index++;
        }

        GUI.color = Color.white;
    }
}
