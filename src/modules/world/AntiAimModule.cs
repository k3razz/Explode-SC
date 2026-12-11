using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace MyDynamicESP;

public enum AntiAimMode
{
    Static = 0,
    Spin = 1,
    Jitter = 2,
    Random = 3
}

// Anti-aim rotates the third-person character model.
//
//   Yaw   (left/right/forward/back) -> the WHOLE body spins around vertical.
//   Pitch (up/down)                 -> ONLY the torso leans while the legs stay
//                                      planted.
//
// Two delivery modes:
//   Network (default) -> the offset is injected into the outgoing player
//          snapshot (AntiAimNetwork), so ONLY other players see the rotation.
//          The local live model, viewmodel, camera and aim stay untouched.
//   Local             -> the offset is applied to the local bones (Hip for yaw,
//          Spine for pitch), which rotates the model only in our own view.
//
// The first-person viewmodel (the _armsBiped rig) is never touched and the
// camera / aim controller / player root are never moved.
//
// The local offset is applied in LateUpdate (after the animator wrote the pose)
// and again in Camera.onPreCull / onPostRender, so the frame that is actually
// drawn is always rotated even if the game rewrites the bones after LateUpdate.
public static class AntiAimModule
{
    public static bool Enabled = false;
    public static bool Network = true;   // desync: other players see the rotation
    public static bool Local = false;    // rotate our own view too
    public static float Pitch = 0f;   // degrees, negative = up, positive = down
    public static float Yaw = 0f;     // degrees, -180..180

    // Spin / Jitter / Random automation. The manual Pitch/Yaw above are the
    // base values; EffectiveYaw/EffectivePitch below are what is actually sent
    // to the network and applied to the local model this frame.
    public static AntiAimMode Mode = AntiAimMode.Static;
    public static float SpinSpeed = 360f; // degrees per second

    public static float EffectiveYaw { get; private set; }
    public static float EffectivePitch { get; private set; }

    private static float _spinAngle;
    private static float _jitterYaw;
    private static float _jitterPitch;
    private static float _jitterNext;
    private static float _randomNext;
    private static int _randomChoice = -1;
    private static float _randomBaseYaw;

    // PlayerController -> _characterBiped (BipedMap)
    private const int PC_CHARACTER_BIPED = 0x30;
    // PlayerController -> cfmg, the active biped used by the rendered model
    private const int PC_ACTIVE_BIPED = 0x120;

    // BipedMap bones
    private const int BIPED_SPINE = 0x30;
    private const int BIPED_SPINE1 = 0x38;
    private const int BIPED_SPINE2 = 0x40;
    private const int BIPED_HIP = 0x88;

    private const float MaxPitch = 80f;
    private const float MaxYaw = 180f;

    private static bool _registered;
    private static bool _registrationFailed;
    private static Camera.CameraCallback _preCullCallback;
    private static Camera.CameraCallback _postRenderCallback;

    // 2 biped variants, each contributes a Hip (yaw) and a Spine (pitch).
    private const int MaxBones = 4;
    private static readonly Transform[] _bones = new Transform[MaxBones];
    private static readonly bool[] _yawBone = new bool[MaxBones];
    private static readonly Transform[] _hipFor = new Transform[MaxBones];
    private static readonly Quaternion[] _savedWorlds = new Quaternion[MaxBones];
    private static int _boneCount;

    private static Transform _root;
    private static IntPtr _playerPtr;
    private static IntPtr _resolvedPlayerPtr;
    private static bool _loggedApply;

    private static bool _applied;
    private static bool _localApplied;

    // LateUpdate latch: remember what we wrote so repeating it on a bone the
    // game has not overwritten does not accumulate.
    private static readonly Quaternion[] _lateLastWritten = new Quaternion[MaxBones];
    private static readonly Quaternion[] _lateBase = new Quaternion[MaxBones];
    private static readonly Quaternion[] _lateDelta = new Quaternion[MaxBones];
    private static readonly bool[] _lateValid = new bool[MaxBones];

