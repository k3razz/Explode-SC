using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MyDynamicESP;

// Moves the first-person camera backwards to produce a third-person view and
// makes the local character model visible (the game normally hides it in FPS).
public static class ThirdPersonModule
{
    public static bool Enabled = false;
    public static float Distance = 2.5f;

    private const int PC_CHARACTER_BIPED = 0x30;
    private const int PC_ARMS_BIPED = 0x38;

    private static Vector3 _restorePos;
    private static bool _hasRestore;
    private static bool _wasActive;
    private static Vector3 _basePos;
    private static Vector3 _lastApplied;
    private static bool _hasApplied;

    private static readonly List<(Renderer renderer, bool enabled)> _charRenderers =
        new List<(Renderer, bool)>();
    private static readonly List<(Renderer renderer, bool enabled)> _armsRenderers =
        new List<(Renderer, bool)>();
    private static readonly List<(Animator animator, bool enabled)> _charAnimators =
        new List<(Animator, bool)>();
    private static GameObject _charRoot;
    private static bool _charRootActive;
    private static bool _renderersCaptured;

    public static bool IsActive =>
        Enabled && (KeybindState.ThirdPerson.Key == KeyCode.None || KeybindState.ThirdPerson.Active);

    public static void Update(Component localPlayer)
    {
        Camera cam;
        try { cam = Camera.main; } catch { return; }
        if (cam == null) return;

        if (!IsActive)
        {
            if (_wasActive && _hasRestore)
            {
                try { cam.transform.position = _restorePos; } catch { }
            }
            RestoreRenderers();
            _wasActive = false;
            _hasApplied = false;
            return;
        }

        ApplyRenderers(localPlayer);

        Vector3 current = cam.transform.position;

        // Keep a stable base position so repeated frames do not stack offsets.
        if (!_wasActive)
        {
            _basePos = current;
        }
        else if (_hasApplied && Vector3.Distance(current, _lastApplied) < 0.02f)
        {
            current = _basePos;
        }
        else
        {
            _basePos = current;
        }

        _wasActive = true;

        Vector3 origin = _basePos;
        _restorePos = origin;
        _hasRestore = true;

        Vector3 back = -cam.transform.forward;
        float distance = Mathf.Clamp(Distance, 0.4f, 8f);
        float allowed = distance;

        Transform localTransform = null;
        try { localTransform = localPlayer != null ? localPlayer.transform : null; } catch { }

        try
        {
            var hits = Physics.RaycastAll(origin, back, distance + 0.35f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance < 0.15f) continue;

                if (localTransform != null && hit.collider != null)
                {
                    Transform hitTransform = hit.collider.transform;
                    if (hitTransform == localTransform || hitTransform.IsChildOf(localTransform))
                        continue;
                }

                if (hit.distance < allowed)
                    allowed = Mathf.Max(0.25f, hit.distance - 0.18f);
            }
        }
        catch { }

        cam.transform.position = origin + back * allowed;
        _lastApplied = cam.transform.position;
        _hasApplied = true;
    }

    private static void ApplyRenderers(Component localPlayer)
    {
        if (localPlayer == null) return;

        try
        {
            if (!_renderersCaptured)
                CaptureRenderers(localPlayer);
        }
        catch { }

        // The game may re-disable the local model every frame; enforce the
        // desired state while third person is active.
        for (int i = 0; i < _charRenderers.Count; i++)
        {
            var entry = _charRenderers[i];
            try { if (entry.renderer != null && !entry.renderer.enabled) entry.renderer.enabled = true; } catch { }
        }
        for (int i = 0; i < _armsRenderers.Count; i++)
        {
            var entry = _armsRenderers[i];
            try { if (entry.renderer != null && entry.renderer.enabled) entry.renderer.enabled = false; } catch { }
        }

        // The game disables the local character Animator in first person, which
        // leaves the now-visible model stuck in its bind pose (T-pose). Keep the
        // animator running while third person is active.
        for (int i = 0; i < _charAnimators.Count; i++)
        {
            var entry = _charAnimators[i];
            try { if (entry.animator != null && !entry.animator.enabled) entry.animator.enabled = true; } catch { }
        }
    }

    private static void CaptureRenderers(Component localPlayer)
    {
        _charRenderers.Clear();
        _armsRenderers.Clear();

        IntPtr charPtr = Marshal.ReadIntPtr(localPlayer.Pointer, PC_CHARACTER_BIPED);
        if (charPtr != IntPtr.Zero)
        {
            try
            {
                var comp = new Component(charPtr);
                var go = comp.gameObject;
                if (go != null)
                {
                    _charRoot = go;
                    _charRootActive = go.activeSelf;
                    if (!go.activeSelf) go.SetActive(true);
                }

                var renderers = comp.GetComponentsInChildren<Renderer>(true);
                if (renderers != null)
                {
                    foreach (var r in renderers)
                    {
                        if (r == null) continue;
                        _charRenderers.Add((r, r.enabled));
                        try { r.enabled = true; } catch { }
                    }
                }

                var animators = comp.GetComponentsInChildren<Animator>(true);
                if (animators != null)
                {
                    foreach (var a in animators)
                    {
                        if (a == null) continue;
                        _charAnimators.Add((a, a.enabled));
                        try { if (!a.enabled) a.enabled = true; } catch { }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogDebug($"[ThirdPerson] character renderers failed: {e.Message}");
            }
        }

        IntPtr armsPtr = Marshal.ReadIntPtr(localPlayer.Pointer, PC_ARMS_BIPED);
        if (armsPtr != IntPtr.Zero)
        {
            try
            {
                var comp = new Component(armsPtr);
                var renderers = comp.GetComponentsInChildren<Renderer>(true);
                if (renderers != null)
                {
                    foreach (var r in renderers)
                    {
                        if (r == null) continue;
                        _armsRenderers.Add((r, r.enabled));
                        try { r.enabled = false; } catch { }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogDebug($"[ThirdPerson] arms renderers failed: {e.Message}");
            }
        }

        _renderersCaptured = true;
    }

    private static void RestoreRenderers()
    {
        if (!_renderersCaptured) return;

        for (int i = 0; i < _charRenderers.Count; i++)
        {
            var entry = _charRenderers[i];
            try { if (entry.renderer != null) entry.renderer.enabled = entry.enabled; } catch { }
        }
        for (int i = 0; i < _armsRenderers.Count; i++)
        {
            var entry = _armsRenderers[i];
            try { if (entry.renderer != null) entry.renderer.enabled = entry.enabled; } catch { }
        }
        for (int i = 0; i < _charAnimators.Count; i++)
        {
            var entry = _charAnimators[i];
            try { if (entry.animator != null) entry.animator.enabled = entry.enabled; } catch { }
        }

        try { if (_charRoot != null) _charRoot.SetActive(_charRootActive); } catch { }

        _charRenderers.Clear();
        _armsRenderers.Clear();
        _charAnimators.Clear();
        _charRoot = null;
        _renderersCaptured = false;
    }

    public static void Reset()
    {
        RestoreRenderers();
        _wasActive = false;
        _hasRestore = false;
        _hasApplied = false;
    }
}
