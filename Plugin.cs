using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using BepInEx.Logging;
using UnityEngine;
using System;
using System.IO;
using Il2CppInterop.Runtime.Injection;

namespace MyDynamicESP;

[BepInPlugin("com.you.dynamicesp", "ExplodeDLC", "2.0.0.0")]
public class Plugin : BasePlugin
{
    public static ManualLogSource LogSource;
    public static ConfigFile ConfigFile;
    public static Plugin Instance;

    public static ConfigEntry<bool> CfgEspBoxes;
    public static ConfigEntry<bool> CfgEspNames;
    public static ConfigEntry<bool> CfgEspDistance;
    public static ConfigEntry<bool> CfgEspHealth;
    public static ConfigEntry<bool> CfgEspWeapons;
    public static ConfigEntry<string> CfgEspBoxColor;
    public static ConfigEntry<string> CfgEspBoxFill;
    public static ConfigEntry<string> CfgEspBoxOutline;
    public static ConfigEntry<bool> CfgOnlyEnemies;
    public static ConfigEntry<bool> CfgShowTr;
    public static ConfigEntry<bool> CfgShowCt;
    public static ConfigEntry<bool> CfgShowSpectator;
    public static ConfigEntry<bool> CfgFixTeams;

    public static ConfigEntry<bool> CfgChamsEnabled;
    public static ConfigEntry<bool> CfgChamsVisible;
    public static ConfigEntry<bool> CfgChamsNonVisible;
    public static ConfigEntry<string> CfgChamsTeamVisible;
    public static ConfigEntry<string> CfgChamsEnemyVisible;
    public static ConfigEntry<string> CfgChamsTeamNonVisible;
    public static ConfigEntry<string> CfgChamsEnemyNonVisible;

    public static ConfigEntry<bool> CfgAimbotEnabled;
    public static ConfigEntry<float> CfgAimbotFov;
    public static ConfigEntry<bool> CfgAimbotDrawFov;
    public static ConfigEntry<float> CfgAimbotSensitivity;
    public static ConfigEntry<string> CfgAimbotBone;
    public static ConfigEntry<bool> CfgAimbotToggleMode;
    public static ConfigEntry<string> CfgAimbotKey;
    public static ConfigEntry<bool> CfgAimbotAimOnTeammates;
    
    public static ConfigEntry<bool> CfgWatermarkEnabled;
    public static ConfigEntry<float> CfgWatermarkX;
    public static ConfigEntry<float> CfgWatermarkY;

    public static ConfigEntry<bool> CfgShowBindList;
    public static ConfigEntry<float> CfgBindListX;
    public static ConfigEntry<float> CfgBindListY;

    public static ConfigEntry<bool> CfgShowBombStatus;
    public static ConfigEntry<float> CfgBombStatusX;
    public static ConfigEntry<float> CfgBombStatusY;

    public static ConfigEntry<float> CfgMenuScale;
    public static ConfigEntry<bool> CfgHudWatermark;

    public static ConfigEntry<bool> CfgMediaEnabled;
    public static ConfigEntry<float> CfgMediaX;
    public static ConfigEntry<float> CfgMediaY;

    // Movement
    public static ConfigEntry<bool> CfgBunnyhopEnabled;
    public static ConfigEntry<float> CfgBunnyhopMultiplier;
    
    // Weapon rage toggles
    public static ConfigEntry<bool> CfgWeaponNoSpread;

    // AntiAim
    public static ConfigEntry<bool> CfgAntiAimEnabled;
    public static ConfigEntry<bool> CfgAntiAimNetwork;
    public static ConfigEntry<bool> CfgAntiAimLocal;
    public static ConfigEntry<float> CfgAntiAimPitch;
    public static ConfigEntry<float> CfgAntiAimYaw;
    public static ConfigEntry<string> CfgAntiAimMode;
    public static ConfigEntry<float> CfgAntiAimSpeed;

    // Sound ESP
    public static ConfigEntry<bool> CfgSoundEspEnabled;
    public static ConfigEntry<string> CfgSoundEspColor;
    public static ConfigEntry<float> CfgSoundEspRange;
    public static ConfigEntry<float> CfgSoundEspDuration;

