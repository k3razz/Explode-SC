using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace MyDynamicESP;

// Named configs + a self-contained share code.
//
// Configs are stored as plain key/value dumps of every entry in explode.cfg so
// loading one restores the entire cheat state (all tabs, binds, colors,
// anti-aim mode, sound ESP ...). The share code packs the same values into a
// compact binary blob and base64url-encodes it, so it can be pasted into chat
// and imported on another machine without any server.
public static class ConfigManager
{
    private const string Extension = ".cfg";
    private const string CodePrefix = "EXP1-";
    private const byte CodeVersion = 1;

    public static string DirectoryPath
    {
        get
        {
            string root;
            try
            {
                root = Path.GetDirectoryName(Plugin.ConfigFile.ConfigFilePath);
                if (string.IsNullOrEmpty(root)) root = Paths.ConfigPath;
            }
            catch { root = Paths.ConfigPath; }

            return Path.Combine(root, "Explode", "Configs");
        }
    }

    public static void EnsureDirectory()
    {
        try { System.IO.Directory.CreateDirectory(DirectoryPath); } catch { }
    }

    public static List<string> List()
    {
        var result = new List<string>();
        try
        {
            EnsureDirectory();
            foreach (string file in System.IO.Directory.GetFiles(DirectoryPath, "*" + Extension))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!string.IsNullOrEmpty(name)) result.Add(name);
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return result;
    }

    public static bool Save(string name)
    {
        name = Sanitize(name);
        if (string.IsNullOrEmpty(name)) return false;

        try
        {
            EnsureDirectory();
            var lines = new List<string>();
            foreach (var entry in Plugin.ConfigFile.Values)
            {
                if (entry == null) continue;
                string section = entry.Definition.Section ?? "";
                string key = entry.Definition.Key ?? "";
                string value = FormatValue(entry.BoxedValue);
                lines.Add(section + "\t" + key + "\t" + value);
            }

            File.WriteAllLines(PathFor(name), lines);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[Config] save '{name}' failed: {e.Message}");
            return false;
        }
    }

