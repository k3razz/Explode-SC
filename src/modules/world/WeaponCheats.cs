using BepInEx.Configuration;
using Il2CppInterop.Runtime;
using System;
using System.Collections.Generic;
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

    // GunController -> typed GunParameters cache. The base pointer is usually
    // set too, but some weapons only populate this one, so we try both.
    private const int GUN_PARAMETERS_TYPED = 0x1A8;

    // GunController -> AccuracyData (runtime spread/recoil angle)
    private const int GUN_ACCURACY_DATA = 0x168;

    // GunParameters -> accurate range (int). Anything inside this range is
    // treated as fully accurate by the game, so a huge value removes spread
    // even for the additive dispersion curves.
    private const int GP_ACCURATE_RANGE = 0x118;

    // GunParameters -> recoil control (int).
    private const int GP_RECOIL_CONTROL = 0xD8;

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

    // One snapshot of every field we overwrite, captured the first time a
    // parameter asset is seen. Originals are never re-captured, so a value we
    // already zeroed can never be mistaken for the real asset default.
    private sealed class Saved
    {
        public IntPtr Params;
        public IntPtr Recoil;
        public float AccMultJump;
        public float AccMultCrouch;
        public float AccAimMult;
        public float AccAimMultCrouch;
        public float RecMultCrouch;
        public float RecAimMult;
        public float RecAimMultCrouch;
        public float RecoilHorizontal;
        public float RecoilVertical;
        public int AccurateRange;
        public int RecoilControl;
    }

    private static IntPtr _gun;        // GunController*
    private static IntPtr _params;     // GunParameters*
    private static IntPtr _recoil;     // RecoilParameters*

    private static readonly Dictionary<IntPtr, Saved> _orig = new();
    private static readonly HashSet<IntPtr> _applied = new();

    public static void Initialize(bool noSpread)
    {
        NoSpread = noSpread;
    }

    public static void SetNoSpread(bool enabled)
    {
        NoSpread = enabled;
        Persist(Plugin.CfgWeaponNoSpread, enabled);

        // Restore immediately instead of waiting for the next Update. This also
        // handles the case where the menu is open (the update still runs, but
        // doing it here guarantees the asset is clean the moment the toggle is
        // switched off).
        if (!enabled) RestoreAll();
        Plugin.LogSource?.LogInfo($"[Weapon] NoSpread {(enabled ? "enabled" : "disabled")}");
    }

    public static void Update(Component localPlayer)
    {
        if (!NoSpread)
        {
            RestoreAll();
            _gun = IntPtr.Zero;
            _params = IntPtr.Zero;
            _recoil = IntPtr.Zero;
            return;
        }

        if (localPlayer == null) return;

        IntPtr gun;
        IntPtr target;
        try
        {
            gun = ResolveGun(localPlayer.Pointer);
            target = ResolveParameters(gun);
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] Resolve skipped: {e.Message}");
            return;
        }

        if (gun == IntPtr.Zero || target == IntPtr.Zero) return;

        if (target != _params)
        {
            // Put the previous weapon back before touching the next one.
            if (_params != IntPtr.Zero) RestoreOne(_params);
            _params = target;
            _gun = gun;
        }

        if (!EnsureSaved(target)) return;
        if (_orig.TryGetValue(target, out Saved saved)) _recoil = saved.Recoil;

        ApplyNoSpread();
    }

    // Shared resolver for other modules (autowall / autoshoot). Succeeds as
    // long as the current weapon is a gun; parameters may still be zero if the
    // asset has not been assigned yet.
    public static bool TryGetCurrentGun(Component localPlayer, out IntPtr gun, out IntPtr parameters, out int penetrationPower)
    {
        gun = IntPtr.Zero;
        parameters = IntPtr.Zero;
        penetrationPower = 0;
        if (localPlayer == null) return false;

        try
        {
            gun = ResolveGun(localPlayer.Pointer);
            if (gun == IntPtr.Zero) return false;

            parameters = ResolveParameters(gun);
            if (parameters != IntPtr.Zero)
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

    // The two shorts at 0xE4/0xE6 are magazine and reserve. Read both so a
    // version that swaps their order cannot make us think the gun is empty.
    public static void GetAmmo(IntPtr gun, out int magazine, out int reserve)
    {
        magazine = 0;
        reserve = 0;
        if (gun == IntPtr.Zero) return;
        try
        {
            magazine = (short)Marshal.ReadInt16(gun, GUN_CURRENT_AMMO);
            reserve = (short)Marshal.ReadInt16(gun, GUN_CURRENT_AMMO + 2);
        }
        catch { }
    }

    private static IntPtr ResolveGun(IntPtr player)
    {
        if (player == IntPtr.Zero) return IntPtr.Zero;

        IntPtr weaponry = Marshal.ReadIntPtr(player, PC_WEAPONRY);
        if (weaponry == IntPtr.Zero) return IntPtr.Zero;

        IntPtr weapon = Marshal.ReadIntPtr(weaponry, WC_CURRENT_WEAPON);
        if (weapon == IntPtr.Zero) return IntPtr.Zero;

        // Only touch real guns; knives/equipment use a different parameter type.
        if (!IsClassOrSubclass(weapon, "GunController")) return IntPtr.Zero;

        _gun = weapon;
        return weapon;
    }

    private static IntPtr ResolveParameters(IntPtr weapon)
    {
        if (weapon == IntPtr.Zero) return IntPtr.Zero;

        // The typed cache (0x1A8) is the asset the gun actually uses for
        // spread/recoil; the base pointer is only a fallback.
        IntPtr typed = Marshal.ReadIntPtr(weapon, GUN_PARAMETERS_TYPED);
        if (typed != IntPtr.Zero && IsClassOrSubclass(typed, "GunParameters"))
            return typed;

        IntPtr parameters = Marshal.ReadIntPtr(weapon, WC_PARAMETERS);
        if (parameters != IntPtr.Zero && IsClassOrSubclass(parameters, "GunParameters"))
            return parameters;

        return IntPtr.Zero;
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

    private static bool IsClassOrSubclass(IntPtr obj, string expected)
    {
        try
        {
            IntPtr klass = IL2CPP.il2cpp_object_get_class(obj);
            for (int depth = 0; klass != IntPtr.Zero && depth < 16; depth++)
            {
                IntPtr name = IL2CPP.il2cpp_class_get_name(klass);
                if (name != IntPtr.Zero)
                {
                    string actual = Marshal.PtrToStringAnsi(name);
                    if (string.Equals(actual, expected, StringComparison.Ordinal)) return true;
                }
                klass = IL2CPP.il2cpp_class_get_parent(klass);
            }
        }
        catch { }
        return false;
    }

    // Captures the pristine values exactly once per parameter asset. Returns
    // false if the asset cannot be read.
    private static bool EnsureSaved(IntPtr parameters)
    {
        if (parameters == IntPtr.Zero) return false;
        if (_orig.ContainsKey(parameters)) return true;

        try
        {
            var s = new Saved { Params = parameters };
            s.Recoil = Marshal.ReadIntPtr(parameters, GP_RECOIL_PARAMETERS);

            s.AccMultJump = ReadFloat(parameters, GP_ACCURACY_MULT_ON_JUMP);
            s.AccMultCrouch = ReadFloat(parameters, GP_ACCURACY_MULT_ON_CROUCH);
            s.AccAimMult = ReadFloat(parameters, GP_ACCURACY_AIM_MULT);
            s.AccAimMultCrouch = ReadFloat(parameters, GP_ACCURACY_AIM_MULT_ON_CROUCH);
            s.RecMultCrouch = ReadFloat(parameters, GP_RECOIL_MULT_ON_CROUCH);
            s.RecAimMult = ReadFloat(parameters, GP_RECOIL_AIM_MULT);
            s.RecAimMultCrouch = ReadFloat(parameters, GP_RECOIL_AIM_MULT_ON_CROUCH);
            s.AccurateRange = Marshal.ReadInt32(parameters, GP_ACCURATE_RANGE);
            s.RecoilControl = Marshal.ReadInt32(parameters, GP_RECOIL_CONTROL);

            if (s.Recoil != IntPtr.Zero)
            {
                s.RecoilHorizontal = ReadFloat(s.Recoil, RP_HORIZONTAL_RANGE);
                s.RecoilVertical = ReadFloat(s.Recoil, RP_VERTICAL_RANGE);
            }

            _orig[parameters] = s;
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] could not snapshot parameters: {e.Message}");
            return false;
        }
    }

    private static void ApplyNoSpread()
    {
        if (_params == IntPtr.Zero) return;

        try
        {
            WriteFloat(_params, GP_ACCURACY_MULT_ON_JUMP, 0f);
            WriteFloat(_params, GP_ACCURACY_MULT_ON_CROUCH, 0f);
            WriteFloat(_params, GP_ACCURACY_AIM_MULT, 0f);
            WriteFloat(_params, GP_ACCURACY_AIM_MULT_ON_CROUCH, 0f);
            WriteFloat(_params, GP_RECOIL_MULT_ON_CROUCH, 0f);
            WriteFloat(_params, GP_RECOIL_AIM_MULT, 0f);
            WriteFloat(_params, GP_RECOIL_AIM_MULT_ON_CROUCH, 0f);

            // Treat the whole map as "accurate range" so the additive
            // dispersion curves cannot add spread at long distances.
            Marshal.WriteInt32(_params, GP_ACCURATE_RANGE, 1000000);
            Marshal.WriteInt32(_params, GP_RECOIL_CONTROL, 100);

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

            _applied.Add(_params);
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] NoSpread write failed: {e.Message}");
        }
    }

    private static void RestoreOne(IntPtr parameters)
    {
        if (parameters == IntPtr.Zero) { return; }

        if (!_orig.TryGetValue(parameters, out Saved s))
        {
            _applied.Remove(parameters);
            return;
        }

        try
        {
            WriteFloat(parameters, GP_ACCURACY_MULT_ON_JUMP, s.AccMultJump);
            WriteFloat(parameters, GP_ACCURACY_MULT_ON_CROUCH, s.AccMultCrouch);
            WriteFloat(parameters, GP_ACCURACY_AIM_MULT, s.AccAimMult);
            WriteFloat(parameters, GP_ACCURACY_AIM_MULT_ON_CROUCH, s.AccAimMultCrouch);
            WriteFloat(parameters, GP_RECOIL_MULT_ON_CROUCH, s.RecMultCrouch);
            WriteFloat(parameters, GP_RECOIL_AIM_MULT, s.RecAimMult);
            WriteFloat(parameters, GP_RECOIL_AIM_MULT_ON_CROUCH, s.RecAimMultCrouch);
            Marshal.WriteInt32(parameters, GP_ACCURATE_RANGE, s.AccurateRange);
            Marshal.WriteInt32(parameters, GP_RECOIL_CONTROL, s.RecoilControl);

            if (s.Recoil != IntPtr.Zero)
            {
                WriteFloat(s.Recoil, RP_HORIZONTAL_RANGE, s.RecoilHorizontal);
                WriteFloat(s.Recoil, RP_VERTICAL_RANGE, s.RecoilVertical);
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Weapon] Restore skipped: {e.Message}");
        }
        finally
        {
            _applied.Remove(parameters);
        }
    }

    private static void RestoreAll()
    {
        if (_applied.Count == 0) return;
        var pending = new List<IntPtr>(_applied);
        for (int i = 0; i < pending.Count; i++) RestoreOne(pending[i]);
        _applied.Clear();
    }

    // Called on scene change: drop live references but keep the pristine
    // snapshots. The old scene's assets are unloaded, so writing to them here
    // would be unsafe; the next scene's assets are captured fresh.
    public static void OnSceneChanged()
    {
        _gun = IntPtr.Zero;
        _params = IntPtr.Zero;
        _recoil = IntPtr.Zero;
        _applied.Clear();
    }

    public static void Clear()
    {
        RestoreAll();
        _gun = IntPtr.Zero;
        _params = IntPtr.Zero;
        _recoil = IntPtr.Zero;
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
