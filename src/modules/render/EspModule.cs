using UnityEngine;
using System;
using System.Collections.Generic;

namespace MyDynamicESP;

public class Tracked
{
    public Transform Transform;
    public bool IsBot;
    public int Team;
    public string Name;
    public object BipedMap;

    // Stable identity used by the hit tracker so health bars keep their value
    // between scans.
    public int Id;
    public IntPtr Pointer;
    public string WeaponName;
}

public static class EspModule
{
    public static readonly List<Tracked> ToDraw = new List<Tracked>();
    public static readonly Dictionary<int, Tracked> TrackedDict = new Dictionary<int, Tracked>();
    public static readonly List<int> SeenList = new List<int>();

    public static bool BoxesEnabled = true;
    public static bool NamesEnabled = true;
    public static bool DistanceEnabled = true;
    public static bool HealthEnabled = true;
    public static bool WeaponsEnabled = true;

    // Fully customizable ESP colors (RGBA).
    public static Color BoxColor = new Color32(0xFF, 0x50, 0x50, 255);
    public static Color BoxFill = new Color32(0xFF, 0x50, 0x50, 40);
    public static Color BoxOutline = new Color32(0xFF, 0xFF, 0xFF, 80);

    public const float HeadOffset = 1.8f;
    public const float FootOffset = 0.1f;
    public const float BoxWidthRatio = 0.4f;
    public const float NameMaxDist = 100f;

    private static GUIStyle _label;

    private static void EnsureLabel()
    {
        if (_label != null) return;
        _label = new GUIStyle
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            richText = false,
            wordWrap = false,
            clipping = TextClipping.Overflow
        };
        _label.normal.textColor = Color.white;
    }

    public static Color ParseColor(string text, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        string[] parts = text.Split(',');
        if (parts.Length < 3) return fallback;

        try
        {
            float r = Mathf.Clamp(byte.Parse(parts[0].Trim()), (byte)0, (byte)255);
            float g = Mathf.Clamp(byte.Parse(parts[1].Trim()), (byte)0, (byte)255);
            float b = Mathf.Clamp(byte.Parse(parts[2].Trim()), (byte)0, (byte)255);
            float a = parts.Length >= 4 ? Mathf.Clamp(byte.Parse(parts[3].Trim()), (byte)0, (byte)255) : 255f;
            return new Color(r / 255f, g / 255f, b / 255f, a / 255f);
        }
        catch
        {
            return fallback;
        }
    }

    public static string FormatColor(Color c)
    {
        int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
        int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
        int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
        int a = Mathf.Clamp(Mathf.RoundToInt(c.a * 255f), 0, 255);
        return $"{r},{g},{b},{a}";
    }

    // Computes the screen-space box for a tracked player. Shared by the ESP
    // renderer and the chams overlay so both line up perfectly.
    public static bool TryGetBox(Camera cam, Tracked t, out float left, out float top,
                                 out float width, out float height, out float dist)
    {
        left = top = width = height = dist = 0f;
        if (cam == null || t == null || t.Transform == null) return false;

        Vector3 hw = t.Transform.position + Vector3.up * HeadOffset;
        Vector3 fw = t.Transform.position - Vector3.up * FootOffset;
        Vector3 sh = cam.WorldToScreenPoint(hw);
        Vector3 sf = cam.WorldToScreenPoint(fw);
        if (sh.z < 0 || sf.z < 0) return false;

        float x = sh.x;
        top = Screen.height - sh.y;
        float bottom = Screen.height - sf.y;
        height = Mathf.Abs(bottom - top);
        width = height * BoxWidthRatio;
        if (width < 4f) width = 4f;
        if (height < 8f) height = 8f;
        left = x - width / 2f;
        dist = Vector3.Distance(cam.transform.position, t.Transform.position);
        return true;
    }

    public static void Draw(Texture2D whiteTex, Camera cam)
    {
        if (cam == null) return;
        EnsureLabel();

        foreach (var t in ToDraw)
        {
            try
            {
                if (t.Transform == null) continue;
                if (!TryGetBox(cam, t, out float left, out float top,
                               out float width, out float height, out float dist))
                    continue;
                float x = left + width / 2f;

                if (BoxesEnabled)
                {
                    // Fill
                    GUI.color = BoxFill;
                    GUI.DrawTexture(new Rect(left, top, width, height), whiteTex);

                    // Main stroke
                    const float th = 2f;
                    GUI.color = BoxColor;
                    GUI.DrawTexture(new Rect(left, top, width, th), whiteTex);
                    GUI.DrawTexture(new Rect(left, top + height - th, width, th), whiteTex);
                    GUI.DrawTexture(new Rect(left, top, th, height), whiteTex);
                    GUI.DrawTexture(new Rect(left + width - th, top, th, height), whiteTex);

                    // Outer accent stroke
                    GUI.color = BoxOutline;
                    GUI.DrawTexture(new Rect(left - 1f, top - 1f, width + 2f, 1f), whiteTex);
                    GUI.DrawTexture(new Rect(left - 1f, top + height, width + 2f, 1f), whiteTex);
                    GUI.DrawTexture(new Rect(left - 1f, top, 1f, height), whiteTex);
                    GUI.DrawTexture(new Rect(left + width, top, 1f, height), whiteTex);
                    GUI.color = Color.white;

                    if (HealthEnabled)
                        DrawHealthBar(whiteTex, left, top, height, t.Id);
                }

                if (NamesEnabled && dist < NameMaxDist)
                {
                    string name = string.IsNullOrEmpty(t.Name) ? (t.IsBot ? "Bot" : "Player") : t.Name;
                    string lbl = name + (DistanceEnabled ? $" [{dist:F0}m]" : "");
                    DrawCenteredLabel(whiteTex, lbl, x, top - 22f);
                }

                if (WeaponsEnabled && !string.IsNullOrEmpty(t.WeaponName))
                {
                    DrawCenteredLabel(whiteTex, t.WeaponName, x, top + height + 2f);
                }
            }
            catch { }
        }
    }

    private static void DrawHealthBar(Texture2D whiteTex, float left, float top, float height, int id)
    {
        float fraction = Mathf.Clamp01(HitNotifyModule.GetHealth(id) / 100f);
        const float barWidth = 4f;
        float barX = left - barWidth - 4f;
        Rect bg = new Rect(barX, top, barWidth, height);
        GUI.color = new Color(0.10f, 0.10f, 0.10f, 0.85f);
        GUI.DrawTexture(bg, whiteTex);

        float filled = height * fraction;
        GUI.color = new Color(0.20f, 0.90f, 0.25f, 1f);
        GUI.DrawTexture(new Rect(barX, top + height - filled, barWidth, filled), whiteTex);
        GUI.color = Color.white;
    }

    private static void DrawCenteredLabel(Texture2D whiteTex, string text, float centerX, float top)
    {
        Vector2 size = _label.CalcSize(new GUIContent(text));
        float width = size.x + 10f;
        float left = centerX - width / 2f;

        GUI.color = new Color(0f, 0f, 0f, 0.70f);
        GUI.DrawTexture(new Rect(left - 2f, top, width + 4f, 16f), whiteTex);
        GUI.color = Color.white;
        GUI.Label(new Rect(left, top, width, 16f), text, _label);
    }

    public static bool IsTeamVisible(int team)
    {
        switch (team)
        {
            case 0: return false;
            case 1: return TeamFilter.ShowTr;
            case 2: return TeamFilter.ShowCt;
            case 3: return TeamFilter.ShowSpectator;
            default: return true;
        }
    }
}