    // Third person
    public static ConfigEntry<bool> CfgThirdPersonEnabled;
    public static ConfigEntry<float> CfgThirdPersonDistance;
    public static ConfigEntry<string> CfgThirdPersonKey;
    public static ConfigEntry<bool> CfgThirdPersonToggleMode;

    // Ragebot
    public static ConfigEntry<bool> CfgRageBotEnabled;
    public static ConfigEntry<bool> CfgRageBotSilentAim;
    public static ConfigEntry<bool> CfgRageBotAutoShoot;
    public static ConfigEntry<bool> CfgRageBotAutoWall;
    public static ConfigEntry<float> CfgRageBotFov;
    public static ConfigEntry<string> CfgRageBotKey;
    public static ConfigEntry<bool> CfgRageBotToggleMode;

    /// <summary>
    /// Copies every config entry into the live module state. Called once at
    /// startup and again after a config is loaded / imported so the change is
    /// visible immediately without restarting the game.
    /// </summary>
    public static void ApplyRuntimeConfig()
    {
        try
        {
            EspModule.BoxesEnabled = CfgEspBoxes.Value;
            EspModule.NamesEnabled = CfgEspNames.Value;
            EspModule.DistanceEnabled = CfgEspDistance.Value;
            EspModule.HealthEnabled = CfgEspHealth.Value;
            EspModule.WeaponsEnabled = CfgEspWeapons.Value;
            EspModule.BoxColor = EspModule.ParseColor(CfgEspBoxColor.Value, EspModule.BoxColor);
            EspModule.BoxFill = EspModule.ParseColor(CfgEspBoxFill.Value, EspModule.BoxFill);
            EspModule.BoxOutline = EspModule.ParseColor(CfgEspBoxOutline.Value, EspModule.BoxOutline);

            ChamsModule.Enabled = CfgChamsEnabled.Value;
            ChamsModule.Visible = CfgChamsVisible.Value;
            ChamsModule.NonVisible = CfgChamsNonVisible.Value;
            ChamsModule.TeamVisible = EspModule.ParseColor(CfgChamsTeamVisible.Value, ChamsModule.TeamVisible);
            ChamsModule.EnemyVisible = EspModule.ParseColor(CfgChamsEnemyVisible.Value, ChamsModule.EnemyVisible);
            ChamsModule.TeamNonVisible = EspModule.ParseColor(CfgChamsTeamNonVisible.Value, ChamsModule.TeamNonVisible);
            ChamsModule.EnemyNonVisible = EspModule.ParseColor(CfgChamsEnemyNonVisible.Value, ChamsModule.EnemyNonVisible);

            AimbotModule.Enabled = CfgAimbotEnabled.Value;
            AimbotModule.Fov = CfgAimbotFov.Value;
            AimbotModule.DrawFovCircle = CfgAimbotDrawFov.Value;
            AimbotModule.Sensitivity = CfgAimbotSensitivity.Value;
            AimbotModule.AimOnTeammates = CfgAimbotAimOnTeammates.Value;
            if (Enum.TryParse(CfgAimbotBone.Value, out AimBone bone)) AimbotModule.Bone = bone;
            else AimbotModule.Bone = AimBone.Neck;

            KeybindState.Aimbot.ToggleMode = CfgAimbotToggleMode.Value;
            if (Enum.TryParse(CfgAimbotKey.Value, out KeyCode kc)) KeybindState.Aimbot.Key = kc;
            else KeybindState.Aimbot.Key = KeyCode.Mouse0;

            WatermarkModule.Enabled = CfgWatermarkEnabled.Value;
            WatermarkModule.Position = new Vector2(CfgWatermarkX.Value, CfgWatermarkY.Value);

            BindListState.Enabled = CfgShowBindList.Value;
            BindListState.Position = new Vector2(CfgBindListX.Value, CfgBindListY.Value);
            BombStatusRenderer.Enabled = CfgShowBombStatus.Value;
            BombStatusRenderer.Position = new Vector2(CfgBombStatusX.Value, CfgBombStatusY.Value);

            UiState.MenuScale = Mathf.Clamp(CfgMenuScale.Value, MenuRenderer.MinScale, MenuRenderer.MaxScale);
            UiState.HudWatermark = CfgHudWatermark.Value;

            BunnyhopModule.Enabled = CfgBunnyhopEnabled.Value;
            BunnyhopModule.Multiplier = CfgBunnyhopMultiplier.Value;

            AntiAimModule.Enabled = CfgAntiAimEnabled.Value;
            AntiAimModule.Network = CfgAntiAimNetwork.Value;
            AntiAimModule.Local = CfgAntiAimLocal.Value;
            AntiAimModule.Pitch = Mathf.Clamp(CfgAntiAimPitch.Value, -89f, 89f);
            AntiAimModule.Yaw = Mathf.Clamp(CfgAntiAimYaw.Value, -180f, 180f);
            if (Enum.TryParse(CfgAntiAimMode.Value, out AntiAimMode aaMode)) AntiAimModule.Mode = aaMode;
            else AntiAimModule.Mode = AntiAimMode.Static;
            AntiAimModule.SpinSpeed = Mathf.Clamp(CfgAntiAimSpeed.Value, 10f, 1440f);

            ThirdPersonModule.Enabled = CfgThirdPersonEnabled.Value;
            ThirdPersonModule.Distance = CfgThirdPersonDistance.Value;
            if (Enum.TryParse(CfgThirdPersonKey.Value, out KeyCode tpKey)) KeybindState.ThirdPerson.Key = tpKey;
            KeybindState.ThirdPerson.ToggleMode = CfgThirdPersonToggleMode.Value;

            RageBotModule.Enabled = CfgRageBotEnabled.Value;
            RageBotModule.SilentAim = CfgRageBotSilentAim.Value;
            RageBotModule.AutoShoot = CfgRageBotAutoShoot.Value;
            RageBotModule.AutoWall = CfgRageBotAutoWall.Value;
            RageBotModule.Fov = CfgRageBotFov.Value;
            if (Enum.TryParse(CfgRageBotKey.Value, out KeyCode rbKey)) KeybindState.RageBot.Key = rbKey;
            KeybindState.RageBot.ToggleMode = CfgRageBotToggleMode.Value;

            WeaponCheats.SetNoSpread(CfgWeaponNoSpread.Value);

            SoundEspModule.Enabled = CfgSoundEspEnabled.Value;
            SoundEspModule.Color = EspModule.ParseColor(CfgSoundEspColor.Value, SoundEspModule.Color);
            SoundEspModule.Range = Mathf.Clamp(CfgSoundEspRange.Value, 5f, 500f);
            SoundEspModule.Duration = Mathf.Clamp(CfgSoundEspDuration.Value, 0.3f, 8f);

            TeamFilter.ShowTr = CfgShowTr.Value;
            TeamFilter.ShowCt = CfgShowCt.Value;
            TeamFilter.ShowSpectator = CfgShowSpectator.Value;
            TeamFilter.OnlyEnemies = CfgOnlyEnemies.Value;
            TeamFilter.FixTeams = CfgFixTeams.Value;
        }
        catch (Exception e)
        {
            LogSource?.LogError($"[Config] apply failed: {e.Message}");
        }
    }

