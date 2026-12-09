using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MyDynamicESP;

public enum AntiAimPitch
{
    None = 0,
    Up = 1,
    Down = 2
}

public enum AntiAimYaw
{
    None = 0,
    Back = 1,
    Forward = 2,
    Left = 3,
    Right = 4
}

// Rotates the local character model only. The camera and AimingData are never
// touched, so the player's view and real aim stay exactly where they are while
// the body/head point elsewhere.
public static class AntiAimModule
{
    public static bool Enabled = false;
    public static AntiAimPitch Pitch = AntiAimPitch.None;
    public static AntiAimYaw Yaw = AntiAimYaw.None;

    private const int PC_CHARACTER_BIPED = 0x30;

    private const int BIPED_NECK = 0x28;
    private const int BIPED_SPINE = 0x30;
    private const int BIPED_HIP = 0x88;

    private const float MaxPitch = 85f;

    private static Transform _neck, _spine, _hip;
    private static Quaternion _neckBase, _spineBase, _hipBase;
    private static bool _hasBases;

    public static void Reset()
    {
        Restore();
    }

    public static void Update(Component localPlayer)
    {
        if (!Enabled || localPlayer == null || (Pitch == AntiAimPitch.None && Yaw == AntiAimYaw.None))
        {
            Restore();
            return;
        }

        try
        {
            IntPtr biped = Marshal.ReadIntPtr(localPlayer.Pointer, PC_CHARACTER_BIPED);
            if (biped == IntPtr.Zero) return;

            Transform neck = ReadTransform(biped, BIPED_NECK);
            Transform spine = ReadTransform(biped, BIPED_SPINE);
            Transform hip = ReadTransform(biped, BIPED_HIP);

            if (neck == null && spine == null && hip == null) return;

            bool changed = !_hasBases ||
                           !Same(neck, _neck) || !Same(spine, _spine) || !Same(hip, _hip);

            if (changed)
            {
                // If the bone set was replaced (respawn / scene load), restore
                // the old bones first so no offset leaks onto the new model.
                if (_hasBases) Restore();

                _neckBase = neck != null ? neck.localRotation : Quaternion.identity;
                _spineBase = spine != null ? spine.localRotation : Quaternion.identity;
                _hipBase = hip != null ? hip.localRotation : Quaternion.identity;

                _neck = neck;
                _spine = spine;
                _hip = hip;
                _hasBases = true;
            }

            float pitch = Pitch == AntiAimPitch.Up ? -MaxPitch
                        : Pitch == AntiAimPitch.Down ? MaxPitch
                        : 0f;

            float yaw = Yaw == AntiAimYaw.Back ? 180f
                      : Yaw == AntiAimYaw.Forward ? 0f
                      : Yaw == AntiAimYaw.Left ? -90f
                      : Yaw == AntiAimYaw.Right ? 90f
                      : 0f;

            if (spine != null)
                spine.localRotation = _spineBase * Quaternion.Euler(0f, yaw * 0.55f, 0f);
            if (neck != null)
                neck.localRotation = _neckBase * Quaternion.Euler(pitch, yaw * 0.30f, 0f);
            if (hip != null)
                hip.localRotation = _hipBase * Quaternion.Euler(0f, yaw * 0.75f, 0f);
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[AntiAim] model rotation failed: {e.Message}");
        }
    }

    private static void Restore()
    {
        if (!_hasBases) return;
        try
        {
            if (_neck != null) _neck.localRotation = _neckBase;
            if (_spine != null) _spine.localRotation = _spineBase;
            if (_hip != null) _hip.localRotation = _hipBase;
        }
        catch { }
        _neck = null;
        _spine = null;
        _hip = null;
        _hasBases = false;
    }

    private static Transform ReadTransform(IntPtr biped, int offset)
    {
        IntPtr ptr = Marshal.ReadIntPtr(biped, offset);
        if (ptr == IntPtr.Zero) return null;
        try { return new Transform(ptr); } catch { return null; }
    }

    private static bool Same(Transform a, Transform b)
    {
        if (a == null || b == null) return a == null && b == null;
        try { return a.Pointer == b.Pointer; } catch { return false; }
    }
}
