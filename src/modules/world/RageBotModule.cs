using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MyDynamicESP;

// Ragebot: silent aim + automatic fire. Target selection is shared with the
// regular aimbot bone helper, while the shot itself is triggered through the
// game's GunController.xsy() native method.
public static class RageBotModule
{
    public static bool Enabled = false;
    public static bool SilentAim = true;
    public static bool AutoShoot = true;
    public static bool AutoWall = false;
    public static float Fov = 180f;

    public static bool HasTarget { get; private set; }
    public static Vector3 AimPoint { get; private set; }
    public static Tracked Target { get; private set; }

    private const int PC_AIM_CONTROLLER = 0xD0;
    private const int AIM_AIMING_DATA = 0x80;
    private const int AIMDATA_CUR_AIM = 0x18;
    private const int AIMDATA_CUR_EULER = 0x24;

    private const int GP_FIRE_RATE = 0xD4;
    private const int GP_PENETRATION_POWER = 0x12C;

    private const float MaxPitch = 89f;

    private static float _nextShot;
    private static float _fireRateInterval = 0.1f;
    private static Type _gunType;
    private static MethodInfo _fireMethod;
    private static bool _fireResolveFailed;
    private static bool _proxyFailed;

    public static bool IsActive =>
        Enabled && (KeybindState.RageBot.Key == KeyCode.None || KeybindState.RageBot.Active);

    public static void Reset()
    {
        HasTarget = false;
        Target = null;
        AimPoint = Vector3.zero;
        _nextShot = 0f;
    }

    public static void Update(Camera cam, int localTeam, Dictionary<int, Tracked> tracked, Component localPlayer)
    {
        if (!IsActive || cam == null || localPlayer == null)
        {
            Reset();
            return;
        }

        Target = FindBestTarget(cam, tracked, localTeam);
        HasTarget = Target != null && Target.Transform != null;
        if (!HasTarget)
        {
            AimPoint = Vector3.zero;
            return;
        }

        AimPoint = AimbotModule.GetAimPoint(Target);
        if (AimPoint == Vector3.zero) { HasTarget = false; return; }

        if (!WeaponCheats.TryGetCurrentGun(localPlayer, out IntPtr gun, out IntPtr parameters, out float penetrationPower))
            return;

        float interval = ReadFireRate(parameters);
        _fireRateInterval = interval;

        bool userFire = false;
        try
        {
            var mouse = Mouse.current;
            userFire = mouse != null && mouse.leftButton.isPressed;
        }
        catch { }

        bool wantAutoFire = AutoShoot && Time.unscaledTime >= _nextShot;
        if (!wantAutoFire && !userFire) return;

        bool blocked = IsBlocked(cam, AimPoint, Target, localPlayer, out float distance);
        bool canPenetrate = penetrationPower > 0;
        if (blocked && !(AutoWall && canPenetrate)) return;

        if (SilentAim)
            ApplySilentAim(localPlayer, cam, AimPoint);

        if (wantAutoFire)
        {
            if (TryFire(gun))
                _nextShot = Time.unscaledTime + _fireRateInterval;
        }
    }

    private static float ReadFireRate(IntPtr parameters)
    {
        try
        {
            // GunParameters._fireRate is an int (rounds per minute).
            int rpm = Marshal.ReadInt32(parameters, GP_FIRE_RATE);
            if (rpm > 0) return Mathf.Clamp(60f / rpm, 0.03f, 1f);
        }
        catch { }
        return 0.1f;
    }

    private static Tracked FindBestTarget(Camera cam, Dictionary<int, Tracked> tracked, int localTeam)
    {
        Tracked best = null;
        float bestDistSq = float.MaxValue;
        Vector2 center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        float radius = Mathf.Clamp(Fov, 1f, 360f) * (Screen.height / 180f);
        float radiusSq = radius * radius;

        foreach (var t in tracked.Values)
        {
            if (t == null || t.Transform == null) continue;
            try { if (!t.Transform.gameObject.activeInHierarchy) continue; } catch { continue; }

            if (localTeam > 0 && t.Team > 0 && t.Team == localTeam) continue;

            Vector3 point = AimbotModule.GetAimPoint(t);
            Vector3 screen = cam.WorldToScreenPoint(point);
            if (screen.z <= 0f) continue;

            Vector2 delta = new Vector2(screen.x - center.x, screen.y - center.y);
            float distSq = delta.sqrMagnitude;
            if (distSq > radiusSq || distSq >= bestDistSq) continue;

            bestDistSq = distSq;
            best = t;
        }

        return best;
    }

