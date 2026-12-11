using UnityEngine;

namespace MyDynamicESP;

public static class TeamFilter
{
    public static bool ShowTr = true;
    public static bool ShowCt = true;
    public static bool ShowSpectator = false;
    public static bool OnlyEnemies = false;

    // Some lobbies report the two competitive teams the other way around, so a
    // Terrorist shows up as CT (and vice versa). When this is enabled the team
    // stored for every scanned opponent is swapped (Tr <-> Ct), which in turn
    // flips the team/enemy colors and the Show T / Show CT filters. The local
    // player keeps its raw team, which is what makes the swap visible.
    public static bool FixTeams = false;

    public static int Apply(int team)
    {
        if (!FixTeams) return team;
        if (team == 1) return 2;
        if (team == 2) return 1;
        return team;
    }
}

public enum BindTarget
{
    None = 0,
    Aimbot = 1,
    ThirdPerson = 2,
    RageBot = 3
}

public sealed class ModuleBind
{
    public KeyCode Key;
    public bool ToggleMode;
    public bool Active;

    public ModuleBind(KeyCode key, bool toggleMode = false)
    {
        Key = key;
        ToggleMode = toggleMode;
    }

    public void ResetActive() => Active = false;
}

public static class KeybindState
{
    public static KeyCode MenuKey = KeyCode.Insert;

    public static readonly ModuleBind Aimbot = new ModuleBind(KeyCode.Mouse1);
    public static readonly ModuleBind ThirdPerson = new ModuleBind(KeyCode.None);
    public static readonly ModuleBind RageBot = new ModuleBind(KeyCode.None);

    public static BindTarget Capturing = BindTarget.None;
    public static KeyCode CapturingBackup = KeyCode.None;
    public static bool IsCapturing => Capturing != BindTarget.None;

    public static bool IntroPlayed = false;
    public static bool IntroActive = false;
    public static float IntroAnimTime = 0f;
    public static bool IntroDone = false;

    public static bool MenuOpen = false;

    public static ModuleBind GetBind(BindTarget target)
    {
        switch (target)
        {
            case BindTarget.Aimbot: return Aimbot;
            case BindTarget.ThirdPerson: return ThirdPerson;
            case BindTarget.RageBot: return RageBot;
            default: return null;
        }
    }

    public static void SaveKey(BindTarget target, KeyCode key)
    {
        switch (target)
        {
            case BindTarget.Aimbot:
                if (Plugin.CfgAimbotKey != null) Plugin.CfgAimbotKey.Value = key.ToString();
                break;
            case BindTarget.ThirdPerson:
                if (Plugin.CfgThirdPersonKey != null) Plugin.CfgThirdPersonKey.Value = key.ToString();
                break;
            case BindTarget.RageBot:
                if (Plugin.CfgRageBotKey != null) Plugin.CfgRageBotKey.Value = key.ToString();
                break;
        }
        Plugin.ConfigFile?.Save();
    }

    public static void SaveToggleMode(BindTarget target, bool toggle)
    {
        switch (target)
        {
            case BindTarget.Aimbot:
                if (Plugin.CfgAimbotToggleMode != null) Plugin.CfgAimbotToggleMode.Value = toggle;
                break;
            case BindTarget.ThirdPerson:
                if (Plugin.CfgThirdPersonToggleMode != null) Plugin.CfgThirdPersonToggleMode.Value = toggle;
                break;
            case BindTarget.RageBot:
                if (Plugin.CfgRageBotToggleMode != null) Plugin.CfgRageBotToggleMode.Value = toggle;
                break;
        }
        Plugin.ConfigFile?.Save();
    }
}

public static class UiState
{
    public static bool MenuVisible = false;
    public static int MenuSection = 0;

    public static Vector2 MenuPosition = new Vector2(-1f, -1f);
    public static bool MenuDragging = false;
    public static Vector2 MenuDragOffset;
    public static float MenuScale = 0.25f;
    public static float MenuScroll = 0f;
    public static bool MenuPositionSet = false;
    public static bool HudWatermark = true;
    public static bool TextInputActive = false;
}