    public static void Reset()
    {
        RestoreApplied();
        for (int i = 0; i < _bones.Length; i++) _bones[i] = null;
        for (int i = 0; i < _hipFor.Length; i++) _hipFor[i] = null;
        for (int i = 0; i < _lateValid.Length; i++) _lateValid[i] = false;
        _boneCount = 0;
        _root = null;
        _playerPtr = IntPtr.Zero;
        _resolvedPlayerPtr = IntPtr.Zero;
        _loggedApply = false;
        _localApplied = false;
    }

    // Restores a locally applied rotation without throwing away the resolved
    // bones (used while the anti-aim stays enabled in network-only mode).
    private static void ResetLocalBones()
    {
        RestoreApplied();
        for (int i = 0; i < _lateValid.Length; i++) _lateValid[i] = false;
        _localApplied = false;
    }

    private static void UpdateModeAngles(float dt)
    {
        float baseYaw = Mathf.Clamp(Yaw, -MaxYaw, MaxYaw);
        float basePitch = Mathf.Clamp(Pitch, -MaxPitch, MaxPitch);
        float yaw = baseYaw;
        float pitch = basePitch;

        float now = Time.unscaledTime;

        switch (Mode)
        {
            case AntiAimMode.Spin:
                _spinAngle = Mathf.Repeat(_spinAngle + SpinSpeed * dt, 360f);
                yaw = baseYaw + _spinAngle;
                break;

            case AntiAimMode.Jitter:
                if (now >= _jitterNext)
                {
                    _jitterNext = now + UnityEngine.Random.Range(0.05f, 0.14f);
                    _jitterYaw = UnityEngine.Random.Range(-180f, 180f);
                    _jitterPitch = UnityEngine.Random.Range(-50f, 50f);
                }
                yaw = _jitterYaw;
                pitch = _jitterPitch;
                break;

            case AntiAimMode.Random:
                if (now >= _randomNext)
                {
                    _randomNext = now + UnityEngine.Random.Range(1.2f, 3.0f);
                    _randomChoice = UnityEngine.Random.Range(0, 3);
                    _randomBaseYaw = UnityEngine.Random.Range(-180f, 180f);
                    _spinAngle = 0f;
                }

                if (_randomChoice == 1)
                {
                    if (now >= _jitterNext)
                    {
                        _jitterNext = now + UnityEngine.Random.Range(0.05f, 0.14f);
                        _jitterYaw = UnityEngine.Random.Range(-180f, 180f);
                        _jitterPitch = UnityEngine.Random.Range(-50f, 50f);
                    }
                    yaw = _jitterYaw;
                    pitch = _jitterPitch;
                }
                else if (_randomChoice == 2)
                {
                    _spinAngle = Mathf.Repeat(_spinAngle + SpinSpeed * dt, 360f);
                    yaw = _spinAngle;
                }
                else
                {
                    yaw = _randomBaseYaw;
                }
                break;
        }

        EffectiveYaw = yaw;
        EffectivePitch = Mathf.Clamp(pitch, -MaxPitch, MaxPitch);
    }

    public static void Update(Component localPlayer)
    {
        EnsureRegistered();

        // Install the outgoing-snapshot hooks as soon as the interop types are
        // available, even while the feature is off (cheap and one-shot).
        if (Network) AntiAimNetwork.EnsurePatched();

        if (!Enabled)
        {
            Reset();
            return;
        }

        // Modes are evaluated even when only the network desync is active, so
        // the outgoing snapshots get the animated angle.
        UpdateModeAngles(Time.unscaledDeltaTime);

        if (localPlayer == null) return;

        // Desync only: never touch the local bones, and drop a rotation that
        // may have been applied before the mode was switched off.
        if (!Local)
        {
            if (_localApplied) ResetLocalBones();
            return;
        }

        try
        {
            _playerPtr = localPlayer.Pointer;

            // Re-resolve when the player object changes (respawn/round restart)
            // or when a cached bone was destroyed.
            bool stale = _boneCount == 0 || _playerPtr != _resolvedPlayerPtr;
            for (int i = 0; i < _boneCount && !stale; i++)
                if (_bones[i] == null) stale = true;
            if (stale) ResolveBones();

            if (_root == null) { try { _root = localPlayer.transform; } catch { _root = null; } }
        }
        catch { }

        ApplyLateRotation();
    }

