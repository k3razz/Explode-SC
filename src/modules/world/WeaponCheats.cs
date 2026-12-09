using BepInEx.Configuration;
using Il2CppInterop.Runtime;
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MyDynamicESP;

// Real weapon-parameter writer for StandChillow (IL2CPP).
// Resolves the local player's active GunController and writes the live
// GunParameters asset. Originals are saved once per weapon asset and
// restored when the feature is switched off or the weapon changes.
public static class WeaponCheats
{
    public static bool NoSpread { get; private set; }

    // The currently resolved GunController pointer, used by the silent-aim
    // Harmony hooks to make sure only our own gun is redirected.
    public static IntPtr CurrentGun => _gun;

    // PlayerController -> WeaponryController -> current WeaponController
    private const int PC_WEAPONRY = 0xD8;
    private const int WC_CURRENT_WEAPON = 0x98;

    // WeaponController (base) -> WeaponParameters asset
    private const int WC_PARAMETERS = 0xA8;

    // GunController -> AccuracyData (runtime spread/recoil angle)
    private const int GUN_ACCURACY_DATA = 0x168;

    // GunController -> current ammo (short)
    private const int GUN_CURRENT_AMMO = 0xE4;

    // GunParameters fields
    private const int GP_RECOIL_PARAMETERS = 0xE0;
    private const int GP_ACCURACY_MULT_ON_JUMP = 0xF0;
    private const int GP_ACCURACY_MULT_ON_CROUCH = 0x104;
    private const int GP_RECOIL_MULT_ON_CROUCH = 0x100;
    private const int GP_ACCURACY_AIM_MULT = 0x10C;
    private const int GP_RECOIL_AIM_MULT = 0x108;
    private const int GP_RECOIL_AIM_MULT_ON_CROUCH = 0x110;
    private const int GP_ACCURACY_AIM_MULT_ON_CROUCH = 0x114;
    private const int GP_PENETRATION_POWER = 0x12C;

    // RecoilParameters fields
    private const int RP_HORIZONTAL_RANGE = 0x10;
    private const int RP_VERTICAL_RANGE = 0x14;

    // AccuracyData fields
    private const int AD_ACCURACY_ANGLE = 0x10;
    private const int AD_RECOIL_ANGLE = 0x14;

    private static IntPtr _gun;        // GunController*
    private static IntPtr _params;     // GunParameters*
    private static IntPtr _recoil;     // RecoilParameters*
    private static bool _saved;

    private static float _oAccMultJump;
    private static float _oAccMultCrouch;
    private static float _oAccAimMult;
    private static float _oAccAimMultCrouch;
    private static float _oRecMultCrouch;
    private static float _oRecAimMult;
    private static float _oRecAimMultCrouch;
    private static float _oRecoilHorizontal;
    private static float _oRecoilVertical;

    public static void Initialize(bool noSpread)
    {
        NoSpread = noSpread;
    }

    public static void SetNoSpread(bool enabled)
    {
        NoSpread = enabled;
        Persist(Plugin.CfgWeaponNoSpread, enabled);
    }

    public static void Update(Component localPlayer)
    {
        if (!NoSpread)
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

        ApplyNoSpread(true);
    }

    // Shared resolver for other modules (autowall / autoshoot).
    public static bool TryGetCurrentGun(Component localPlayer, out IntPtr gun, out IntPtr parameters, out int penetrationPower)
    {
        gun = IntPtr.Zero;
        parameters = IntPtr.Zero;
        penetrationPower = 0;
        if (localPlayer == null) return false;

        try
        {
            parameters = Resolve(localPlayer.Pointer);
            gun = _gun;
            if (parameters == IntPtr.Zero) return false;
            penetrationPower = Marshal.ReadInt32(parameters, GP_PENETRATION_POWER);
            return true;
        }
        catch { return false; }
    }

    // Reads the display name of the player's current weapon. The game stores a
    // managed string pointer on WeaponController (0x90).
    public static string ReadWeaponName(IntPtr player)
    {
        try
        {
            if (player == IntPtr.Zero) return null;
            IntPtr weaponry = Marshal.ReadIntPtr(player, PC_WEAPONRY);
            if (weaponry == IntPtr.Zero) return null;
            IntPtr weapon = Marshal.ReadIntPtr(weaponry, WC_CURRENT_WEAPON);
            if (weapon == IntPtr.Zero) return null;
            IntPtr namePtr = Marshal.ReadIntPtr(weapon, 0x90);
            return ReadIl2CppString(namePtr);
        }
        catch { return null; }
    }

    // IL2CPP System.String layout: [klass][monitor][length @0x10][utf16 chars @0x14].
    public static string ReadIl2CppString(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return null;
        try
        {
            int length = Marshal.ReadInt32(ptr, 0x10);
            if (length <= 0 || length > 128) return null;
            return Marshal.PtrToStringUni(ptr + 0x14, length);
        }
        catch { return null; }
    }

    public static int GetCurrentAmmo(IntPtr gun)
    {
        try { return gun == IntPtr.Zero ? 0 : (short)Marshal.ReadInt16(gun, GUN_CURRENT_AMMO); }
        catch { return 0; }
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

    private static void Restore()
    {
        if (!_saved) return;
        try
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
}
