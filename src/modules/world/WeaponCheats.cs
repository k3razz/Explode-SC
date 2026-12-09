using BepInEx.Configuration;
using Il2CppInterop.Runtime;
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MyDynamicESP;

// Real weapon-parameter writer for StandChillow (IL2CPP).
// Resolves the local player's active GunController and writes the live
// GunParameters asset. Originals are saved once per weapon asset and
// restored when a feature is switched off or the weapon changes.
public static class WeaponCheats
{
    public static bool NoSpread { get; private set; }
    public static bool MaxPenetration { get; private set; }

    // PlayerController -> WeaponryController -> current WeaponController
    private const int PC_WEAPONRY = 0xD8;
    private const int WC_CURRENT_WEAPON = 0x98;

    // WeaponController (base) -> WeaponParameters asset
    private const int WC_PARAMETERS = 0xA8;

    // GunController -> AccuracyData (runtime spread/recoil angle)
    private const int GUN_ACCURACY_DATA = 0x168;

    // GunParameters fields
    private const int GP_HIT_RANGE = 0xD0;
    private const int GP_RECOIL_PARAMETERS = 0xE0;
    private const int GP_ACCURACY_MULT_ON_JUMP = 0xF0;
    private const int GP_ACCURACY_MULT_ON_CROUCH = 0x104;
    private const int GP_RECOIL_MULT_ON_CROUCH = 0x100;
    private const int GP_ACCURACY_AIM_MULT = 0x10C;
    private const int GP_RECOIL_AIM_MULT = 0x108;
    private const int GP_RECOIL_AIM_MULT_ON_CROUCH = 0x110;
    private const int GP_ACCURACY_AIM_MULT_ON_CROUCH = 0x114;
    private const int GP_ACCURATE_RANGE = 0x118;
    private const int GP_ARMOR_PENETRATION = 0x128;
    private const int GP_PENETRATION_POWER = 0x12C;

    // RecoilParameters fields
    private const int RP_HORIZONTAL_RANGE = 0x10;
    private const int RP_VERTICAL_RANGE = 0x14;

    // AccuracyData fields
    private const int AD_ACCURACY_ANGLE = 0x10;
    private const int AD_RECOIL_ANGLE = 0x14;

    private const float MaxHitRange = 100000f;
    private const float MaxArmorPenetration = 100f;
    private const int MaxPenetrationPower = 1000;
    private const int MaxAccurateRange = 100000;

    private static IntPtr _gun;        // GunController*
    private static IntPtr _params;     // GunParameters*
    private static IntPtr _recoil;     // RecoilParameters*
    private static bool _saved;

    private static float _oHitRange;
    private static float _oArmorPenetration;
    private static int _oPenetrationPower;
    private static int _oAccurateRange;

    private static float _oAccMultJump;
    private static float _oAccMultCrouch;
    private static float _oAccAimMult;
    private static float _oAccAimMultCrouch;
    private static float _oRecMultCrouch;
    private static float _oRecAimMult;
    private static float _oRecAimMultCrouch;
    private static float _oRecoilHorizontal;
    private static float _oRecoilVertical;

    private static string _notificationText;
    private static float _notificationUntil;
    private static GUIStyle _notificationStyle;

    public static void Initialize(bool noSpread, bool maxPenetration)
    {
        NoSpread = noSpread;
        MaxPenetration = maxPenetration;
    }

    public static void SetNoSpread(bool enabled)
    {
        NoSpread = enabled;
        Persist(Plugin.CfgWeaponNoSpread, enabled);
        Notify("NoSpread", enabled);
    }

    public static void SetMaxPenetration(bool enabled)
    {
        MaxPenetration = enabled;
        Persist(Plugin.CfgWeaponMaxPenetration, enabled);
        Notify("Max Penetration", enabled);
    }