    private static void ResolveBones()
    {
        if (_playerPtr == IntPtr.Zero) return;

        _resolvedPlayerPtr = _playerPtr;
        _boneCount = 0;

        // Only the third-person character body is rotated. The "active" biped
        // (cfmg) can point at the first-person arms rig, so rotating it would
        // spin the client's viewmodel; use it strictly as a fallback when the
        // body does not expose any torso bones.
        AddTorso(_playerPtr, PC_CHARACTER_BIPED);
        if (_boneCount == 0) AddTorso(_playerPtr, PC_ACTIVE_BIPED);

        for (int i = _boneCount; i < _bones.Length; i++)
        {
            _bones[i] = null;
            _hipFor[i] = null;
            _lateValid[i] = false;
        }
    }

    private static void AddTorso(IntPtr player, int bipedOffset)
    {
        try
        {
            IntPtr biped = Marshal.ReadIntPtr(player, bipedOffset);
            if (biped == IntPtr.Zero) return;

            IntPtr hipPtr = Marshal.ReadIntPtr(biped, BIPED_HIP);
            IntPtr spinePtr = ReadFirstBone(biped, BIPED_SPINE, BIPED_SPINE1, BIPED_SPINE2);

            Transform hip = AddBone(hipPtr, true, null);
            // Spine lean axis follows the (already yawed) hip so the torso
            // pitches relative to the rotated body.
            AddBone(spinePtr, false, hip);
        }
        catch { }
    }

    private static Transform AddBone(IntPtr ptr, bool yaw, Transform hip)
    {
        if (ptr == IntPtr.Zero || _boneCount >= MaxBones) return null;

        // Skip duplicates (one variant may alias the other's biped).
        for (int i = 0; i < _boneCount; i++)
            if (_bones[i] != null && _bones[i].Pointer == ptr) return _bones[i];

        try
        {
            var tr = new Transform(ptr);
            if (tr == null || tr.Pointer == IntPtr.Zero) return null;

            int idx = _boneCount++;
            _bones[idx] = tr;
            _yawBone[idx] = yaw;
            _hipFor[idx] = hip;
            return tr;
        }
        catch { return null; }
    }

    private static IntPtr ReadFirstBone(IntPtr biped, int a, int b, int c)
    {
        IntPtr p = Marshal.ReadIntPtr(biped, a);
        if (p != IntPtr.Zero) return p;
        p = Marshal.ReadIntPtr(biped, b);
        if (p != IntPtr.Zero) return p;
        return Marshal.ReadIntPtr(biped, c);
    }

    private static Quaternion BoneDelta(int i)
    {
        if (_yawBone[i])
        {
            float yaw = EffectiveYaw;
            if (Mathf.Abs(yaw) < 0.01f) return Quaternion.identity;

            Vector3 up = _root != null ? _root.up : Vector3.up;
            if (up.sqrMagnitude < 0.01f) up = Vector3.up;
            return Quaternion.AngleAxis(yaw, up.normalized);
        }

        float pitch = EffectivePitch;
        if (Mathf.Abs(pitch) < 0.01f) return Quaternion.identity;

        // Lean around the body's own right axis (post-yaw hip).
        Vector3 right = _hipFor[i] != null ? _hipFor[i].right
                      : (_root != null ? _root.right : Vector3.right);
        if (right.sqrMagnitude < 0.01f) right = Vector3.right;
        return Quaternion.AngleAxis(pitch, right.normalized);
    }

