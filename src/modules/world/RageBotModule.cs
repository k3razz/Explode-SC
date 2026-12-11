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
// Silent aim intercepts the native GunController direction helpers and swaps
// the direction only while a shot is being prepared. The camera and AimingData
// are never touched, so the view stays where the player is looking and the
// redirection is invisible locally and remotely.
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
    private const int OFF_BIPED_HEAD = 0x20;
    private const int AIM_OWNER = 0xC8;

    // GunParameters damage / penetration data (used by AutoWall).
    private const int GP_DAMAGE = 0xC8;              // Damage asset
    private const int GP_HIT_RANGE = 0xD0;           // float
    private const int GP_ARMOR_PENETRATION = 0x128;  // float 0..100
    private const int GP_PENETRATION_POWER = 0x12C;  // int

    // Damage asset fields.
    private const int DMG_HEAD = 0x10;
    private const int DMG_CHEST = 0x14;
    private const int DMG_STOMACH = 0x18;
    private const int DMG_LEGS = 0x1C;
    private const int DMG_CURVE = 0x20;              // AnimationCurve

    // Surface-type lookup (cid.xqj(Component)).
    private static Type _surfaceType;
    private static MethodInfo _surfaceFromCollider;
    private static int _surfaceLookupTries;
    private static bool _loggedDamageInfo;

    // The game's own penetration helpers (chx.xpw / chx.xpx). Using them means
    // AutoWall uses exactly the material costs the game itself would use.
    private static MethodInfo _penCostMethod;
    private static bool _penApiTried;
    private static int _penApiTries;
    private static float _nextWallLog;

    // Summary of the geometry between the camera and the aim point.
    private struct WallResult
    {
        public int Count;              // solid, non see-through colliders that cost budget
        public int ForcedCount;        // Wood_/ThinWood_/Head covers (always open)
        public float ThicknessMm;      // summed measured thickness of the real blockers
        public float PenetrationCost;  // summed game cost
        public bool CostKnown;         // chx.xpw was resolved
    }

    private static float _nextShot;
    private static float _pulseEnd;
    private static int _magAtPress;
    private static int _reserveAtPress;
    private static bool _pressedByUs;
    private static float _redirectUntil;
    private static Vector3 _redirectPoint;
    private static Vector3 _shootOrigin;
    private static IntPtr _lastGun;
    private static IntPtr _localPlayerPtr;
    private static bool _fallbackAim;
    private static bool _fallbackAimed = true;
    private static bool _gunDirectionHook;

    private static Harmony _harmony;
    private static bool _patched;
    private static Type _gunType;
    private static float _nextInitTry;
    private static bool _loggedRedirect;
    private static readonly HashSet<string> _loggedHooks = new HashSet<string>();

    public static bool IsActive =>
        Enabled && (KeybindState.RageBot.Key == KeyCode.None || KeybindState.RageBot.Active);

    public static bool IsRedirecting =>
        Time.unscaledTime <= _redirectUntil && _redirectPoint != Vector3.zero;

    public static void Initialize()
    {
        if (_patched) return;
        try
        {
            // The game's Il2CppInterop assembly is generated at runtime and may
            // not be loaded during our Awake(), so GunController would not be
            // visible to reflection. Force the assembly load first.
            EnsureGameAssemblies();

            _gunType = FindTypeByName("GunController");
            if (_gunType == null)
            {
                LoadInteropFiles();
                _gunType = FindTypeByName("GunController");
            }

            if (_gunType == null)
            {
                Plugin.LogSource?.LogInfo("[RageBot] GunController not found, will retry");
                return;
            }

            const BindingFlags allInstance =
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            MethodInfo xsl = _gunType.GetMethod("xsl",
                allInstance, null, new[] { typeof(bool) }, null);
            MethodInfo xsh = _gunType.GetMethod("xsh",
                allInstance, null, new[] { typeof(Vector3) }, null);
            MethodInfo xsf = _gunType.GetMethod("xsf",
                allInstance, null,
                new[] { typeof(Vector3), typeof(Vector3) }, null);

            MethodInfo xsk = null;
            foreach (var m in _gunType.GetMethods(allInstance))
            {
                if (m.Name != "xsk") continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == typeof(Vector3))
                {
                    xsk = m;
                    break;
                }
            }

            // Lower-level shot helpers. We only replace a vector that already
            // looks like a unit direction, so positions/origins are untouched.
            MethodInfo xse = FindByNameAndParamCount("xse", 7);
            MethodInfo xsd = FindByNameAndParamCount("xsd", 3);

            // The aim controller holds the canonical shoot direction. Hooking
            // its getter catches the cases where the gun helpers are inlined.
            Type aimType = FindTypeByName("AimController");
            MethodInfo pgx = null;
            if (aimType != null)
            {
                pgx = aimType.GetMethod("pgx",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (pgx != null && pgx.ReturnType != typeof(Vector3)) pgx = null;
            }

            _harmony = new Harmony("com.you.dynamicesp.ragebot");

            int applied = 0;
            if (Patch(xsl, nameof(XslPostfix), postfix: true)) applied++;
            if (Patch(xsf, nameof(XsfPostfix), postfix: true)) applied++;
            if (Patch(xsh, nameof(XshPrefix), postfix: false)) applied++;
            if (Patch(xsk, nameof(XskPrefix), postfix: false)) applied++;
            if (Patch(xse, nameof(XsePrefix), postfix: false)) applied++;
            if (Patch(xsd, nameof(XsdPrefix), postfix: false)) applied++;
            if (Patch(pgx, nameof(PgxPostfix), postfix: true)) applied++;

            _patched = applied > 0;
            Plugin.LogSource?.LogInfo(
                $"[RageBot] Silent aim hooks (xsl={xsl != null}, xsh={xsh != null}, " +
                $"xsf={xsf != null}, xsk={xsk != null}, xse={xse != null}, xsd={xsd != null}, " +
                $"aim={aimType != null}, pgx={pgx != null}, applied={applied})");

            // If none of the named gun helpers were found, print the actual
            // Vector3-shaped methods so the names can be verified against the
            // running build.
            if (xsl == null && xsh == null && xsf == null && xsk == null && xse == null && xsd == null)
                LogDirectionCandidates(_gunType);
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[RageBot] Hook failed: {e.Message}");
        }
    }

    private static void LogDirectionCandidates(Type type)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (var m in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (m.IsSpecialName) continue;

                bool hasVector = m.ReturnType == typeof(Vector3);
                var ps = m.GetParameters();
                if (!hasVector)
                {
                    for (int i = 0; i < ps.Length; i++)
                        if (ps[i].ParameterType == typeof(Vector3)) { hasVector = true; break; }
                }
                if (!hasVector) continue;

                if (sb.Length > 0) sb.Append("; ");
                sb.Append(m.Name).Append('(');
                for (int i = 0; i < ps.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(ps[i].ParameterType.Name);
                }
                sb.Append(")->").Append(m.ReturnType.Name);
            }
            Plugin.LogSource?.LogInfo($"[RageBot] {type.FullName} direction candidates: {sb}");
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[RageBot] candidate dump failed: {e.Message}");
        }
    }

    private static bool Patch(MethodInfo target, string patchName, bool postfix)
    {
        if (target == null) return false;
        var patch = typeof(RageBotModule).GetMethod(patchName,
            BindingFlags.Static | BindingFlags.NonPublic);
        if (patch == null) return false;

        try
        {
            if (postfix) _harmony.Patch(target, postfix: new HarmonyMethod(patch));
            else _harmony.Patch(target, prefix: new HarmonyMethod(patch));
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[RageBot] Could not patch {target.Name}: {e.Message}");
            return false;
        }
    }

    private static MethodInfo FindByNameAndParamCount(string name, int count)
    {
        if (_gunType == null) return null;
        foreach (var m in _gunType.GetMethods(
                     BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (m.Name != name) continue;
            if (m.GetParameters().Length == count) return m;
        }
        return null;
    }

    private static void EnsureGameAssemblies()
    {
        string[] names =
        {
            "Assembly-CSharp",
            "Assembly-CSharp-firstpass",
            "Chillow.StandChillow",
            "Chillow.StandChillow.Inventory"
        };

        for (int i = 0; i < names.Length; i++)
        {
            try { Assembly.Load(names[i]); } catch { }
        }
    }

    // Some Il2CppInterop builds keep the generated assemblies in a custom load
    // context that a simple name lookup does not reach. Load the game interop
    // files explicitly by path as a last resort.
    private static void LoadInteropFiles()
    {
        try
        {
            string[] roots =
            {
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BepInEx", "interop"),
                System.IO.Path.Combine(Environment.CurrentDirectory, "BepInEx", "interop")
            };

            for (int r = 0; r < roots.Length; r++)
            {
                if (!System.IO.Directory.Exists(roots[r])) continue;
                foreach (string file in System.IO.Directory.GetFiles(roots[r], "*.dll"))
                {
                    string name = System.IO.Path.GetFileNameWithoutExtension(file);
                    if (!name.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { Assembly.LoadFrom(file); } catch { }
                }
            }
        }
        catch { }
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
        _fallbackAim = false;
        _fallbackAimed = true;
        ReleaseInjected();
    }

    public static void Update(Camera cam, int localTeam, Dictionary<int, Tracked> tracked, Component localPlayer)
    {
        // Retry hooking until the game's interop assembly is available.
        if (!_patched && Time.unscaledTime >= _nextInitTry)
        {
            _nextInitTry = Time.unscaledTime + 2f;
            Initialize();
        }

        if (!IsActive || cam == null || localPlayer == null || UiState.MenuVisible)
        {
            if (!IsActive || UiState.MenuVisible) Reset();
            return;
        }

        Target = FindBestTarget(cam, tracked, localTeam, localPlayer);
        HasTarget = Target != null && Target.Transform != null;
        _localPlayerPtr = localPlayer != null ? localPlayer.Pointer : IntPtr.Zero;
        if (!HasTarget)
        {
            AimPoint = Vector3.zero;
            ReleaseInjected();
            return;
        }

        AimPoint = GetRagePoint(cam, Target, localPlayer);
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
            // Our own injected press also flips this flag, so only treat it as
            // user input when we are not the ones holding the button.
            userFire = !_pressedByUs && mouse != null && mouse.leftButton.isPressed;
        }
        catch { }

        // AutoWall OFF: only fire at targets we can actually see. A blocked
        // ray means the shot would just hit the wall, so it is skipped.
        //
        // AutoWall ON: ask the game's own penetration model whether the shot
        // would get through the walls between us and the target and still deal
        // at least 1 HP. A clear line of sight always qualifies.
        Vector3 shotOrigin = cam.transform.position;
        float shotDistance = Vector3.Distance(shotOrigin, AimPoint);
        WallResult walls = AnalyzeWalls(cam, AimPoint, Target, localPlayer);

        if (!AutoWall)
        {
            if (walls.Count > 0) { ReleaseInjected(); return; }
        }
        else if (walls.Count > 0)
        {
            int predictedDamage = PredictShotDamage(
                parameters, shotDistance, walls, penetrationPower);
            if (predictedDamage < 1) { ReleaseInjected(); return; }
        }

        if (SilentAim)
        {
            _redirectPoint = AimPoint;
            _redirectUntil = Time.unscaledTime + 0.25f;

            // If no gun-level direction helper is available (this build only
            // exposes the public AimController getter), silently intercepting
            // the shot vector is not guaranteed. Steer the real view instead so
            // every spray lands; we only fire once the crosshair is on target.
            if (!_gunDirectionHook)
            {
                bool aimbotActive = AimbotModule.Enabled && KeybindState.Aimbot.Active && AimbotModule.HasTarget;
                _fallbackAim = true;
                _fallbackAimed = SteerToTarget(cam, AimPoint, !aimbotActive);
            }
            else
            {
                _fallbackAim = false;
                _fallbackAimed = true;
            }
        }
        else
        {
            _fallbackAim = false;
            _fallbackAimed = true;
        }

        WeaponCheats.GetAmmo(gun, out int magazine, out int reserve);
        bool hasAmmo = magazine > 0 || reserve > 0;

        // Keep our injected press alive every frame. A real hardware event can
        // overwrite the queued state, which made the trigger look "stuck" and
        // produced the random instant-shot / no-shot behaviour.
        if (_pressedByUs)
        {
            bool consumed = magazine < _magAtPress || reserve < _reserveAtPress;
            bool timedOut = Time.unscaledTime >= _pulseEnd;

            if (consumed || timedOut)
            {
                ReleaseInjected();
                _nextShot = Time.unscaledTime + (consumed ? interval : 0.08f);
            }
            else
            {
                QueueLeftButton(true);
            }
        }
        else if (!AutoShoot)
        {
            ReleaseInjected();
        }
        else if (!userFire && Time.unscaledTime >= _nextShot && hasAmmo
                 && (!_fallbackAim || _fallbackAimed))
        {
            if (QueueLeftButton(true))
            {
                _pressedByUs = true;
                _magAtPress = magazine;
                _reserveAtPress = reserve;
                // Hold long enough for the game's Update to see the press, but
                // still allow fast weapons to cycle.
                _pulseEnd = Time.unscaledTime + Mathf.Clamp(interval * 1.5f, 0.05f, 0.2f);
            }
        }
    }

    private static bool SteerToTarget(Camera cam, Vector3 point, bool move)
    {
        try
        {
            Vector3 local = cam.transform.InverseTransformDirection(point - cam.transform.position);
            if (local.z <= 0.001f) return false;

            float angleX = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            float angleY = -Mathf.Atan2(local.y, local.z) * Mathf.Rad2Deg;
            bool aimed = Mathf.Abs(angleX) < 1.5f && Mathf.Abs(angleY) < 1.5f;

            if (!move) return aimed;

            if (Mathf.Abs(angleX) < 0.15f && Mathf.Abs(angleY) < 0.15f)
                return aimed;

            float px = Mathf.Clamp(angleX * 0.6f, -140f, 140f);
            float py = Mathf.Clamp(angleY * 0.6f, -140f, 140f);

            int dx = Mathf.RoundToInt(px);
            int dy = Mathf.RoundToInt(py);
            if (dx == 0 && Mathf.Abs(px) > 0.01f) dx = px > 0 ? 1 : -1;
            if (dy == 0 && Mathf.Abs(py) > 0.01f) dy = py > 0 ? 1 : -1;

            if (dx != 0 || dy != 0) MouseEmulator.Move(dx, dy);
            return aimed;
        }
        catch { return false; }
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
            if (rpm > 0) return Mathf.Clamp(60f / rpm, 0.05f, 0.25f);
        }
        catch { }
        return 0.1f;
    }

    private static Tracked FindBestTarget(Camera cam, Dictionary<int, Tracked> tracked, int localTeam,
                                          Component localPlayer)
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

            // Use the head only for FOV selection; the full head/body/legs
            // visibility pass runs once for the chosen target in Update.
            Vector3 point = ReadBonePoint(t, OFF_BIPED_HEAD, 1.62f);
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

    private const int OFF_BIPED_SPINE = 0x30;
    private const int OFF_BIPED_SPINE1 = 0x38;
    private const int OFF_BIPED_SPINE2 = 0x40;
    private const int OFF_BIPED_HIP = 0x88;

    // Limb priority: head, then body, then legs/other, but only the ones that
    // are actually visible. If nothing is visible the head is returned so the
    // AutoWall path can still evaluate a wallbang.
    private static Vector3 GetRagePoint(Camera cam, Tracked t, Component localPlayer)
    {
        if (t == null || t.Transform == null) return Vector3.zero;

        Vector3 head = ReadBonePoint(t, OFF_BIPED_HEAD, 1.62f);
        Vector3 body = ReadFirstBonePoint(t, 1.20f,
            OFF_BIPED_SPINE, OFF_BIPED_SPINE1, OFF_BIPED_SPINE2);
        Vector3 legs = ReadBonePoint(t, OFF_BIPED_HIP, 0.55f);

        if (HasLineOfSight(cam, head, t, localPlayer)) return head;
        if (HasLineOfSight(cam, body, t, localPlayer)) return body;
        if (HasLineOfSight(cam, legs, t, localPlayer)) return legs;

        return head;
    }

    private static Vector3 ReadBonePoint(Tracked t, int offset, float fallbackUp)
    {
        Vector3 fallback = t.Transform.position + Vector3.up * fallbackUp;
        try
        {
            if (t.BipedMap is Il2CppObjectBase biped && biped.Pointer != IntPtr.Zero)
            {
                IntPtr bonePtr = Marshal.ReadIntPtr(biped.Pointer, offset);
                if (bonePtr != IntPtr.Zero)
                {
                    var bone = new Transform(bonePtr);
                    if (bone != null && bone.Pointer != IntPtr.Zero) return bone.position;
                }
            }
        }
        catch { }
        return fallback;
    }

    private static Vector3 ReadFirstBonePoint(Tracked t, float fallbackUp, params int[] offsets)
    {
        Vector3 fallback = t.Transform.position + Vector3.up * fallbackUp;
        try
        {
            if (t.BipedMap is Il2CppObjectBase biped && biped.Pointer != IntPtr.Zero)
            {
                for (int i = 0; i < offsets.Length; i++)
                {
                    IntPtr bonePtr = Marshal.ReadIntPtr(biped.Pointer, offsets[i]);
                    if (bonePtr == IntPtr.Zero) continue;
                    var bone = new Transform(bonePtr);
                    if (bone != null && bone.Pointer != IntPtr.Zero) return bone.position;
                }
            }
        }
        catch { }
        return fallback;
    }

    private static bool HasLineOfSight(Camera cam, Vector3 point, Tracked target, Component localPlayer)
    {
        if (cam == null || point == Vector3.zero) return false;

        Vector3 origin = cam.transform.position;
        Vector3 dir = point - origin;
        float distance = dir.magnitude;
        if (distance < 0.05f) return true;
        dir /= distance;

        Transform localT = null, camT = cam.transform, targetT = target != null ? target.Transform : null;
        try { localT = localPlayer != null ? localPlayer.transform : null; } catch { }

        try
        {
            var hits = Physics.RaycastAll(origin, dir, distance + 0.05f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance < 0.2f) continue;
                var col = hit.collider;
                if (col == null) continue;
                Transform ht = col.transform;
                if (ht == null) continue;

                if (localT != null && (ht == localT || ht.IsChildOf(localT))) continue;
                if (camT != null && (ht == camT || ht.IsChildOf(camT))) continue;
                if (targetT != null && (ht == targetT || ht.IsChildOf(targetT))) continue;
                if (IsTrackedTransform(ht)) continue;

                // A hit right at the aim point is the target's own hitbox even
                // when the game stores it as a separate object.
                if (hit.distance > distance - 0.55f) continue;

                if (IsSeeThroughSurface(GetSurfaceType(col))) continue;
                return false;
            }
            return true;
        }
        catch { return false; }
    }

    private static bool IsTrackedTransform(Transform t)
    {
        try
        {
            foreach (var tracked in EspModule.TrackedDict.Values)
            {
                if (tracked == null || tracked.Transform == null) continue;
                if (t == tracked.Transform || t.IsChildOf(tracked.Transform)) return true;
            }
        }
        catch { }
        return false;
    }

    // Walks the ray from the camera to the aim point and collects every solid
    // surface in between. Glass, grates, water and other non-solid decoration
    // are skipped through the game's own chx.xpx(material) helper.
    //
    // Thickness is measured by casting back at the collider from behind the
    // aim point, which gives the real entry/exit slab thickness instead of the
    // huge AABB projection that broke large map colliders.
    private static WallResult AnalyzeWalls(Camera cam, Vector3 point, Tracked target, Component localPlayer)
    {
        var result = new WallResult { PenetrationCost = 0f };
        EnsurePenetrationApi();
        result.CostKnown = _penCostMethod != null;

        Vector3 origin = cam.transform.position;
        Vector3 dir = point - origin;
        float distance = dir.magnitude;
        if (distance < 0.01f) return result;
        dir /= distance;

        Transform localTransform = null;
        try { localTransform = localPlayer != null ? localPlayer.transform : null; } catch { }
        Transform targetTransform = target != null ? target.Transform : null;
        Transform camTransform = cam.transform;

        try
        {
            var hits = Physics.RaycastAll(origin, dir, distance + 0.1f, ~0, QueryTriggerInteraction.Ignore);
            var seen = new HashSet<int>();
            string details = string.Empty;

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

                string colName = SafeName(col);
                bool forced = IsForcedPenetrable(col, colName);

                // Glass, grates, water and similar decoration do not stop
                // bullets. Everything else counts as a surface to penetrate.
                int surface = GetSurfaceType(col);
                if (!forced && IsSeeThroughSurface(surface)) continue;

                // Wood_*/ThinWood_*/Head always open up, regardless of the
                // material the level designer assigned. Generic (Unknown)
                // objects are NOT treated as free wallbangs just because they
                // are thin: they consume the whole penetration budget.
                if (!forced && surface <= 0)
                {
                    result.Count++;
                    float unknownThickness = MeasureThickness(col, origin, dir, hit.distance, distance);
                    result.ThicknessMm += unknownThickness * 1000f;
                    result.PenetrationCost += 5000f;

                    if (result.Count <= 10)
                        details += $" [{result.Count}] {colName} mat=unknown th={unknownThickness * 100f:F1}cm cost=blocked";
                    continue;
                }

                float thickness = MeasureThickness(col, origin, dir, hit.distance, distance);

                if (forced)
                {
                    // Forced covers (Wood_/ThinWood_/Head) never consume the
                    // penetration budget: they always open up for the ragebot,
                    // even stacked with each other.
                    result.ForcedCount++;
                    if (result.Count + result.ForcedCount <= 10)
                        details += $" [{result.Count + result.ForcedCount}] {colName} th={thickness * 100f:F1}cm forced";
                    continue;
                }

                float cost = MaterialCost(surface, thickness);

                result.Count++;
                result.ThicknessMm += thickness * 1000f;
                result.PenetrationCost += cost;

                if (result.Count <= 10)
                {
                    details += $" [{result.Count}] {colName} mat={surface} th={thickness * 100f:F1}cm cost={cost:F1}";
                }
            }

            if ((result.Count > 0 || result.ForcedCount > 0) && Time.unscaledTime >= _nextWallLog)
            {
                _nextWallLog = Time.unscaledTime + 2f;
                Plugin.LogSource?.LogInfo(
                    $"[RageBot] AutoWall walls: n={result.Count}, forced={result.ForcedCount}, cost={result.PenetrationCost:F1}, " +
                    $"thickness={result.ThicknessMm:F0}mm, api={result.CostKnown}{details}");
            }
        }
        catch { }

        return result;
    }

    // Real slab thickness along the ray: cast back at this collider from just
    // past the aim point. The first back-face hit is the exit point.
    private static float MeasureThickness(Collider col, Vector3 origin, Vector3 dir,
                                          float entry, float targetDistance)
    {
        try
        {
            float beyond = targetDistance + 0.75f;
            if (col.Raycast(new Ray(origin + dir * beyond, -dir), out RaycastHit back, beyond + 1f))
            {
                float exit = beyond - back.distance;
                float thickness = exit - entry;
                if (thickness > 0.0005f && thickness < 100f) return thickness;
            }
        }
        catch { }

        // Fallback: projected bounds, clamped to the remaining ray length.
        try
        {
            Vector3 e = col.bounds.extents;
            float half = Mathf.Abs(e.x * dir.x) + Mathf.Abs(e.y * dir.y) + Mathf.Abs(e.z * dir.z);
            float rayLeft = Mathf.Max(0.001f, targetDistance - entry);
            return Mathf.Clamp(half * 2f, 0.001f, rayLeft);
        }
        catch { return 0.05f; }
    }

    private static string SafeName(Component c)
    {
        try { return c != null && c.gameObject != null ? c.gameObject.name : "?"; }
        catch { return "?"; }
    }

    // These covers are always shoot-through for the ragebot. Check the object
    // name, the parent name and the renderer material name, because the game
    // sometimes stores "Wood_*" / "ThinWood_*" on the material instead of the
    // collider object.
    private static bool IsForcedPenetrable(Collider col, string name)
    {
        if (NameMatches(name)) return true;

        try
        {
            if (col != null)
            {
                var renderer = col.GetComponent<Renderer>();
                if (renderer != null && renderer.sharedMaterial != null &&
                    NameMatches(renderer.sharedMaterial.name))
                    return true;

                if (col.transform != null && col.transform.parent != null &&
                    NameMatches(col.transform.parent.name))
                    return true;
            }
        }
        catch { }

        return false;
    }

    private static bool NameMatches(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.StartsWith("Wood_", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("ThinWood_", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("Head", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void EnsurePenetrationApi()
    {
        if (_penApiTried) return;
        _penApiTried = true;
        _penApiTries++;

        try
        {
            Type t = FindTypeByName("chx");
            if (t == null)
            {
                // Retry for a while in case the interop assembly is still
                // loading, then give up and use the calibrated fallback.
                if (_penApiTries < 60) _penApiTried = false;
                else Plugin.LogSource?.LogInfo("[RageBot] penetration API not found, using fallback");
                return;
            }

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            foreach (var m in t.GetMethods(flags))
            {
                var ps = m.GetParameters();
                if (!m.IsStatic) continue;

                if (m.Name == "xpw" && ps.Length == 2 &&
                    ps[0].ParameterType.IsEnum && ps[1].ParameterType == typeof(float))
                {
                    _penCostMethod = m;
                }
            }

            Plugin.LogSource?.LogInfo(
                $"[RageBot] penetration API: cost={_penCostMethod != null}");
        }
        catch { }
    }

    // Cost of passing through `thickness` metres of `surface`, in the same
    // units as GunParameters._penetrationPower.
    private static float MaterialCost(int surface, float thickness)
    {
        if (thickness < 0.0005f) thickness = 0.0005f;

        if (surface >= 0 && _penCostMethod != null)
        {
            try
            {
                var pt = _penCostMethod.GetParameters()[0].ParameterType;
                object value = _penCostMethod.Invoke(null,
                    new[] { Enum.ToObject(pt, surface), thickness });
                float cost = Convert.ToSingle(value);
                // Costs live in the same units as _penetrationPower (the game
                // caps it at 300), so anything wildly larger means the helper
                // returned something else and the calibrated fallback is safer.
                if (!float.IsNaN(cost) && !float.IsInfinity(cost) &&
                    cost >= 0f && cost <= 1000f)
                    return cost;
            }
            catch { }
        }

        return FallbackMaterialCost(surface, thickness);
    }

    // Used only when the game helpers cannot be resolved. Cost per metre,
    // calibrated so that thin wooden/plaster cover is a wallbang and thick
    // concrete/metal is not.
    private static float FallbackMaterialCost(int surface, float thickness)
    {
        switch (surface)
        {
            case 1:  // Glass
            case 3:  // MetalGrate
            case 22: // Paper
            case 23: // Water
            case 24: // GlassWaterfall
            case 26: // GlassNoDecal
                return 0f;

            case 2:  // Cardboard
            case 4:  // Wood
            case 5:  // Plaster
            case 12: // ThinWood
            case 25: // WoodSolid
                return thickness * 15f;

            case 6:  // Tile
            case 9:  // Brick
                return thickness * 40f;

            case 7:  // Metal
            case 10: // SolidMetal
            case 11: // ThinMetal
            case 17: // SnowMetal
            case 19: // SolidMetalNoHole
                return thickness * 80f;

            case 8:  // Concrete
            case 14: // Ground
            case 16: // SnowConcrete
            case 18: // SnowGround
            case 20: // Gravel
            case 21: // Grass
                return thickness * 150f;

            case 13: // Character
                return 0f;

            default:
                return thickness * 60f;
        }
    }

    // ---------------------------------------------------------------------
    // AutoWall damage prediction
    //
    // The game stores the per-weapon damage table on GunParameters._damage
    // (head/chest/stomach/legs + a distance multiplier curve) and the wall
    // penetration budget on GunParameters._penetrationPower. The prediction
    // applies the game's own damage numbers, its distance curve and the
    // penetration loss, then reports how much HP the target would receive.
    // ---------------------------------------------------------------------

    private static int PredictShotDamage(IntPtr parameters, float distance, WallResult walls,
                                         int penetrationPower)
    {
        // No walls: the shot always lands at full damage.
        if (walls.Count <= 0) return int.MaxValue;

        float remainingFraction;
        if (walls.CostKnown)
        {
            // The game's own cost model: each solid surface consumes part of
            // the weapon's penetration budget. If the budget is exhausted the
            // bullet never reaches the target.
            if (penetrationPower <= 0) return 0;
            if (walls.PenetrationCost > penetrationPower) return 0;
            remainingFraction = Mathf.Clamp01(
                (penetrationPower - walls.PenetrationCost) / penetrationPower);
        }
        else
        {
            if (!CanPenetrate(penetrationPower, walls.Count, walls.ThicknessMm)) return 0;
            remainingFraction = 0.5f;
        }

        int damage = ReadDamageValue(parameters, DMG_HEAD);
        if (damage <= 0) damage = ReadDamageValue(parameters, DMG_CHEST);
        if (damage <= 0) damage = ReadDamageValue(parameters, DMG_STOMACH);
        if (damage <= 0) damage = ReadDamageValue(parameters, DMG_LEGS);

        // Penetrable: the shot reaches the target, so it always deals at least
        // some damage. The damage table only refines the estimate.
        if (damage <= 0) return 1;

        float multiplier = DistanceMultiplier(parameters, distance);
        float retention = Mathf.Max(0.05f, remainingFraction);
        float predicted = damage * multiplier * retention;

        if (!_loggedDamageInfo)
        {
            _loggedDamageInfo = true;
            float armorPen = 0f;
            try { armorPen = Marshal.PtrToStructure<float>(parameters + GP_ARMOR_PENETRATION); } catch { }
            Plugin.LogSource?.LogInfo(
                $"[RageBot] AutoWall damage: head={damage}, dist={distance:F1}m, " +
                $"mult={multiplier:F2}, power={penetrationPower}, armorPen={armorPen:F0}, " +
                $"walls={walls.Count}, cost={walls.PenetrationCost:F1}, " +
                $"thickness={walls.ThicknessMm:F0}mm, retention={retention:F2}, " +
                $"predicted={predicted:F1}");
        }

        return Mathf.FloorToInt(predicted);
    }

    private static int ReadDamageValue(IntPtr parameters, int offset)
    {
        if (parameters == IntPtr.Zero) return 0;
        try
        {
            IntPtr damage = Marshal.ReadIntPtr(parameters, GP_DAMAGE);
            if (damage == IntPtr.Zero) return 0;

            int value = Marshal.ReadInt32(damage, offset);
            return value > 0 && value <= 5000 ? value : 0;
        }
        catch { return 0; }
    }

    private static float DistanceMultiplier(IntPtr parameters, float distance)
    {
        if (parameters == IntPtr.Zero) return 1f;
        try
        {
            IntPtr damage = Marshal.ReadIntPtr(parameters, GP_DAMAGE);
            if (damage == IntPtr.Zero) return 1f;

            IntPtr curvePtr = Marshal.ReadIntPtr(damage, DMG_CURVE);
            if (curvePtr == IntPtr.Zero) return 1f;

            var curve = new AnimationCurve(curvePtr);
            float hitRange = Marshal.PtrToStructure<float>(parameters + GP_HIT_RANGE);

            // The curve may be authored in metres or normalised by the weapon
            // range; take the more generous reading so a valid wallbang is not
            // rejected by the wrong unit.
            float absolute = curve.Evaluate(distance);
            float normalized = hitRange > 0.01f ? curve.Evaluate(distance / hitRange) : absolute;
            float multiplier = Mathf.Max(absolute, normalized);

            if (float.IsNaN(multiplier) || float.IsInfinity(multiplier)) return 1f;
            return Mathf.Clamp(multiplier, 0f, 1f);
        }
        catch { return 1f; }
    }

    // Fraction of the damage that survives the walls between us and the target.
    // Kept for the fallback path used when the game penetration API is missing.
    private static float PenetrationRetention(int power, int blockers, float thicknessMm)
    {
        if (power <= 0) return 0f;
        blockers = Mathf.Max(1, blockers);

        float stat;
        if (power <= 100)
        {
            if (power <= 2) return 0f;
            stat = power / 100f;
        }
        else
        {
            if (thicknessMm > power) return 0f;
            stat = Mathf.Clamp01((power - thicknessMm) / power);
        }

        stat = Mathf.Clamp(stat, 0.05f, 1f);
        return Mathf.Pow(stat, blockers);
    }

    private static int GetSurfaceType(Collider collider)
    {
        try
        {
            // Resolve lazily; the interop assembly may not be loaded on the
            // first few frames, so keep trying for a while.
            if (_surfaceFromCollider == null && _surfaceLookupTries < 60)
            {
                _surfaceLookupTries++;
                _surfaceType = FindTypeByName("cid");
                if (_surfaceType != null)
                {
                    _surfaceFromCollider = _surfaceType.GetMethod(
                        "xqj",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                        null, new[] { typeof(Component) }, null);
                    if (_surfaceFromCollider != null)
                        Plugin.LogSource?.LogInfo("[RageBot] surface material API ready");
                }
            }

            if (_surfaceFromCollider == null) return -1;

            object value = _surfaceFromCollider.Invoke(null, new object[] { collider });
            return value == null ? -1 : Convert.ToInt32(value);
        }
        catch { return -1; }
    }

    // cic: Glass = 1, MetalGrate = 3, Water = 23, GlassWaterfall = 24,
    // GlassNoDecal = 26. These are see-through and do not stop bullets.
    private static bool IsSeeThroughSurface(int surface)
    {
        switch (surface)
        {
            case 1:
            case 3:
            case 23:
            case 24:
            case 26:
                return true;
            default:
                return false;
        }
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

        // Use the live camera position: shots are processed during Update,
        // after the camera has already moved this frame.
        Vector3 origin = cam != null ? cam.transform.position : _shootOrigin;

        Vector3 point = _redirectPoint != Vector3.zero ? _redirectPoint : AimPoint;
        Vector3 dir = point - origin;
        if (dir.sqrMagnitude < 0.0001f) return Vector3.zero;
        return dir.normalized;
    }

    private static bool IsLocalGun(object instance)
    {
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

    // The aim controller must belong to the local player; redirecting remote
    // players' aim would make them shoot at their own teammates or us.
    private static bool IsLocalAim(object instance)
    {
        try
        {
            if (instance is Il2CppObjectBase obj && _localPlayerPtr != IntPtr.Zero)
            {
                IntPtr owner = Marshal.ReadIntPtr(obj.Pointer, AIM_OWNER);
                if (owner != IntPtr.Zero) return owner == _localPlayerPtr;
            }
        }
        catch { }
        return false;
    }

    private static bool LooksLikeDirection(Vector3 v)
    {
        // Only treat vectors that are essentially unit length as directions.
        // World positions are never this close to the origin on purpose, so
        // origins passed to the lower-level helpers are left alone.
        float m = v.sqrMagnitude;
        return m > 0.5f && m < 2.0f;
    }

    // The direction every shot should use. Silent aim points at the current
    // target; otherwise NoSpread forces the shot straight down the crosshair so
    // the game's spread/recoil offset is discarded.
    private static bool TryDesiredDirection(out Vector3 dir)
    {
        dir = Vector3.zero;

        if (IsRedirecting)
        {
            dir = RedirectDirection();
            if (dir != Vector3.zero) return true;
        }

        if (WeaponCheats.NoSpread)
        {
            Camera cam = null;
            try { cam = Camera.main; } catch { }
            if (cam != null)
            {
                Vector3 fwd = cam.transform.forward;
                if (fwd.sqrMagnitude > 0.0001f) { dir = fwd.normalized; return true; }
            }
        }
        return false;
    }

    private static void ApplyDirection(object instance, ref Vector3 value, string hook)
    {
        if (!IsLocalGun(instance)) return;
        if (!LooksLikeDirection(value)) return;
        if (!TryDesiredDirection(out Vector3 dir)) return;
        value = dir;
        LogHook(hook);
    }

    private static void XslPostfix(object __instance, ref Vector3 __result)
    {
        try { ApplyDirection(__instance, ref __result, "xsl"); }
        catch { }
    }

    private static void XsfPostfix(object __instance, ref Vector3 __result)
    {
        try { ApplyDirection(__instance, ref __result, "xsf"); }
        catch { }
    }

    private static void XshPrefix(object __instance, ref Vector3 __0)
    {
        try { ApplyDirection(__instance, ref __0, "xsh"); }
        catch { }
    }

    private static void XskPrefix(object __instance, ref Vector3 __0)
    {
        try { ApplyDirection(__instance, ref __0, "xsk"); }
        catch { }
    }

    private static void XsePrefix(object __instance,
                                   ref Vector3 __2, ref Vector3 __3, ref Vector3 __4, ref Vector3 __5)
    {
        try
        {
            if (!IsLocalGun(__instance)) return;
            if (!TryDesiredDirection(out Vector3 dir)) return;

            if (LooksLikeDirection(__2)) { __2 = dir; LogHook("xse"); return; }
            if (LooksLikeDirection(__3)) { __3 = dir; LogHook("xse"); return; }
            if (LooksLikeDirection(__4)) { __4 = dir; LogHook("xse"); return; }
            if (LooksLikeDirection(__5)) { __5 = dir; LogHook("xse"); }
        }
        catch { }
    }

    private static void XsdPrefix(object __instance, ref Vector3 __1, ref Vector3 __2)
    {
        try
        {
            if (!IsLocalGun(__instance)) return;
            if (!TryDesiredDirection(out Vector3 dir)) return;

            if (LooksLikeDirection(__1)) { __1 = dir; LogHook("xsd"); return; }
            if (LooksLikeDirection(__2)) { __2 = dir; LogHook("xsd"); }
        }
        catch { }
    }

    private static void PgxPostfix(object __instance, ref Vector3 __result)
    {
        try
        {
            // Only steer the aim getter while a silent-aim shot is in flight;
            // NoSpread is handled by the gun helpers and the parameter writes.
            if (!IsLocalAim(__instance)) return;
            if (!IsRedirecting) return;
            if (!LooksLikeDirection(__result)) return;

            Vector3 dir = RedirectDirection();
            if (dir == Vector3.zero) return;
            __result = dir;
            LogHook("pgx");
        }
        catch { }
    }

    private static void LogHook(string name)
    {
        // AimController.pgx alone does not guarantee the shot uses that vector,
        // so only a real gun helper counts as proof that silent aim works.
        if (name != "pgx") _gunDirectionHook = true;

        if (_loggedHooks.Add(name))
            Plugin.LogSource?.LogInfo($"[RageBot] direction hook fired: {name}");
        if (IsRedirecting) LogRedirectOnce();
    }

    private static void LogRedirectOnce()
    {
        if (_loggedRedirect) return;
        _loggedRedirect = true;
        Plugin.LogSource?.LogInfo("[RageBot] Silent aim is redirecting shots.");
    }

    private static Type FindTypeByName(string shortName)
    {
        var assemblies = new List<Assembly>(AppDomain.CurrentDomain.GetAssemblies());

        // Assemblies loaded into a custom AssemblyLoadContext (used by some
        // Il2CppInterop builds) are not guaranteed to appear in the AppDomain
        // list, so include those as well.
        try
        {
            foreach (var alc in System.Runtime.Loader.AssemblyLoadContext.All)
            {
                foreach (var a in alc.Assemblies)
                {
                    if (!assemblies.Contains(a)) assemblies.Add(a);
                }
            }
        }
        catch { }

        foreach (var asm in assemblies)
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
                    if (t != null && t.Name == shortName) return t;
            }
            catch (ReflectionTypeLoadException rtle)
            {
                if (rtle.Types == null) continue;
                foreach (var t in rtle.Types)
                    if (t != null && t.Name == shortName) return t;
            }
            catch { }
        }
        return null;
    }
}
