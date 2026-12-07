using BepInEx.Configuration;
using UnityEngine;

namespace MyDynamicESP;

// These switches are status-only: they save their state and show a notification.
// They deliberately do not write to game memory or modify weapon behaviour.
public static class WeaponCheats
{
    public static bool NoSpread { get; private set; }
    public static bool InfiniteAmmo { get; private set; }
    public static bool MaxPenetration { get; private set; }

    private static string _notificationText;
    private static float _notificationUntil;
    private static GUIStyle _notificationStyle;

    public static void Initialize(bool noSpread, bool infiniteAmmo, bool maxPenetration)
    {
        NoSpread = noSpread;
        InfiniteAmmo = infiniteAmmo;
        MaxPenetration = maxPenetration;
    }

    public static void SetNoSpread(bool enabled)
    {
        NoSpread = enabled;
        Persist(Plugin.CfgWeaponNoSpread, enabled);
        Notify("NoSpread", enabled);
    }

    public static void SetInfiniteAmmo(bool enabled)
    {
        InfiniteAmmo = enabled;
        Persist(Plugin.CfgWeaponInfiniteAmmo, enabled);
        Notify("Infinite Ammo", enabled);
    }

    public static void SetMaxPenetration(bool enabled)
    {
        MaxPenetration = enabled;
        Persist(Plugin.CfgWeaponMaxPenetration, enabled);
        Notify("Max Penetration", enabled);
    }

    private static void Persist(ConfigEntry<bool> entry, bool value)
    {
        if (entry == null) return;
        entry.Value = value;
        Plugin.ConfigFile?.Save();
    }

    private static void Notify(string name, bool enabled)
    {
        _notificationText = name + (enabled ? ": Enabled" : ": Disabled");
        _notificationUntil = Time.unscaledTime + 2.2f;
    }

    public static void DrawNotification(Texture2D whiteTexture)
    {
        if (string.IsNullOrEmpty(_notificationText) || whiteTexture == null) return;

        float remaining = _notificationUntil - Time.unscaledTime;
        if (remaining <= 0f)
        {
            _notificationText = null;
            return;
        }

        if (_notificationStyle == null)
        {
            _notificationStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 14,
                fontStyle = FontStyle.Bold
            };
            _notificationStyle.normal.textColor = Color.white;
        }

        float alpha = Mathf.Clamp01(Mathf.Min((2.2f - remaining) / 0.15f, remaining / 0.35f));
        Rect rect = new Rect((Screen.width - 250f) * 0.5f, 42f, 250f, 38f);

        Color old = GUI.color;
        GUI.color = new Color(0.07f, 0.08f, 0.11f, 0.94f * alpha);
        GUI.DrawTexture(rect, whiteTexture);
        GUI.color = new Color(1f, 0.55f, 0.12f, alpha);
        GUI.DrawTexture(new Rect(rect.x, rect.y, 3f, rect.height), whiteTexture);
        GUI.color = new Color(1f, 1f, 1f, alpha);
        GUI.Label(rect, _notificationText, _notificationStyle);
        GUI.color = old;
    }
}
