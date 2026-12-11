using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MyDynamicESP;

// Hooks the local hit-marker callback (HitMarkerView.pey) which receives the
// final hit result (bbp) for damage dealt by the local player.
public static class HitNotifyModule
{
    private const int BBR_DAMAGE = 0x18;
    private const int BBR_HITINFO = 0x28;
    private const int BBR_FLAGS = 0x30;
    private const int BBR_ATTACKER = 0x38;

    // PlayerController -> NetworkController -> Controller base edq.
    private const int PC_NETWORK = 0x110;
    private const int CONTROLLER_EDQ = 0x38;

    private const int CGB_POSITION = 0x10;
    private const int CGB_TOTAL_DAMAGE = 0x2C;
    private const int CGB_HITS = 0x38;

    private const int ARRAY_LENGTH = 0x18;
    private const int ARRAY_DATA = 0x20;
    private const int CFX_DAMAGE = 0x2C;
    private const int CFX_BONE = 0x34;

    private static Harmony _harmony;
    private static bool _installed;
    private static readonly Dictionary<int, float> Health = new Dictionary<int, float>();
    private static IntPtr _localEdq;

    // Called every frame by the behaviour with the resolved local player.
    public static void SetLocalPlayer(Component localPlayer)
    {
        if (localPlayer == null) { _localEdq = IntPtr.Zero; return; }
        try
        {
            IntPtr network = Marshal.ReadIntPtr(localPlayer.Pointer, PC_NETWORK);
            _localEdq = network != IntPtr.Zero ? Marshal.ReadIntPtr(network, CONTROLLER_EDQ) : IntPtr.Zero;
        }
        catch { _localEdq = IntPtr.Zero; }
    }

    public static float GetHealth(int id)
    {
        if (id == 0) return 100f;
        if (Health.TryGetValue(id, out float value)) return value;
        return 100f;
    }

    public static void Prune(IEnumerable<int> alive)
    {
        if (alive == null) return;
        var set = alive as HashSet<int> ?? new HashSet<int>(alive);
        var dead = new List<int>();
        foreach (var key in Health.Keys)
            if (!set.Contains(key)) dead.Add(key);
        foreach (var key in dead) Health.Remove(key);
    }

    public static void Initialize()
    {
        if (_installed) return;

        try
        {
            _harmony = new Harmony("com.you.dynamicesp.hitnotify");

            // Outgoing hits (our damage) are only used to keep the enemy health
            // bars up to date - they are never shown in the feed.
            Type outgoing = FindTypeByName("HitMarkerView");
            MethodInfo outgoingTarget = FindSingleArgMethod(outgoing, "pey");
            if (outgoingTarget != null)
            {
                MethodInfo postfix = typeof(HitNotifyModule).GetMethod(
                    nameof(OnHitPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(outgoingTarget, postfix: new HarmonyMethod(postfix));
                Plugin.LogSource?.LogInfo("[Hit] outgoing health tracker installed");
            }

            // Incoming damage HUD (HitIndicatorView) is the real local-player
            // damage tracker. Everything logged from here is damage WE took.
            Type incoming = FindTypeByName("HitIndicatorView");
            MethodInfo incomingTarget = FindSingleArgMethod(incoming, "bdvh");
            if (incomingTarget != null)
            {
                MethodInfo postfix = typeof(HitNotifyModule).GetMethod(
                    nameof(OnIncomingPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(incomingTarget, postfix: new HarmonyMethod(postfix));
                Plugin.LogSource?.LogInfo("[Hit] incoming damage tracker installed");
            }

            _installed = outgoingTarget != null || incomingTarget != null;
            if (!_installed)
                Plugin.LogSource?.LogInfo("[Hit] damage hooks not found, notifications disabled");
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[Hit] Hook failed: {e.Message}");
        }
    }

    private static MethodInfo FindSingleArgMethod(Type type, string name)
    {
        if (type == null) return null;
        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (m.Name == name && m.GetParameters().Length == 1) return m;
        }
        return null;
    }

    public static void Reset()
    {
        Health.Clear();
        HitNotification.Clear();
        _localEdq = IntPtr.Zero;
    }

    public static void Dispose()
    {
        try { _harmony?.UnpatchSelf(); } catch { }
        _harmony = null;
        _installed = false;
        Reset();
    }

    private static void OnHitPostfix(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length == 0) return;
            if (!(__args[0] is Il2CppObjectBase result)) return;

            IntPtr ptr = result.Pointer;
            if (ptr == IntPtr.Zero) return;

            // Only show hits caused by the local player. The attacker field is
            // the hit network controller (edq); compare it to ours.
            if (_localEdq != IntPtr.Zero)
            {
                IntPtr attacker = IntPtr.Zero;
                try { attacker = Marshal.ReadIntPtr(ptr, BBR_ATTACKER); } catch { }
                if (attacker == IntPtr.Zero || attacker != _localEdq) return;
            }

            int damage = Marshal.ReadInt32(ptr, BBR_DAMAGE);

            IntPtr hitInfo = Marshal.ReadIntPtr(ptr, BBR_HITINFO);
            if (damage <= 0) damage = SumHitDamage(hitInfo);
            if (damage < 0) damage = 0;

            Vector3 hitPosition = ReadVector(hitInfo, CGB_POSITION);
            int targetId = FindTargetId(hitPosition);

            float remaining;
            if (targetId != 0)
            {
                if (!Health.TryGetValue(targetId, out remaining)) remaining = 100f;
                remaining = Mathf.Max(0f, remaining - damage);
                Health[targetId] = remaining;
            }
            else
            {
                remaining = Mathf.Max(0f, 100f - damage);
            }

            // Do not log damage we deal. This hook exists only to keep the ESP
            // health bars accurate for the enemies we hit.
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Hit] postfix failed: {e.Message}");
        }
    }