    private static void ApplyLateRotation()
    {
        if (_boneCount == 0) return;

        try
        {
            _localApplied = true;

            // Bones are stored as [hip, spine] per biped, so the hip yaw is
            // written before the spine reads the hip's new right axis.
            for (int i = 0; i < _boneCount; i++)
            {
                Transform bone = _bones[i];
                if (bone == null) continue;

                Quaternion delta = BoneDelta(i);
                Quaternion current = bone.rotation;
                bool latched = _lateValid[i] && Quaternion.Angle(current, _lateLastWritten[i]) < 0.5f;
                bool sameDelta = _lateValid[i] && Quaternion.Angle(delta, _lateDelta[i]) < 0.01f;
                if (latched && sameDelta) continue;

                Quaternion baseRot = latched ? _lateBase[i] : current;
                _lateBase[i] = baseRot;
                _lateDelta[i] = delta;
                _lateLastWritten[i] = delta * baseRot;
                _lateValid[i] = true;
                bone.rotation = _lateLastWritten[i];
            }

            if (!_loggedApply)
            {
                _loggedApply = true;
                Plugin.LogSource?.LogInfo($"[AntiAim] rotating {_boneCount} body bone(s)");
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[AntiAim] body rotation failed: {e.Message}");
        }
    }

    private static void EnsureRegistered()
    {
        if (_registered || _registrationFailed) return;

        try
        {
            _preCullCallback = DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new Action<Camera>(OnPreCull));
            _postRenderCallback = DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new Action<Camera>(OnPostRender));

            // Camera.onPreCull is a native static delegate field. Combine with
            // anything already present so other systems keep working.
            Camera.onPreCull = Combine(Camera.onPreCull, _preCullCallback);
            Camera.onPostRender = Combine(Camera.onPostRender, _postRenderCallback);

            _registered = true;
            Plugin.LogSource?.LogInfo("[AntiAim] render callbacks registered");
        }
        catch (Exception e)
        {
            _registrationFailed = true;
            Plugin.LogSource?.LogDebug($"[AntiAim] render hooks failed: {e.Message}");
        }
    }

    private static Camera.CameraCallback Combine(Camera.CameraCallback a, Camera.CameraCallback b)
    {
        if (a == null) return b;
        try
        {
            return (Camera.CameraCallback)Il2CppSystem.Delegate.Combine(a, b);
        }
        catch
        {
            return b;
        }
    }

    private static void OnPreCull(Camera cam)
    {
        if (!Enabled || !Local || cam == null || _applied) return;
        if (Mathf.Abs(EffectivePitch) < 0.01f && Mathf.Abs(EffectiveYaw) < 0.01f) return;
        if (_playerPtr != IntPtr.Zero && (_boneCount == 0 || _playerPtr != _resolvedPlayerPtr)) ResolveBones();
        if (_boneCount == 0) return;

        try
        {
            _applied = true;
            for (int i = 0; i < _boneCount; i++)
            {
                Transform bone = _bones[i];
                if (bone == null) continue;

                Quaternion delta = BoneDelta(i);
                Quaternion current = bone.rotation;
                bool alreadyLate = _lateValid[i]
                    && Quaternion.Angle(current, _lateLastWritten[i]) < 0.5f;

                _savedWorlds[i] = alreadyLate ? _lateBase[i] : current;
                bone.rotation = delta * _savedWorlds[i];
            }
        }
        catch (Exception e)
        {
            _applied = false;
            Plugin.LogSource?.LogDebug($"[AntiAim] pre-cull rotation failed: {e.Message}");
        }
    }

    private static void OnPostRender(Camera cam)
    {
        RestoreApplied();
    }

    private static void RestoreApplied()
    {
        if (!_applied) return;
        _applied = false;

        for (int i = 0; i < _boneCount; i++)
        {
            try
            {
                Transform bone = _bones[i];
                if (bone != null) bone.rotation = _savedWorlds[i];
            }
            catch { }
        }
    }
}
