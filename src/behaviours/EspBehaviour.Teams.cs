using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes;

namespace MyDynamicESP;

public partial class EspBehaviour
{
    int ReadTeamFromMember(MemberInfo member, object target)
    {
        if (member == null || target == null) return -1;
        try
        {
            object val = null;
            if (member is MethodInfo m) val = m.Invoke(target, null);
            else if (member is PropertyInfo p) val = p.GetValue(target);
            else if (member is FieldInfo f) val = f.GetValue(target);
            if (val != null) return Convert.ToInt32(val is Enum en ? (object)en : val);
        }
        catch { }
        return -1;
    }

    [HideFromIl2Cpp]
    int ReadByteAtOffset(object obj, int offset)
    {
        try
        {
            IntPtr ptr = IntPtr.Zero;
            if (obj is Il2CppObjectBase il2cppObj) ptr = il2cppObj.Pointer;
            else if (obj is Component comp) ptr = comp.Pointer;
            if (ptr == IntPtr.Zero) return -1;
            return Marshal.ReadByte(ptr, offset);
        }
        catch { return -1; }
    }

    [HideFromIl2Cpp]
    int ReadTeam(Component component, bool isBot)
    {
        if (component == null) return -1;
        if (isBot)
        {
            int offTeam = ReadByteAtOffset(component, OFF_BOT_TEAM);
            if (offTeam > 0 && offTeam <= 3) return offTeam;
            int viaCfmp = ReadTeamViaCfmp(component);
            if (viaCfmp >= 0) return viaCfmp;
            return -1;
        }
        return ReadTeamViaCfmp(component);
    }

    [HideFromIl2Cpp]
    int ReadTeamViaCfmp(Component component)
    {
        if (component == null) return -1;
        int viaMember = ReadTeamFromMember(_playerTeamMember, component);
        if (viaMember > 0 && viaMember <= 3) return viaMember;
        try
        {
            int t = Marshal.ReadByte(component.Pointer, OFF_PC_CFMP);
            if (t > 0 && t <= 3) return t;
        }
        catch { }
        return -1;
    }

    [HideFromIl2Cpp]
    Component FindPlayerManager()
    {
        if (_playerManagerType == null) return null;
        if (_cachedPm != null)
        {
            try { if (_cachedPm.Pointer != IntPtr.Zero) return _cachedPm; } catch { }
            _cachedPm = null;
        }
        try
        {
            var obj = UnityEngine.Object.FindObjectOfType(_playerManagerType);
            if (obj != null)
            {
                _cachedPm = obj.TryCast<Component>();
                if (_cachedPm != null)
                {
                    Plugin.LogSource?.LogInfo("[ESP] PlayerManager found via FindObjectOfType");
                    return _cachedPm;
                }
            }
        }
        catch (Exception e)
        {
            LogThrottled("pm_foft_ex", $"[ESP] FindObjectOfType(PM) EX: {e.Message}", true);
        }
        return null;
    }

    [HideFromIl2Cpp]
    Component ReadLocalPlayerFromPm(Component pm)
    {
        if (pm == null) return null;
        try
        {
            IntPtr lpPtr = Marshal.ReadIntPtr(pm.Pointer, OFF_PM_CFOG);
            if (lpPtr != IntPtr.Zero)
            {
                var lp = new Component(lpPtr);
                if (lp != null && lp.Pointer != IntPtr.Zero) return lp;
            }
        }
        catch { }
        try
        {
            var dpkyProp = _playerManagerType.GetProperty("dpky",
                (Il2CppSystem.Reflection.BindingFlags)(int)(
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance));
            if (dpkyProp != null)
            {
                var val = dpkyProp.GetValue(pm.Cast<Il2CppSystem.Object>());
                if (val != null)
                {
                    var comp = val.TryCast<Component>();
                    if (comp != null) return comp;
                }
            }
        }
        catch { }
        try
        {
            var cfogField = _playerManagerType.GetField("<cfog>k__BackingField",
                (Il2CppSystem.Reflection.BindingFlags)(int)(
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance));
            if (cfogField != null)
            {
                var val = cfogField.GetValue(pm.Cast<Il2CppSystem.Object>());
                if (val != null)
                {
                    var comp = val.TryCast<Component>();
                    if (comp != null) return comp;
                }
            }
        }
        catch { }
        return null;
    }

    [HideFromIl2Cpp]
    void UpdateLocalTeam()
    {
        try
        {
            if (_playerManagerType == null) return;
            if (_cachedPm == null)
            {
                _pmRetryTimer += Time.deltaTime;
                if (_pmRetryTimer < PmRetryInterval) return;
                _pmRetryTimer = 0f;
            }
            var pm = FindPlayerManager();
            if (pm == null)
            {
                LogThrottled("pm_null", "[ESP] PlayerManager not found", true);
                return;
            }
            var localPlayer = ReadLocalPlayerFromPm(pm);
            if (localPlayer == null)
            {
                LogThrottled("cfog_null", "[ESP] localPlayer is null", true);
                return;
            }
            int newTeam = ReadTeamViaCfmp(localPlayer);
            if (newTeam >= 0 && newTeam != _localTeam)
            {
                Plugin.LogSource?.LogInfo($"[ESP] Local team: {_localTeam} -> {newTeam}");
                _localTeam = newTeam;
                _scanTimer = ScanInterval;
            }
        }
        catch (Exception e) { LogThrottled("localt_ex", $"[ESP] LocalTeam EX: {e.Message}", true); }
    }

    [HideFromIl2Cpp]
    private static bool IsTeamEnum(Type t) =>
        t != null && t.IsEnum && (t.Name == "Team" || (t.FullName != null && t.FullName.EndsWith(".Team")));

