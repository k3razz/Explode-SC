using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace MyDynamicESP;

// Ragebot: silent aim + automatic fire.
//
// Silent aim works by intercepting the native GunController direction helpers
// (xsl / xsh) and replacing the direction only while a shot is being prepared.
// The camera and AimingData are never touched, so the view stays where the
// player is looking and the redirection is invisible locally and remotely.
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

    private const int GP_FIRE_RATE = 0xD4;

    private static float _nextShot;
    private static float _pulseEnd;
    private static bool _pressedByUs;
    private static float _redirectUntil;
    private static Vector3 _redirectPoint;
    private static Vector3 _shootOrigin;
    private static IntPtr _lastGun;

    private static Harmony _harmony;
    private static bool _patched;
    private static Type _gunType;

    public static bool IsActive =>
        Enabled && (KeybindState.RageBot.Key == KeyCode.None || KeybindState.RageBot.Active);

    public static bool IsRedirecting =>
        Time.unscaledTime <= _redirectUntil && _redirectPoint != Vector3.zero;

    public static void Initialize()
    {
        if (_patched) return;
        try
        {
            _gunType = FindTypeByName("GunController");
            if (_gunType == null)
            {
                Plugin.LogSource?.LogInfo("[RageBot] GunController not found, silent aim disabled");
                return;
            }

            MethodInfo xsl = _gunType.GetMethod("xsl",
                BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
            MethodInfo xsh = _gunType.GetMethod("xsh",
                BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Vector3) }, null);

            _harmony = new Harmony("com.you.dynamicesp.ragebot");

            if (xsl != null)
            {
                var postfix = typeof(RageBotModule).GetMethod(nameof(XslPostfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(xsl, postfix: new HarmonyMethod(postfix));
            }

            if (xsh != null)
            {
                var prefix = typeof(RageBotModule).GetMethod(nameof(XshPrefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(xsh, prefix: new HarmonyMethod(prefix));
            }

            _patched = xsl != null || xsh != null;
            Plugin.LogSource?.LogInfo($"[RageBot] Silent aim hooks installed (xsl={xsl != null}, xsh={xsh != null})");
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[RageBot] Hook failed: {e.Message}");
        }
    }

    public static void Dispose()
    {
        try { _harmony?.UnpatchSelf(); } catch { }
        _harmony = null;
        _patched = false;
        Reset();
    }

    public static void Reset()
    {
        HasTarget = false;
        Target = null;
        AimPoint = Vector3.zero;
        _nextShot = 0f;
        _redirectUntil = 0f;
        _redirectPoint = Vector3.zero;
        _lastGun = IntPtr.Zero;
        ReleaseInjected();
    }

    public static void Update(Camera cam, int localTeam, Dictionary<int, Tracked> tracked, Component localPlayer)
    {
        if (!IsActive || cam == null || localPlayer == null || UiState.MenuVisible)
        {
            if (!IsActive || UiState.MenuVisible) Reset();
            return;
        }

        Target = FindBestTarget(cam, tracked, localTeam);
        HasTarget = Target != null && Target.Transform != null;
        if (!HasTarget)
        {
            AimPoint = Vector3.zero;
            ReleaseInjected();
            return;
        }

        AimPoint = AimbotModule.GetAimPoint(Target);
        if (AimPoint == Vector3.zero) { HasTarget = false; return; }

        if (!WeaponCheats.TryGetCurrentGun(localPlayer, out IntPtr gun, out IntPtr parameters, out int penetrationPower))
            return;

        _lastGun = gun;
        float interval = ReadFireRate(parameters);
        _shootOrigin = cam.transform.position;

        bool userFire = false;
        try
        {
            var mouse = Mouse.current;
            userFire = mouse != null && mouse.leftButton.isPressed;
        }
        catch { }

        // A wall between camera and target blocks the shot unless AutoWall is
        // enabled and the weapon can actually penetrate the accumulated
        // material thickness.
        if (IsBlocked(cam, AimPoint, Target, localPlayer, out int blockers, out float thicknessMm))
        {
            bool canPenetrate = AutoWall && penetrationPower > 0 && CanPenetrate(penetrationPower, blockers, thicknessMm);
            if (!canPenetrate) return;
        }

        if (SilentAim)
        {
            _redirectPoint = AimPoint;
            _redirectUntil = Time.unscaledTime + 0.25f;
        }

        bool shouldAutoFire = AutoShoot && Time.unscaledTime >= _nextShot;

        // Inject a one-frame left click when the player is not already firing.
        if (shouldAutoFire && !userFire && !_pressedByUs)
        {
            if (WeaponCheats.GetCurrentAmmo(gun) > 0 && QueueLeftButton(true))
            {
                _pressedByUs = true;
                _pulseEnd = Time.unscaledTime + 0.025f;
                _nextShot = Time.unscaledTime + interval;
            }
        }

        if (_pressedByUs && Time.unscaledTime >= _pulseEnd)
            ReleaseInjected();
    }

    private static void ReleaseInjected()
    {
        if (!_pressedByUs) { _pulseEnd = 0f; return; }
        _pressedByUs = false;
        _pulseEnd = 0f;
        QueueLeftButton(false);
    }

    private static bool QueueLeftButton(bool pressed)
    {
        try
        {
            var mouse = Mouse.current;
            if (mouse == null) return false;
            InputControlExtensions.CopyState<MouseState>(mouse, out MouseState state);
            // Do not replay stale movement when injecting the click.
            state.delta = Vector2.zero;
            state.scroll = Vector2.zero;
            state = state.WithButton(MouseButton.Left, pressed);
            InputSystem.QueueStateEvent(mouse, state);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[RageBot] input injection failed: {e.Message}");
            return false;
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

    // Returns true when world geometry blocks the ray before the target.
    // thicknessMm is the estimated AABB thickness of all blockers along the
    // ray, which maps naturally to GunParameters._penetrationPower.
    private static bool IsBlocked(Camera cam, Vector3 point, Tracked target, Component localPlayer,
                                  out int blockers, out float thicknessMm)
    {
        blockers = 0;
        thicknessMm = 0f;

        Vector3 origin = cam.transform.position;
        Vector3 dir = point - origin;
        float distance = dir.magnitude;
        if (distance < 0.01f) return false;
        dir /= distance;

        Transform localTransform = null;
        try { localTransform = localPlayer != null ? localPlayer.transform : null; } catch { }
        Transform targetTransform = target != null ? target.Transform : null;
        Transform camTransform = cam.transform;

        try
        {
            var hits = Physics.RaycastAll(origin, dir, distance + 0.1f, ~0, QueryTriggerInteraction.Ignore);
            var seen = new HashSet<int>();

            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance < 0.15f || hit.distance > distance) continue;
                var col = hit.collider;
                if (col == null) continue;

                Transform ht = col.transform;
                if (ht == null) continue;
                if (localTransform != null && (ht == localTransform || ht.IsChildOf(localTransform))) continue;
                if (camTransform != null && (ht == camTransform || ht.IsChildOf(camTransform))) continue;
                if (targetTransform != null && (ht == targetTransform || ht.IsChildOf(targetTransform))) continue;

                if (!seen.Add(col.GetInstanceID())) continue;

                blockers++;

                // AABB extent projected on the ray gives a conservative wall
                // thickness estimate (metres -> millimetres).
                Bounds b = col.bounds;
                Vector3 e = b.extents;
                float half = Mathf.Abs(e.x * dir.x) + Mathf.Abs(e.y * dir.y) + Mathf.Abs(e.z * dir.z);
                thicknessMm += Mathf.Max(0f, half * 2f * 1000f);
            }

            return blockers > 0;
        }
        catch { return false; }
    }

    private static bool CanPenetrate(int penetrationPower, int blockers, float thicknessMm)
    {
        if (penetrationPower <= 0) return false;

        // Small values behave like a wall counter; larger values are the
        // millimetre budget used by the game assets (e.g. 300).
        if (penetrationPower <= 20)
            return blockers <= penetrationPower;

        if (blockers > Mathf.Max(1, penetrationPower / 60))
            return false;

        return thicknessMm <= penetrationPower;
    }

    private static Vector3 RedirectDirection()
    {
        Camera cam = null;
        try { cam = Camera.main; } catch { }
        Vector3 origin = _shootOrigin;
        if (origin == Vector3.zero && cam != null) origin = cam.transform.position;

        Vector3 point = _redirectPoint != Vector3.zero ? _redirectPoint : AimPoint;
        Vector3 dir = point - origin;
        if (dir.sqrMagnitude < 0.0001f) return Vector3.zero;
        return dir.normalized;
    }

    private static bool ShouldRedirect(object instance)
    {
        // Always redirect while a valid target exists so a manual click that
        // is processed before LateUpdate is also covered. The time window
        // keeps working during the auto-fire pulse.
        bool allowed = IsRedirecting ||
                       (SilentAim && IsActive && HasTarget && !UiState.MenuVisible && AimPoint != Vector3.zero);
        if (!allowed) return false;
        try
        {
            if (instance is Il2CppObjectBase obj)
            {
                IntPtr ptr = obj.Pointer;
                if (_lastGun != IntPtr.Zero && ptr != _lastGun) return false;
                if (WeaponCheats.CurrentGun != IntPtr.Zero && ptr != WeaponCheats.CurrentGun) return false;
            }
        }
        catch { }
        return true;
    }

    private static void XslPostfix(object __instance, ref Vector3 __result)
    {
        try
        {
            if (!ShouldRedirect(__instance)) return;
            Vector3 dir = RedirectDirection();
            if (dir != Vector3.zero) __result = dir;
        }
        catch { }
    }

    private static void XshPrefix(object __instance, ref Vector3 __0)
    {
        try
        {
            if (!ShouldRedirect(__instance)) return;
            Vector3 dir = RedirectDirection();
            if (dir != Vector3.zero) __0 = dir;
        }
        catch { }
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
}