    // Incoming damage: HitIndicatorView.bdvh(cgb) is only raised for the local
    // player taking damage, which is exactly what the damage tracker should log.
    private static void OnIncomingPostfix(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length == 0) return;
            if (!(__args[0] is Il2CppObjectBase result)) return;

            IntPtr ptr = result.Pointer;
            if (ptr == IntPtr.Zero) return;

            int bone = ReadBone(ptr);
            int damage = SumHitDamage(ptr);
            if (damage <= 0)
            {
                try { damage = Marshal.ReadInt32(ptr, CGB_TOTAL_DAMAGE); } catch { damage = 0; }
            }

            if (damage <= 0 || damage > 1000) return;

            bool headshot = bone == 0 || bone == 1;
            string part = BodyPartName(bone, headshot);
            HitNotification.Push($"Took {damage} damage in {part}", headshot);
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Hit] incoming postfix failed: {e.Message}");
        }
    }

    private static int ReadBone(IntPtr hitInfo)
    {
        if (hitInfo == IntPtr.Zero) return 3;
        try
        {
            IntPtr array = Marshal.ReadIntPtr(hitInfo, CGB_HITS);
            if (array == IntPtr.Zero) return 3;
            int length = Marshal.ReadInt32(array, ARRAY_LENGTH);
            if (length <= 0) return 3;
            IntPtr first = Marshal.ReadIntPtr(array, ARRAY_DATA);
            if (first == IntPtr.Zero) return 3;
            int bone = Marshal.ReadInt32(first, CFX_BONE);
            return bone >= 0 && bone <= 60 ? bone : 3;
        }
        catch { return 3; }
    }

    private static int SumHitDamage(IntPtr hitInfo)
    {
        if (hitInfo == IntPtr.Zero) return 0;
        try
        {
            IntPtr array = Marshal.ReadIntPtr(hitInfo, CGB_HITS);
            if (array == IntPtr.Zero) return 0;
            int length = Marshal.ReadInt32(array, ARRAY_LENGTH);
            if (length <= 0 || length > 32) return 0;

            int total = 0;
            for (int i = 0; i < length; i++)
            {
                IntPtr element = Marshal.ReadIntPtr(array, ARRAY_DATA + i * IntPtr.Size);
                if (element == IntPtr.Zero) continue;
                int value = Marshal.ReadInt32(element, CFX_DAMAGE);
                if (value > 0 && value <= 500) total += value;
            }
            return total;
        }
        catch { return 0; }
    }

    private static Vector3 ReadVector(IntPtr address, int offset)
    {
        if (address == IntPtr.Zero) return Vector3.zero;
        try
        {
            float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset));
            float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset + 4));
            float z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset + 8));
            return new Vector3(x, y, z);
        }
        catch { return Vector3.zero; }
    }

    private static int IdOf(Tracked target)
    {
        if (target == null || target.Transform == null) return 0;
        foreach (var kv in EspModule.TrackedDict)
        {
            if (ReferenceEquals(kv.Value, target)) return kv.Key;
        }
        return 0;
    }

    private static int FindTargetId(Vector3 hitPosition)
    {
        int bestId = IdOf(RageBotModule.Target);
        if (bestId == 0) bestId = IdOf(AimbotModule.CurrentTarget);
        if (bestId != 0) return bestId;

        if (hitPosition == Vector3.zero) return 0;

        float bestDistance = 8f;
        foreach (var kv in EspModule.TrackedDict)
        {
            var t = kv.Value;
            if (t == null || t.Transform == null) continue;
            float distance;
            try { distance = Vector3.Distance(t.Transform.position, hitPosition); }
            catch { continue; }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestId = kv.Key;
            }
        }

        return bestId;
    }

    private static string BodyPartName(int bone, bool headshot)
    {
        if (headshot) return "head";

        switch (bone)
        {
            case 0: return "head";
            case 1: return "neck";
            case 2:
            case 3:
            case 19: return "chest";
            case 4:
            case 5:
            case 6:
            case 7:
            case 8:
            case 9:
            case 10:
            case 11: return "arm";
            case 12: return "stomach";
            case 13:
            case 14:
            case 15:
            case 16:
            case 17:
            case 18:
            case 20:
            case 21: return "leg";
            default:
                if (bone >= 22) return "arm";
                return "chest";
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
}
