using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace MyDynamicESP;

// Network (desync) anti-aim.
//
// The local client renders its own model from the live transforms, so rotating
// bones locally is only visible to ourselves. What other players see is
// reconstructed from the PlayerSnapshot that we send them:
//
//   MovementSnapshot.characterRotation (0x30) -> whole body orientation
//   AimSnapshot -> AimingData.curEulerAngles (0x24) -> aim / torso pitch
//
// We hook the snapshot *serializers* (ohk) and add our offset right before the
// values are written to the outgoing buffer, then immediately restore the
// original values in the postfix. Local live objects are never left modified,
// so the client's own view / aim / camera stay exactly as they were.
public static class AntiAimNetwork
{
    // MovementSnapshot.characterRotation
    private const int MOVEMENT_ROTATION = 0x30;
    // AimingData.curEulerAngles
    private const int AIM_EULER = 0x24;

    // A horizontal facing vector is a unit vector; euler angles in degrees are
    // far larger. Only a vector right around unit length is treated as a
    // direction, so euler values in degrees (the common case) always take the
    // angle branch.
    private const float MinDirectionMagnitude = 0.9f;
    private const float MaxDirectionMagnitude = 1.1f;

    private const float MinDelta = 0.01f;

    private static Harmony _harmony;
    private static bool _patched;
    private static bool _patchFailed;
    private static float _nextTry;

    private static bool _movementHooked;
    private static bool _aimHooked;

    // Snapshot serialization can run on the network thread, so the
    // prefix/postfix hand-off is kept per-thread.
    [ThreadStatic] private static bool _movementActive;
    [ThreadStatic] private static bool _aimActive;
    [ThreadStatic] private static Vector3 _movementSaved;
    [ThreadStatic] private static Vector3 _aimSaved;

    private static int _movementWrites;
    private static int _aimWrites;
    private static bool _loggedFirst;

    /// <summary>
    /// Installs the serialize hooks once. Safe to call every frame: it is a
    /// no-op after a successful patch and retries with a delay while the game
    /// interop assembly is still loading.
    /// </summary>
    public static void EnsurePatched()
    {
        if (_patched || _patchFailed) return;
        if (Time.unscaledTime < _nextTry) return;
        _nextTry = Time.unscaledTime + 3f;

        try
        {
            EnsureGameAssemblies();

            Type movement = FindTypeByName("MovementSnapshot");
            if (movement == null)
            {
                LoadInteropFiles();
                movement = FindTypeByName("MovementSnapshot");
            }
            Type aim = FindTypeByName("AimingData");

            if (movement == null && aim == null)
            {
                Plugin.LogSource?.LogInfo("[AntiAim] snapshot types not loaded yet, retrying");
                return;
            }

            _harmony ??= new Harmony("com.you.dynamicesp.antiaimnet");

            _movementHooked = Patch(movement, nameof(MovementPrefix), nameof(MovementPostfix));
            _aimHooked = Patch(aim, nameof(AimPrefix), nameof(AimPostfix));

            _patched = _movementHooked || _aimHooked;
            _patchFailed = !_patched;

            Plugin.LogSource?.LogInfo(
                $"[AntiAim] network hooks (movement={_movementHooked}, aim={_aimHooked})");

            if (!_patchFailed)
            {
                Plugin.LogSource?.LogInfo(
                    "[AntiAim] desync ready: other players see the rotation, local view does not");
            }
        }
        catch (Exception e)
        {
            _patchFailed = true;
            Plugin.LogSource?.LogError($"[AntiAim] network hook failed: {e.Message}");
        }
    }

    /// <summary>Drop any half-applied offset (called when the feature is reset).</summary>
    public static void Reset()
    {
        _movementActive = false;
        _aimActive = false;
    }

    public static void Dispose()
    {
        try { _harmony?.UnpatchSelf(); } catch { }
        _harmony = null;
        _patched = false;
        _patchFailed = false;
        _nextTry = 0f;
        _movementHooked = false;
        _aimHooked = false;
        Reset();
    }

    private static bool ShouldSend(float angle)
        => AntiAimModule.Enabled && AntiAimModule.Network && Mathf.Abs(angle) > MinDelta;

    private static float OutgoingYaw => AntiAimModule.EffectiveYaw;
    private static float OutgoingPitch => AntiAimModule.EffectivePitch;

    // ---------------------------------------------------------------- yaw ---

    private static void MovementPrefix(object __instance)
    {
        _movementActive = false;
        if (!ShouldSend(OutgoingYaw)) return;

        IntPtr ptr = PointerOf(__instance);
        if (ptr == IntPtr.Zero) return;

        try
        {
            Vector3 original = ReadVec3(ptr + MOVEMENT_ROTATION);
            _movementSaved = original;

            Vector3 spoofed = AddYaw(original, OutgoingYaw);
            if (spoofed == original) return;

            WriteVec3(ptr + MOVEMENT_ROTATION, spoofed);
            _movementActive = true;
            _movementWrites++;
            LogFirst();
        }
        catch
        {
            _movementActive = false;
        }
    }