    public static bool Load(string name)
    {
        name = Sanitize(name);
        if (string.IsNullOrEmpty(name)) return false;

        string path = PathFor(name);
        if (!File.Exists(path)) return false;

        try
        {
            var lookup = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in File.ReadAllLines(path))
            {
                if (string.IsNullOrEmpty(line)) continue;
                string[] parts = line.Split('\t');
                if (parts.Length < 3) continue;
                lookup[parts[0] + "\u0001" + parts[1]] = parts[2];
            }

            foreach (var entry in Plugin.ConfigFile.Values)
            {
                if (entry == null) continue;
                string id = (entry.Definition.Section ?? "") + "\u0001" + (entry.Definition.Key ?? "");
                if (!lookup.TryGetValue(id, out string text)) continue;
                TrySetValue(entry, text);
            }

            Plugin.ConfigFile.Save();
            Plugin.ApplyRuntimeConfig();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[Config] load '{name}' failed: {e.Message}");
            return false;
        }
    }

    public static bool Delete(string name)
    {
        name = Sanitize(name);
        if (string.IsNullOrEmpty(name)) return false;
        try
        {
            string path = PathFor(name);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch { return false; }
    }

    public static bool Exists(string name)
    {
        name = Sanitize(name);
        return !string.IsNullOrEmpty(name) && File.Exists(PathFor(name));
    }

    public static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        if (name.Length > 48) name = name.Substring(0, 48);
        if (name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            name = name.Substring(0, name.Length - Extension.Length);
        return name;
    }

    private static string PathFor(string name) => Path.Combine(DirectoryPath, name + Extension);

    private static string FormatValue(object value)
    {
        if (value == null) return "";
        if (value is bool b) return b ? "1" : "0";
        if (value is float f) return f.ToString("R", CultureInfo.InvariantCulture);
        if (value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    private static bool TrySetValue(ConfigEntryBase entry, string text)
    {
        try
        {
            Type type = entry.SettingType;
            object value;

            if (type == typeof(bool))
            {
                if (text == "1") value = true;
                else if (text == "0") value = false;
                else value = Convert.ToBoolean(text, CultureInfo.InvariantCulture);
            }
            else if (type == typeof(float))
            {
                value = float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            else if (type == typeof(double))
            {
                value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            else if (type == typeof(int))
            {
                value = int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            else
            {
                value = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
            }

            entry.BoxedValue = value;
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------ share code ---

    private static readonly ConfigEntryBase[] BoolEntries =
    {
        Plugin.CfgEspBoxes, Plugin.CfgEspNames, Plugin.CfgEspDistance, Plugin.CfgEspHealth,
        Plugin.CfgEspWeapons, Plugin.CfgOnlyEnemies, Plugin.CfgShowTr, Plugin.CfgShowCt,
        Plugin.CfgShowSpectator, Plugin.CfgFixTeams,
        Plugin.CfgChamsEnabled, Plugin.CfgChamsVisible, Plugin.CfgChamsNonVisible,
        Plugin.CfgAimbotEnabled, Plugin.CfgAimbotDrawFov, Plugin.CfgAimbotAimOnTeammates,
        Plugin.CfgAimbotToggleMode,
        Plugin.CfgWatermarkEnabled, Plugin.CfgShowBindList, Plugin.CfgShowBombStatus,
        Plugin.CfgHudWatermark,
        Plugin.CfgBunnyhopEnabled, Plugin.CfgWeaponNoSpread,
        Plugin.CfgAntiAimEnabled, Plugin.CfgAntiAimNetwork, Plugin.CfgAntiAimLocal,
        Plugin.CfgThirdPersonEnabled, Plugin.CfgThirdPersonToggleMode,
        Plugin.CfgRageBotEnabled, Plugin.CfgRageBotSilentAim, Plugin.CfgRageBotAutoShoot,
        Plugin.CfgRageBotAutoWall, Plugin.CfgRageBotToggleMode,
        Plugin.CfgSoundEspEnabled
    };

    private static readonly ConfigEntryBase[] FloatEntries =
    {
        Plugin.CfgAimbotFov, Plugin.CfgAimbotSensitivity,
        Plugin.CfgWatermarkX, Plugin.CfgWatermarkY,
        Plugin.CfgBindListX, Plugin.CfgBindListY,
        Plugin.CfgBombStatusX, Plugin.CfgBombStatusY,
        Plugin.CfgMenuScale, Plugin.CfgBunnyhopMultiplier,
        Plugin.CfgAntiAimPitch, Plugin.CfgAntiAimYaw, Plugin.CfgAntiAimSpeed,
        Plugin.CfgThirdPersonDistance, Plugin.CfgRageBotFov,
        Plugin.CfgSoundEspRange, Plugin.CfgSoundEspDuration
    };

    private static readonly ConfigEntryBase[] ColorEntries =
    {
        Plugin.CfgEspBoxColor, Plugin.CfgEspBoxFill, Plugin.CfgEspBoxOutline,
        Plugin.CfgChamsTeamVisible, Plugin.CfgChamsEnemyVisible,
        Plugin.CfgChamsTeamNonVisible, Plugin.CfgChamsEnemyNonVisible,
        Plugin.CfgSoundEspColor
    };

    private static readonly ConfigEntryBase[] KeyEntries =
    {
        Plugin.CfgAimbotKey, Plugin.CfgThirdPersonKey, Plugin.CfgRageBotKey
    };

    public static string CreateShareCode()
    {
        try
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((byte)'E');
                w.Write(CodeVersion);

                int boolBytes = (BoolEntries.Length + 7) / 8;
                var bits = new byte[boolBytes];
                for (int i = 0; i < BoolEntries.Length; i++)
                {
                    if (GetBool(BoolEntries[i])) bits[i / 8] |= (byte)(1 << (i % 8));
                }
                w.Write(bits);

                foreach (var e in FloatEntries) w.Write(GetFloat(e));

                foreach (var e in ColorEntries)
                {
                    Color c = EspModule.ParseColor(GetString(e), Color.white);
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255));
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255));
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255));
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(c.a * 255f), 0, 255));
                }

                foreach (var e in KeyEntries)
                {
                    int key = 0;
                    Enum.TryParse(GetString(e), out KeyCode kc);
                    key = (int)kc;
                    w.Write((ushort)Mathf.Clamp(key, 0, ushort.MaxValue));
                }

                int bone = 0;
                Enum.TryParse(GetString(Plugin.CfgAimbotBone), out AimBone ab);
                bone = (int)ab;
                w.Write((byte)Mathf.Clamp(bone, 0, 255));

                int mode = 0;
                Enum.TryParse(GetString(Plugin.CfgAntiAimMode), out AntiAimMode am);
                mode = (int)am;
                w.Write((byte)Mathf.Clamp(mode, 0, 255));

                byte[] payload = ms.ToArray();
                byte checksum = 0;
                for (int i = 0; i < payload.Length; i++) checksum ^= payload[i];
                w.Write(checksum);

                return CodePrefix + ToBase64Url(ms.ToArray());
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[Config] share code failed: {e.Message}");
            return null;
        }
    }

    public static bool ImportShareCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;

        try
        {
            code = code.Trim();
            if (code.StartsWith(CodePrefix, StringComparison.OrdinalIgnoreCase))
                code = code.Substring(CodePrefix.Length);

            byte[] data = FromBase64Url(code);
            if (data == null) return false;

            // Reject truncated, oversized, or future-layout payloads before
            // changing any live settings. This keeps imports all-or-nothing.
            int boolBytesExpected = (BoolEntries.Length + 7) / 8;
            int expectedLength = 2 + boolBytesExpected +
                FloatEntries.Length * sizeof(float) +
                ColorEntries.Length * 4 +
                KeyEntries.Length * sizeof(ushort) + 2 + 1;
            if (data.Length != expectedLength) return false;

            int checksum = data[data.Length - 1];
            int calc = 0;
            for (int i = 0; i < data.Length - 1; i++) calc ^= data[i];
            if (checksum != calc) return false;

            using (var ms = new MemoryStream(data, 0, data.Length - 1))
            using (var r = new BinaryReader(ms))
            {
                if (r.ReadByte() != (byte)'E') return false;
                if (r.ReadByte() != CodeVersion) return false;

                int boolBytes = (BoolEntries.Length + 7) / 8;
                byte[] bits = r.ReadBytes(boolBytes);
                for (int i = 0; i < BoolEntries.Length; i++)
                {
                    bool value = (bits[i / 8] & (1 << (i % 8))) != 0;
                    BoolEntries[i].BoxedValue = value;
                }

                foreach (var e in FloatEntries)
                    e.BoxedValue = r.ReadSingle();

                var colors = new Color[ColorEntries.Length];
                for (int i = 0; i < ColorEntries.Length; i++)
                {
                    byte cr = r.ReadByte(), cg = r.ReadByte(), cb = r.ReadByte(), ca = r.ReadByte();
                    colors[i] = new Color(cr / 255f, cg / 255f, cb / 255f, ca / 255f);
                }

                for (int i = 0; i < ColorEntries.Length; i++)
                    ColorEntries[i].BoxedValue = EspModule.FormatColor(colors[i]);

                foreach (var e in KeyEntries)
                {
                    ushort value = r.ReadUInt16();
                    e.BoxedValue = ((KeyCode)value).ToString();
                }

                byte boneValue = r.ReadByte();
                Plugin.CfgAimbotBone.BoxedValue = ((AimBone)boneValue).ToString();

                byte modeValue = r.ReadByte();
                if (modeValue > (byte)AntiAimMode.Random) modeValue = 0;
                Plugin.CfgAntiAimMode.BoxedValue = ((AntiAimMode)modeValue).ToString();
            }

            Plugin.ConfigFile.Save();
            Plugin.ApplyRuntimeConfig();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[Config] import failed: {e.Message}");
            return false;
        }
    }

    private static bool GetBool(ConfigEntryBase e)
    {
        try { return Convert.ToBoolean(e.BoxedValue); } catch { return false; }
    }

    private static float GetFloat(ConfigEntryBase e)
    {
        try { return Convert.ToSingle(e.BoxedValue, CultureInfo.InvariantCulture); }
        catch { return 0f; }
    }

    private static string GetString(ConfigEntryBase e)
    {
        try { return Convert.ToString(e.BoxedValue, CultureInfo.InvariantCulture) ?? ""; }
        catch { return ""; }
    }

    private static string ToBase64Url(byte[] data)
    {
        string s = Convert.ToBase64String(data);
        return s.TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        try { return Convert.FromBase64String(s); }
        catch { return null; }
    }
}