    public static void Update(Component localPlayer)
    {
        if (!NoSpread && !MaxPenetration)
        {
            Restore();
            return;
        }

        if (localPlayer == null) return;

        IntPtr target;
        try { target = Resolve(localPlayer.Pointer); }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] Resolve skipped: {e.Message}");
            return;
        }

        if (target == IntPtr.Zero) return;

        if (target != _params)
        {
            Restore();
            SaveOriginals(target);
        }

        ApplyNoSpread(NoSpread);
        ApplyMaxPenetration(MaxPenetration);
    }

    private static IntPtr Resolve(IntPtr player)
    {
        if (player == IntPtr.Zero) return IntPtr.Zero;

        IntPtr weaponry = Marshal.ReadIntPtr(player, PC_WEAPONRY);
        if (weaponry == IntPtr.Zero) return IntPtr.Zero;

        IntPtr weapon = Marshal.ReadIntPtr(weaponry, WC_CURRENT_WEAPON);
        if (weapon == IntPtr.Zero) return IntPtr.Zero;

        // Only touch real guns; knives/equipment use a different parameter type.
        if (!IsClass(weapon, "GunController")) return IntPtr.Zero;

        IntPtr parameters = Marshal.ReadIntPtr(weapon, WC_PARAMETERS);
        if (parameters == IntPtr.Zero) return IntPtr.Zero;
        if (!IsClass(parameters, "GunParameters")) return IntPtr.Zero;

        _gun = weapon;
        return parameters;
    }

    private static bool IsClass(IntPtr obj, string expected)
    {
        try
        {
            IntPtr klass = IL2CPP.il2cpp_object_get_class(obj);
            if (klass == IntPtr.Zero) return false;
            IntPtr name = IL2CPP.il2cpp_class_get_name(klass);
            if (name == IntPtr.Zero) return false;
            string actual = Marshal.PtrToStringAnsi(name);
            return string.Equals(actual, expected, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static void SaveOriginals(IntPtr parameters)
    {
        _params = parameters;
        _recoil = Marshal.ReadIntPtr(parameters, GP_RECOIL_PARAMETERS);

        _oHitRange = ReadFloat(parameters, GP_HIT_RANGE);
        _oArmorPenetration = ReadFloat(parameters, GP_ARMOR_PENETRATION);
        _oPenetrationPower = Marshal.ReadInt32(parameters, GP_PENETRATION_POWER);
        _oAccurateRange = Marshal.ReadInt32(parameters, GP_ACCURATE_RANGE);

        _oAccMultJump = ReadFloat(parameters, GP_ACCURACY_MULT_ON_JUMP);
        _oAccMultCrouch = ReadFloat(parameters, GP_ACCURACY_MULT_ON_CROUCH);
        _oAccAimMult = ReadFloat(parameters, GP_ACCURACY_AIM_MULT);
        _oAccAimMultCrouch = ReadFloat(parameters, GP_ACCURACY_AIM_MULT_ON_CROUCH);
        _oRecMultCrouch = ReadFloat(parameters, GP_RECOIL_MULT_ON_CROUCH);
        _oRecAimMult = ReadFloat(parameters, GP_RECOIL_AIM_MULT);
        _oRecAimMultCrouch = ReadFloat(parameters, GP_RECOIL_AIM_MULT_ON_CROUCH);

        if (_recoil != IntPtr.Zero)
        {
            _oRecoilHorizontal = ReadFloat(_recoil, RP_HORIZONTAL_RANGE);
            _oRecoilVertical = ReadFloat(_recoil, RP_VERTICAL_RANGE);
        }

        _saved = true;
    }

    private static void ApplyNoSpread(bool enabled)
    {
        try
        {
            if (enabled)
            {
                WriteFloat(_params, GP_ACCURACY_MULT_ON_JUMP, 0f);
                WriteFloat(_params, GP_ACCURACY_MULT_ON_CROUCH, 0f);
                WriteFloat(_params, GP_ACCURACY_AIM_MULT, 0f);
                WriteFloat(_params, GP_ACCURACY_AIM_MULT_ON_CROUCH, 0f);
                WriteFloat(_params, GP_RECOIL_MULT_ON_CROUCH, 0f);
                WriteFloat(_params, GP_RECOIL_AIM_MULT, 0f);
                WriteFloat(_params, GP_RECOIL_AIM_MULT_ON_CROUCH, 0f);

                if (_recoil != IntPtr.Zero)
                {
                    WriteFloat(_recoil, RP_HORIZONTAL_RANGE, 0f);
                    WriteFloat(_recoil, RP_VERTICAL_RANGE, 0f);
                }

                // Runtime spread applied on the gun itself, zeroed right before firing.
                if (_gun != IntPtr.Zero)
                {
                    IntPtr accuracy = Marshal.ReadIntPtr(_gun, GUN_ACCURACY_DATA);
                    if (accuracy != IntPtr.Zero)
                    {
                        WriteFloat(accuracy, AD_ACCURACY_ANGLE, 0f);
                        WriteFloat(accuracy, AD_RECOIL_ANGLE, 0f);
                    }
                }
            }
            else
            {
                WriteFloat(_params, GP_ACCURACY_MULT_ON_JUMP, _oAccMultJump);
                WriteFloat(_params, GP_ACCURACY_MULT_ON_CROUCH, _oAccMultCrouch);
                WriteFloat(_params, GP_ACCURACY_AIM_MULT, _oAccAimMult);
                WriteFloat(_params, GP_ACCURACY_AIM_MULT_ON_CROUCH, _oAccAimMultCrouch);
                WriteFloat(_params, GP_RECOIL_MULT_ON_CROUCH, _oRecMultCrouch);
                WriteFloat(_params, GP_RECOIL_AIM_MULT, _oRecAimMult);
                WriteFloat(_params, GP_RECOIL_AIM_MULT_ON_CROUCH, _oRecAimMultCrouch);

                if (_recoil != IntPtr.Zero)
                {
                    WriteFloat(_recoil, RP_HORIZONTAL_RANGE, _oRecoilHorizontal);
                    WriteFloat(_recoil, RP_VERTICAL_RANGE, _oRecoilVertical);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] NoSpread write failed: {e.Message}");
        }
    }

    private static void ApplyMaxPenetration(bool enabled)
    {
        try
        {
            if (enabled)
            {
                WriteFloat(_params, GP_HIT_RANGE, MaxHitRange);
                WriteFloat(_params, GP_ARMOR_PENETRATION, MaxArmorPenetration);
                Marshal.WriteInt32(_params, GP_PENETRATION_POWER, MaxPenetrationPower);
                Marshal.WriteInt32(_params, GP_ACCURATE_RANGE, MaxAccurateRange);
            }
            else
            {
                WriteFloat(_params, GP_HIT_RANGE, _oHitRange);
                WriteFloat(_params, GP_ARMOR_PENETRATION, _oArmorPenetration);
                Marshal.WriteInt32(_params, GP_PENETRATION_POWER, _oPenetrationPower);
                Marshal.WriteInt32(_params, GP_ACCURATE_RANGE, _oAccurateRange);
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] Penetration write failed: {e.Message}");
        }
    }

    private static void Restore()
    {
        if (!_saved) return;
        try
        {
            WriteFloat(_params, GP_HIT_RANGE, _oHitRange);
            WriteFloat(_params, GP_ARMOR_PENETRATION, _oArmorPenetration);
            Marshal.WriteInt32(_params, GP_PENETRATION_POWER, _oPenetrationPower);
            Marshal.WriteInt32(_params, GP_ACCURATE_RANGE, _oAccurateRange);

            WriteFloat(_params, GP_ACCURACY_MULT_ON_JUMP, _oAccMultJump);
            WriteFloat(_params, GP_ACCURACY_MULT_ON_CROUCH, _oAccMultCrouch);
            WriteFloat(_params, GP_ACCURACY_AIM_MULT, _oAccAimMult);
            WriteFloat(_params, GP_ACCURACY_AIM_MULT_ON_CROUCH, _oAccAimMultCrouch);
            WriteFloat(_params, GP_RECOIL_MULT_ON_CROUCH, _oRecMultCrouch);
            WriteFloat(_params, GP_RECOIL_AIM_MULT, _oRecAimMult);
            WriteFloat(_params, GP_RECOIL_AIM_MULT_ON_CROUCH, _oRecAimMultCrouch);

            if (_recoil != IntPtr.Zero)
            {
                WriteFloat(_recoil, RP_HORIZONTAL_RANGE, _oRecoilHorizontal);
                WriteFloat(_recoil, RP_VERTICAL_RANGE, _oRecoilVertical);
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] Restore skipped: {e.Message}");
        }
        finally
        {
            _gun = IntPtr.Zero;
            _params = IntPtr.Zero;
            _recoil = IntPtr.Zero;
            _saved = false;
        }
    }

    // Called on scene change: drop references without writing to unloaded assets.
    public static void OnSceneChanged()
    {
        _gun = IntPtr.Zero;
        _params = IntPtr.Zero;
        _recoil = IntPtr.Zero;
        _saved = false;
    }

    public static void Clear()
    {
        Restore();
    }

    private static float ReadFloat(IntPtr address, int offset)
    {
        return BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset));
    }

    private static void WriteFloat(IntPtr address, int offset, float value)
    {
        Marshal.WriteInt32(address, offset, BitConverter.SingleToInt32Bits(value));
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
            _notificationStyle = new GUIStyle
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
