using UnityEngine;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes;

namespace MyDynamicESP;

public enum AimBone
{
    Head = 0,
    Neck = 1,
    Chest = 2
}

public static class AimbotModule
{
    public static bool Enabled = false;
    public static float Fov = 20f;
    public static bool DrawFovCircle = false;
    public static float Sensitivity = 0.15f;
    public static AimBone Bone = AimBone.Neck;
    public static bool AimOnTeammates = false;

    public static bool HasTarget = false;
    public static Vector3 TargetDirection = Vector3.zero;
    public static Vector3 TargetPoint = Vector3.zero;
    public static float TargetAngleX = 0f;
    public static float TargetAngleY = 0f;

    private static Tracked _currentTarget;
    private const float HeadOffset = 1.6f;
    private const float ChestOffset = 1.1f;
    private const float NeckOffset = 1.45f;

    private const int OFF_BIPED_HEAD = 0x20;
    private const int OFF_BIPED_NECK = 0x28;
    private const int OFF_BIPED_SPINE = 0x30;

    private static readonly Dictionary<int, Animator> _animatorCache = new();
    private static readonly Dictionary<int, Transform> _boneCache = new();

    public static Tracked CurrentTarget => _currentTarget;

    public static void Update(Camera cam, int localTeam, Dictionary<int, Tracked> tracked)
    {
        HasTarget = false;
        TargetAngleX = 0f;
        TargetAngleY = 0f;

        if (!Enabled) return;
        if (cam == null) return;

        Vector3 camPos = cam.transform.position;
        Vector3 camForward = cam.transform.forward;

        _currentTarget = FindBestTarget(cam, tracked, localTeam);

        if (_currentTarget == null || _currentTarget.Transform == null) return;

        Vector3 center = GetAimPoint(_currentTarget);
        Vector3 dir = center - camPos;
        if (dir.sqrMagnitude < 0.0001f) return;

        TargetPoint = center;
        TargetDirection = dir.normalized;
        HasTarget = true;

        Vector3 local = cam.transform.InverseTransformDirection(TargetDirection);
        if (local.z <= 0.001f) { HasTarget = false; return; }

        TargetAngleX = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
        TargetAngleY = -Mathf.Atan2(local.y, local.z) * Mathf.Rad2Deg;
    }

    public static Vector3 GetAimPoint(Tracked t)
    {
        if (t == null || t.Transform == null) return Vector3.zero;

        // 1. BipedMap (самый точный для этой игры)
        if (t.BipedMap != null)
        {
            int offset = Bone == AimBone.Head ? OFF_BIPED_HEAD
                       : Bone == AimBone.Neck ? OFF_BIPED_NECK
                       : OFF_BIPED_SPINE;

            var tr = ReadTransform(t.BipedMap, offset);
            if (tr != null) return tr.position;
        }

        // 2. Animator
        int id = t.Transform.gameObject.GetInstanceID();
        var anim = GetCachedAnimator(id, t.Transform.gameObject);
        if (anim != null && anim.isHuman)
        {
            HumanBodyBones hb = Bone == AimBone.Head ? HumanBodyBones.Head
                               : Bone == AimBone.Neck ? HumanBodyBones.Neck
                               : HumanBodyBones.Chest;

            var tr = GetCachedBone(id, anim, hb);
            if (tr != null) return tr.position;
        }

        // 3. Фоллбэк
        float fallback = Bone == AimBone.Head ? HeadOffset
                       : Bone == AimBone.Neck ? NeckOffset
                       : ChestOffset;
        return t.Transform.position + Vector3.up * fallback;
    }

    private static Animator GetCachedAnimator(int id, GameObject go)
    {
        if (_animatorCache.TryGetValue(id, out var cached) && cached != null) return cached;
        try
        {
            var anim = go.GetComponentInChildren<Animator>();
            _animatorCache[id] = anim;
            return anim;
        }
        catch { return null; }
    }

    private static Transform GetCachedBone(int id, Animator anim, HumanBodyBones hb)
    {
        int key = id ^ (int)hb;
        if (_boneCache.TryGetValue(key, out var cached) && cached != null) return cached;
        try
        {
            var tr = anim.GetBoneTransform(hb);
            _boneCache[key] = tr;
            return tr;
        }
        catch { return null; }
    }

    private static Transform ReadTransform(object obj, int offset)
    {
        try
        {
            if (!(obj is Il2CppObjectBase baseObj)) return null;
            IntPtr ptr = baseObj.Pointer;
            if (ptr == IntPtr.Zero) return null;

            IntPtr bonePtr = Marshal.ReadIntPtr(ptr, offset);
            if (bonePtr == IntPtr.Zero) return null;

            var tr = new Transform(bonePtr);
            if (tr == null || tr.Pointer == IntPtr.Zero) return null;
            return tr;
        }
        catch { return null; }
    }

    private static Tracked FindBestTarget(Camera cam,
                                           Dictionary<int, Tracked> tracked, int localTeam)
    {
        Tracked best = null;
        float bestDistanceSq = float.MaxValue;
        Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        float fovRadius = Mathf.Max(0f, Fov) * (Screen.height / 180f);
        float fovRadiusSq = fovRadius * fovRadius;

        foreach (var t in tracked.Values)
        {
            if (t == null || t.Transform == null) continue;
            try { if (!t.Transform.gameObject.activeInHierarchy) continue; } catch { }

            if (!AimOnTeammates && localTeam > 0 && t.Team > 0 && t.Team == localTeam) continue;

            Vector3 bonePoint = GetAimPoint(t);
            Vector3 screenPoint = cam.WorldToScreenPoint(bonePoint);
            if (screenPoint.z <= 0f) continue;

            Vector2 delta = new Vector2(screenPoint.x - screenCenter.x,
                                        screenPoint.y - screenCenter.y);
            float distanceSq = delta.sqrMagnitude;

            // FOV uses the same screen-space radius as the visible circle.
            if (distanceSq > fovRadiusSq || distanceSq >= bestDistanceSq) continue;

            bestDistanceSq = distanceSq;
            best = t;
        }

        return best;
    }

    public static void ClearCaches()
    {
        _animatorCache.Clear();
        _boneCache.Clear();
    }
}