    [HideFromIl2Cpp]
    private static Type FindTypeByName(string shortName, out string full)
    {
        full = null;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try { var d = asm.GetType(shortName); if (d != null) { full = d.FullName; return d; } } catch { }
            try
            {
                foreach (var t in asm.GetTypes())
                {
                    if (t.Name == shortName) { full = t.FullName; return t; }
                }
            }
            catch { }
        }
        return null;
    }

    [HideFromIl2Cpp]
    private static Type FindTypeByFullName(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try { var t = asm.GetType(fullName); if (t != null) return t; } catch { }
        }
        return null;
    }

    [HideFromIl2Cpp]
    private static MemberInfo FindTeamMember(Type start, out string owner)
    {
        owner = null;
        if (start == null) return null;
        Type s = start; int depth = 0;
        while (s != null && s != typeof(object) && depth < 10)
        {
            foreach (var m in s.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.GetParameters().Length == 0 && IsTeamEnum(m.ReturnType)) { owner = $"{s.Name}.{m.Name}()"; return m; }
            foreach (var p in s.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (IsTeamEnum(p.PropertyType) && p.GetGetMethod(true) != null) { owner = $"{s.Name}.{p.Name}"; return p; }
            foreach (var f in s.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (IsTeamEnum(f.FieldType)) { owner = $"{s.Name}.{f.Name}"; return f; }
            s = s.BaseType; depth++;
        }
        return null;
    }

    [HideFromIl2Cpp]
    private static void ResolveTypes()
    {
        if (_resolved) return;
        _resolved = true;
        try
        {
            var bt = FindTypeByName("BotPlayerController", out _);
            var pt = FindTypeByName("PlayerController", out _);

            var pmType = FindTypeByFullName("Chillow.StandChillow.Player.PlayerManager")
                         ?? FindTypeByName("PlayerManager", out _);

            if (bt != null) _botType = Il2CppType.From(bt);
            if (pt != null) _playerType = Il2CppType.From(pt);
            if (pmType != null) _playerManagerType = Il2CppType.From(pmType);

            _playerTeamMember = null;
            string owner = null;
            _playerTeamMember = FindTeamMember(pt, out owner);
            Plugin.LogSource?.LogInfo($"[ESP] Team member: {owner ?? "null"}");
            Plugin.LogSource?.LogInfo($"[ESP] Resolve: Bot={_botType != null}, Player={_playerType != null}, PM={_playerManagerType != null}, PMType={(pmType?.FullName ?? "null")}, Team={_playerTeamMember != null}");
        }
        catch (Exception e) { Plugin.LogSource?.LogError($"[ESP] ResolveTypes EX: {e}"); }
    }

    void DoScan()
    {
        try
        {
            ResolveTypes();
            if (_botType == null && _playerType == null) return;
            UpdateLocalTeam();

            AimbotModule.ClearCaches();

            EspModule.SeenList.Clear();
            ScanTypeInternal(_botType, true, "Bot");
            ScanTypeInternal(_playerType, false, "Player");
            var dead = new List<int>();
            foreach (var kv in EspModule.TrackedDict) if (!EspModule.SeenList.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var id in dead) EspModule.TrackedDict.Remove(id);

            var alive = new HashSet<int>();
            foreach (var kv in EspModule.TrackedDict) alive.Add(kv.Key);
            foreach (var id in EspModule.SeenList) alive.Add(id);
            HitNotifyModule.Prune(alive);
        }
        catch (Exception e) { LogThrottled("scan_ex", $"[ESP] DoScan EX: {e}", true); }
    }

    void ScanTypeInternal(Il2CppSystem.Type type, bool isBot, string label)
    {
        if (type == null) return;
        try
        {
            var arr = FindObjectsOfType(type, false);
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                try
                {
                    var o = arr[i];
                    if (o == null) continue;
                    var c = o.TryCast<Component>();
                    if (c == null) continue;
                    var tr = c.transform;
                    if (tr == null) continue;
                    var go = c.gameObject;
                    if (go == null) continue;
                    int id = go.GetInstanceID();
                    if (EspModule.SeenList.Contains(id)) continue;
                    EspModule.SeenList.Add(id);

                    int team = ReadTeam(c, isBot);
                    string name = TryGetName(c, isBot);
                    object biped = null;
                    try { var bf = c.GetType().GetField("_characterBiped", BindingFlags.NonPublic | BindingFlags.Instance); if (bf != null) biped = bf.GetValue(c); } catch { }

                    string weaponName = WeaponCheats.ReadWeaponName(c.Pointer);
                    IntPtr pointer = c.Pointer;

                    bool isNew = !EspModule.TrackedDict.ContainsKey(id);
                    EspModule.TrackedDict[id] = new Tracked
                    {
                        Transform = tr,
                        IsBot = isBot,
                        Team = TeamFilter.Apply(team),
                        Name = name,
                        BipedMap = biped,
                        Id = id,
                        Pointer = pointer,
                        WeaponName = weaponName
                    };
                    if (isNew) Plugin.LogSource?.LogInfo($"[ESP] +{label}: '{name}' team={team} weapon='{weaponName}'");
                }
                catch { }
            }
        }
        catch { }
    }

    [HideFromIl2Cpp]
    string TryGetName(Component c, bool isBot)
    {
        try
        {
            foreach (var p in c.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (p.PropertyType == typeof(string))
                {
                    var v = p.GetValue(c) as string;
                    if (!string.IsNullOrEmpty(v) && v.Length < 25 && !v.Contains("Clone") && !v.Contains("Player") && !v.Contains("Bot")) return v;
                }
        }
        catch { }
        try { var n = c.gameObject.name; if (!string.IsNullOrEmpty(n) && n != "Player(Clone)" && n != "Bot" && n != "Player") return n; } catch { }
        return isBot ? "Bot" : "Player";
    }
}