    public override void Load()
    {
        Instance = this;
        LogSource = Log;
        Log.LogInfo("[ESP] ===== Plugin.Load() =====");
        try
        {
            string cfgPath = Path.Combine(Paths.ConfigPath, "explode.cfg");
            ConfigFile = new ConfigFile(cfgPath, true);

            CfgEspBoxes = ConfigFile.Bind("ESP", "Boxes", true);
            CfgEspNames = ConfigFile.Bind("ESP", "Names", true);
            CfgEspDistance = ConfigFile.Bind("ESP", "Distance", true);
            CfgEspHealth = ConfigFile.Bind("ESP", "HealthBar", true);
            CfgEspWeapons = ConfigFile.Bind("ESP", "WeaponName", true);
            CfgEspBoxColor = ConfigFile.Bind("ESP", "BoxColor", "255,80,80,255");
            CfgEspBoxFill = ConfigFile.Bind("ESP", "BoxFill", "255,80,80,40");
            CfgEspBoxOutline = ConfigFile.Bind("ESP", "BoxOutline", "255,255,255,80");
            CfgOnlyEnemies = ConfigFile.Bind("ESP", "OnlyEnemies", false);
            CfgShowTr = ConfigFile.Bind("ESP", "ShowTr", true);
            CfgShowCt = ConfigFile.Bind("ESP", "ShowCt", true);
            CfgShowSpectator = ConfigFile.Bind("ESP", "ShowSpectator", false);
            CfgFixTeams = ConfigFile.Bind("ESP", "FixTeams", false,
                "Swap Tr/Ct for scanned opponents to correct lobbies that report teams inverted.");

            CfgChamsEnabled = ConfigFile.Bind("Chams", "Enabled", false);
            CfgChamsVisible = ConfigFile.Bind("Chams", "Visible", true);
            CfgChamsNonVisible = ConfigFile.Bind("Chams", "NonVisible", true);
            CfgChamsTeamVisible = ConfigFile.Bind("Chams", "TeamVisible", "58,155,255,150");
            CfgChamsEnemyVisible = ConfigFile.Bind("Chams", "EnemyVisible", "255,80,80,150");
            CfgChamsTeamNonVisible = ConfigFile.Bind("Chams", "TeamNonVisible", "58,155,255,70");
            CfgChamsEnemyNonVisible = ConfigFile.Bind("Chams", "EnemyNonVisible", "255,80,80,70");

            CfgAimbotEnabled = ConfigFile.Bind("AimLock", "Enabled", false);
            CfgAimbotFov = ConfigFile.Bind("AimLock", "Fov", 20f);
            CfgAimbotDrawFov = ConfigFile.Bind("AimLock", "DrawFov", false);
            CfgAimbotSensitivity = ConfigFile.Bind("AimLock", "Sensitivity", 0.15f);
            CfgAimbotBone = ConfigFile.Bind("AimLock", "Bone", "Neck");
            CfgAimbotToggleMode = ConfigFile.Bind("AimLock", "ToggleMode", false);
            CfgAimbotKey = ConfigFile.Bind("AimLock", "Key", "Mouse0");
            CfgAimbotAimOnTeammates = ConfigFile.Bind("AimLock", "AimOnTeammates", false,
                "If true, aimbot will also lock onto teammates.");
                
            CfgWatermarkEnabled = ConfigFile.Bind("Render", "WatermarkEnabled", true);
            CfgWatermarkX = ConfigFile.Bind("Render", "WatermarkX", -1f);
            CfgWatermarkY = ConfigFile.Bind("Render", "WatermarkY", -1f);

            CfgShowBindList = ConfigFile.Bind("Misc", "ShowBindList", true);
            CfgBindListX = ConfigFile.Bind("Misc", "BindListX", -1f);
            CfgBindListY = ConfigFile.Bind("Misc", "BindListY", -1f);

            CfgShowBombStatus = ConfigFile.Bind("Misc", "ShowBombStatus", true);
            CfgBombStatusX = ConfigFile.Bind("Misc", "BombStatusX", -1f);
            CfgBombStatusY = ConfigFile.Bind("Misc", "BombStatusY", -1f);

            CfgMenuScale = ConfigFile.Bind("Hud", "MenuScale", 1.0f,
                "Menu size as fraction of screen (0.25 = 25%, 2.0 = 200%).");
            CfgHudWatermark = ConfigFile.Bind("Hud", "Watermark", true);

            CfgMediaEnabled = ConfigFile.Bind("Media", "Enabled", false);
            CfgMediaX = ConfigFile.Bind("Media", "X", -1f);
            CfgMediaY = ConfigFile.Bind("Media", "Y", -1f);

            CfgBunnyhopEnabled = ConfigFile.Bind("Movement", "Bunnyhop", false);
            CfgBunnyhopMultiplier = ConfigFile.Bind("Movement", "BunnyhopMultiplier", 2f, "Native bhop boost multiplier (2x-5x).");
            
            CfgWeaponNoSpread = ConfigFile.Bind("Rage", "NoSpread", false);

            CfgAntiAimEnabled = ConfigFile.Bind("AntiAim", "Enabled", false);
            CfgAntiAimNetwork = ConfigFile.Bind("AntiAim", "Network", true,
                "Desync: spoof outgoing snapshots so other players see the rotation.");
            CfgAntiAimLocal = ConfigFile.Bind("AntiAim", "Local", false,
                "Also rotate the local third-person model (visible to yourself).");
            CfgAntiAimPitch = ConfigFile.Bind("AntiAim", "Pitch", 0f,
                "Model pitch in degrees (negative = up, positive = down).");
            CfgAntiAimYaw = ConfigFile.Bind("AntiAim", "Yaw", 0f,
                "Model yaw in degrees (-180..180).");
            CfgAntiAimMode = ConfigFile.Bind("AntiAim", "Mode", "Static",
                "Static, Spin, Jitter or Random.");
            CfgAntiAimSpeed = ConfigFile.Bind("AntiAim", "SpinSpeed", 360f,
                "Spin speed in degrees per second.");

            CfgSoundEspEnabled = ConfigFile.Bind("SoundESP", "Enabled", false);
            CfgSoundEspColor = ConfigFile.Bind("SoundESP", "Color", "46,125,255,220");
            CfgSoundEspRange = ConfigFile.Bind("SoundESP", "Range", 120f);
            CfgSoundEspDuration = ConfigFile.Bind("SoundESP", "Duration", 1.6f);

            CfgThirdPersonEnabled = ConfigFile.Bind("ThirdPerson", "Enabled", false);
            CfgThirdPersonDistance = ConfigFile.Bind("ThirdPerson", "Distance", 2.5f);
            CfgThirdPersonKey = ConfigFile.Bind("ThirdPerson", "Key", "None");
            CfgThirdPersonToggleMode = ConfigFile.Bind("ThirdPerson", "ToggleMode", false);

            CfgRageBotEnabled = ConfigFile.Bind("RageBot", "Enabled", false);
            CfgRageBotSilentAim = ConfigFile.Bind("RageBot", "SilentAim", true);
            CfgRageBotAutoShoot = ConfigFile.Bind("RageBot", "AutoShoot", true);
            CfgRageBotAutoWall = ConfigFile.Bind("RageBot", "AutoWall", false);
            CfgRageBotFov = ConfigFile.Bind("RageBot", "Fov", 180f);
            CfgRageBotKey = ConfigFile.Bind("RageBot", "Key", "None");
            CfgRageBotToggleMode = ConfigFile.Bind("RageBot", "ToggleMode", false);

            TeamFilter.ShowTr = CfgShowTr.Value;
            TeamFilter.ShowCt = CfgShowCt.Value;
            TeamFilter.ShowSpectator = CfgShowSpectator.Value;
            TeamFilter.OnlyEnemies = CfgOnlyEnemies.Value;
            TeamFilter.FixTeams = CfgFixTeams.Value;

            BindListState.Enabled = CfgShowBindList.Value;
            BindListState.Position = new Vector2(CfgBindListX.Value, CfgBindListY.Value);
            BombStatusRenderer.Enabled = CfgShowBombStatus.Value;
            BombStatusRenderer.Position = new Vector2(CfgBombStatusX.Value, CfgBombStatusY.Value);

            UiState.MenuSection = 0;

            ClassInjector.RegisterTypeInIl2Cpp<EspBehaviour>();
            ClassInjector.RegisterTypeInIl2Cpp<KeybindListener>();

            AddComponent<KeybindListener>();
            IL2CPPChainloader.AddUnityComponent<EspBehaviour>();

            Log.LogInfo("[ESP] Components added");
            Log.LogInfo("");
            Log.LogInfo("[Explode] Welcome to Explode DLC!");
            Log.LogInfo("");
            Log.LogInfo("   ,d88b.d88b,");
            Log.LogInfo("   88888888888");
            Log.LogInfo("   `Y8888888Y'      Made with love");
            Log.LogInfo("     `Y888Y'");
            Log.LogInfo("       `Y'");
            Log.LogInfo("");
        }
        catch (Exception e) { Log.LogError($"[ESP] Load EX: {e}"); }
    }
}