    private static void MovementPostfix(object __instance)
    {
        if (!_movementActive) return;
        _movementActive = false;

        IntPtr ptr = PointerOf(__instance);
        if (ptr == IntPtr.Zero) return;

        try { WriteVec3(ptr + MOVEMENT_ROTATION, _movementSaved); }
        catch { }
    }

    // -------------------------------------------------------------- pitch ---

    private static void AimPrefix(object __instance)
    {
        _aimActive = false;
        if (!ShouldSend(OutgoingPitch)) return;

        IntPtr ptr = PointerOf(__instance);
        if (ptr == IntPtr.Zero) return;

        try
        {
            Vector3 original = ReadVec3(ptr + AIM_EULER);
            _aimSaved = original;

            Vector3 spoofed = AddPitch(original, Mathf.Clamp(OutgoingPitch, -89f, 89f));
            if (spoofed == original) return;

            WriteVec3(ptr + AIM_EULER, spoofed);
            _aimActive = true;
            _aimWrites++;
            LogFirst();
        }
        catch
        {
            _aimActive = false;
        }
    }

    private static void AimPostfix(object __instance)
    {
        if (!_aimActive) return;
        _aimActive = false;

        IntPtr ptr = PointerOf(__instance);
        if (ptr == IntPtr.Zero) return;

        try { WriteVec3(ptr + AIM_EULER, _aimSaved); }
        catch { }
    }

    // ------------------------------------------------------------ helpers ---

    private static Vector3 AddYaw(Vector3 value, float yaw)
    {
        float magnitude = value.magnitude;
        if (magnitude >= MinDirectionMagnitude && magnitude <= MaxDirectionMagnitude)
        {
            // A facing direction: rotate it around the world vertical.
            Quaternion rotation = Quaternion.AngleAxis(yaw, Vector3.up);
            return rotation * value;
        }

        // Euler angles in degrees: spin the yaw component.
        value.y = Mathf.Repeat(value.y + yaw, 360f);
        return value;
    }

    private static Vector3 AddPitch(Vector3 value, float pitch)
    {
        // curEulerAngles is in degrees; x is the up/down (pitch) component.
        value.x = Mathf.Clamp(value.x + pitch, -89f, 89f);
        return value;
    }

    private static Vector3 ReadVec3(IntPtr address)
    {
        // Read the three floats explicitly so this never depends on the
        // marshalling layout metadata of the Il2Cpp Vector3 struct.
        return new Vector3(
            Marshal.PtrToStructure<float>(address),
            Marshal.PtrToStructure<float>(address + 4),
            Marshal.PtrToStructure<float>(address + 8));
    }

    private static void WriteVec3(IntPtr address, Vector3 value)
    {
        Marshal.StructureToPtr(value.x, address, false);
        Marshal.StructureToPtr(value.y, address + 4, false);
        Marshal.StructureToPtr(value.z, address + 8, false);
    }

    private static IntPtr PointerOf(object instance)
    {
        if (instance is not Il2CppObjectBase obj) return IntPtr.Zero;
        try { return obj.Pointer; } catch { return IntPtr.Zero; }
    }

    private static void LogFirst()
    {
        if (_loggedFirst) return;
        _loggedFirst = true;
        Plugin.LogSource?.LogInfo(
            $"[AntiAim] desync writing snapshots (movement={_movementWrites}, aim={_aimWrites})");
    }

    private static bool Patch(Type type, string prefixName, string postfixName)
    {
        if (type == null) return false;

        MethodInfo target = null;
        foreach (MethodInfo method in type.GetMethods(
                     BindingFlags.Public | BindingFlags.NonPublic |
                     BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (method.Name != "ohk") continue;
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length != 1) continue;
            if (parameters[0].ParameterType.Name != "fiu") continue;
            target = method;
            break;
        }

        if (target == null)
        {
            Plugin.LogSource?.LogInfo($"[AntiAim] {type.Name}.ohk(fiu) not found");
            return false;
        }

        MethodInfo prefix = typeof(AntiAimNetwork).GetMethod(
            prefixName, BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo postfix = typeof(AntiAimNetwork).GetMethod(
            postfixName, BindingFlags.Static | BindingFlags.NonPublic);

        try
        {
            _harmony.Patch(target,
                prefix: prefix != null ? new HarmonyMethod(prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(postfix) : null);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[AntiAim] could not patch {type.Name}.ohk: {e.Message}");
            return false;
        }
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

    private static Type FindTypeByName(string shortName)
    {
        var assemblies = new List<Assembly>(AppDomain.CurrentDomain.GetAssemblies());

        try
        {
            foreach (var context in System.Runtime.Loader.AssemblyLoadContext.All)
            {
                foreach (var assembly in context.Assemblies)
                {
                    if (!assemblies.Contains(assembly)) assemblies.Add(assembly);
                }
            }
        }
        catch { }

        foreach (Assembly assembly in assemblies)
        {
            try
            {
                Type direct = assembly.GetType(shortName);
                if (direct != null) return direct;
            }
            catch { }

            try
            {
                foreach (Type type in assembly.GetTypes())
                {
                    if (type.Name == shortName) return type;
                }
            }
            catch { }
        }

        return null;
    }
}
