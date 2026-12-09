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

// Writes fake view angles into the local player's AimingData so the server
// sees a different look direction than the one used by the client camera.
public static class AntiAimModule
{
    public static bool Enabled = false;
    public static AntiAimPitch Pitch = AntiAimPitch.None;
    public static AntiAimYaw Yaw = AntiAimYaw.None;

    private const int PC_AIM_CONTROLLER = 0xD0;
    private const int AIM_AIMING_DATA = 0x80;
    private const int AIMDATA_CUR_AIM = 0x18;    // Vector3
    private const int AIMDATA_CUR_EULER = 0x24;  // Vector3

    private const float MaxPitch = 85f;

    private static bool _hasLast;
    private static Vector3 _lastWrite;
    private static float _lastPitchOffset;
    private static float _lastYawOffset;

    public static void Reset()
    {
        _hasLast = false;
        _lastWrite = Vector3.zero;
        _lastPitchOffset = 0f;
        _lastYawOffset = 0f;
    }

    public static void Update(Component localPlayer)
    {
        if (!Enabled || localPlayer == null)
        {
            Reset();
            return;
        }

        try
        {
            IntPtr aim = Marshal.ReadIntPtr(localPlayer.Pointer, PC_AIM_CONTROLLER);
            if (aim == IntPtr.Zero) return;

            IntPtr data = Marshal.ReadIntPtr(aim, AIM_AIMING_DATA);
            if (data == IntPtr.Zero) return;

            Vector3 current = ReadVector(data, AIMDATA_CUR_EULER);
            Vector3 baseEuler = current;

            // If the game did not overwrite our values since last frame,
            // remove the offset we applied so it does not accumulate.
            if (_hasLast && Vector3.Distance(current, _lastWrite) < 0.01f)
            {
                baseEuler.x -= _lastPitchOffset;
                baseEuler.y -= _lastYawOffset;
            }

            float pitchOffset = Pitch == AntiAimPitch.Up ? -MaxPitch
                              : Pitch == AntiAimPitch.Down ? MaxPitch
                              : 0f;

            float yawOffset = Yaw == AntiAimYaw.Back ? 180f
                            : Yaw == AntiAimYaw.Left ? -90f
                            : Yaw == AntiAimYaw.Right ? 90f
                            : 0f;

            Vector3 fake = new Vector3(baseEuler.x + pitchOffset, baseEuler.y + yawOffset, baseEuler.z);
            WriteVector(data, AIMDATA_CUR_EULER, fake);
            WriteVector(data, AIMDATA_CUR_AIM, fake);

            _lastWrite = fake;
            _lastPitchOffset = pitchOffset;
            _lastYawOffset = yawOffset;
            _hasLast = true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[AntiAim] write failed: {e.Message}");
        }
    }

    private static Vector3 ReadVector(IntPtr address, int offset)
    {
        float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset));
        float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset + 4));
        float z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset + 8));
        return new Vector3(x, y, z);
    }

    private static void WriteVector(IntPtr address, int offset, Vector3 value)
    {
        Marshal.WriteInt32(address, offset, BitConverter.SingleToInt32Bits(value.x));
        Marshal.WriteInt32(address, offset + 4, BitConverter.SingleToInt32Bits(value.y));
        Marshal.WriteInt32(address, offset + 8, BitConverter.SingleToInt32Bits(value.z));
    }
}