    // Returns true when world geometry blocks the shot before the target.
    private static bool IsBlocked(Camera cam, Vector3 point, Tracked target, Component localPlayer, out float distance)
    {
        distance = 0f;
        Vector3 origin = cam.transform.position;
        Vector3 dir = point - origin;
        distance = dir.magnitude;
        if (distance < 0.01f) return false;
        dir /= distance;

        Transform localTransform = null;
        try { localTransform = localPlayer != null ? localPlayer.transform : null; } catch { }
        Transform targetTransform = target != null ? target.Transform : null;

        try
        {
            var hits = Physics.RaycastAll(origin, dir, distance + 0.1f, ~0, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            Collider nearestCollider = null;

            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance < 0.1f) continue;
                var col = hit.collider;
                if (col == null) continue;

                Transform ht = col.transform;
                if (localTransform != null && (ht == localTransform || ht.IsChildOf(localTransform))) continue;

                if (hit.distance < nearest)
                {
                    nearest = hit.distance;
                    nearestCollider = col;
                }
            }

            if (nearestCollider == null) return false;
            if (targetTransform != null && (nearestCollider.transform == targetTransform ||
                                            nearestCollider.transform.IsChildOf(targetTransform)))
                return false;

            return true;
        }
        catch { return false; }
    }

    private static void ApplySilentAim(Component localPlayer, Camera cam, Vector3 point)
    {
        try
        {
            IntPtr aim = Marshal.ReadIntPtr(localPlayer.Pointer, PC_AIM_CONTROLLER);
            if (aim == IntPtr.Zero) return;

            IntPtr data = Marshal.ReadIntPtr(aim, AIM_AIMING_DATA);
            if (data == IntPtr.Zero) return;

            Vector3 origin = cam.transform.position;
            Vector3 dir = point - origin;
            if (dir.sqrMagnitude < 0.0001f) return;
            dir.Normalize();

            float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
            pitch = Mathf.Clamp(pitch, -MaxPitch, MaxPitch);

            Vector3 angles = new Vector3(pitch, yaw, 0f);
            WriteVector(data, AIMDATA_CUR_EULER, angles);
            WriteVector(data, AIMDATA_CUR_AIM, angles);
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[RageBot] silent aim failed: {e.Message}");
        }
    }

    private static bool TryFire(IntPtr gun)
    {
        if (gun == IntPtr.Zero) return false;

        if (_fireMethod == null && !_fireResolveFailed)
            ResolveFireMethod();

        if (_fireMethod == null) return false;
        if (_proxyFailed) return false;

        try
        {
            object proxy = Activator.CreateInstance(_gunType, new object[] { gun });
            if (proxy == null) return false;
            _fireMethod.Invoke(proxy, null);
            return true;
        }
        catch (Exception e)
        {
            _proxyFailed = true;
            Plugin.LogSource?.LogDebug($"[RageBot] fire invoke failed: {e.Message}");
            return false;
        }
    }

    private static void ResolveFireMethod()
    {
        try
        {
            Type type = FindTypeByName("GunController");
            if (type == null) { _fireResolveFailed = true; return; }

            _gunType = type;
            _fireMethod = type.GetMethod("xsy", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (_fireMethod == null)
                _fireMethod = type.GetMethod("xte", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);

            if (_fireMethod == null)
            {
                _fireResolveFailed = true;
                Plugin.LogSource?.LogInfo("[RageBot] GunController fire method not found");
            }
        }
        catch (Exception e)
        {
            _fireResolveFailed = true;
            Plugin.LogSource?.LogDebug($"[RageBot] resolve fire failed: {e.Message}");
        }
    }

    private static Type FindTypeByName(string shortName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var direct = asm.GetType(shortName);
                if (direct != null) return direct;
            }
            catch { }

            try
            {
                foreach (var t in asm.GetTypes())
                    if (t.Name == shortName) return t;
            }
            catch { }
        }
        return null;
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
