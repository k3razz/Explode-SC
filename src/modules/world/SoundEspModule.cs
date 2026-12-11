using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MyDynamicESP;

// Sound ESP: draws a fading ring at the world position of every 3D sound the
// game plays (footsteps, shots, impacts, reloads...). The hook is on
// SoundManager.mge(hiy, Vector3), which receives the position of the sound, so
// it works for the local player and for every other player alike.
public static class SoundEspModule
{
    public static bool Enabled = false;
    public static Color Color = new Color32(0x2E, 0x7D, 0xFF, 220);
    public static float Range = 120f;
    public static float Duration = 1.6f;

    private struct Mark
    {
        public Vector3 Position;
        public float Time;
    }

    private static readonly List<Mark> _marks = new List<Mark>();

    private static Harmony _harmony;
    private static bool _patched;
    private static bool _patchFailed;
    private static float _nextTry;
    private static int _logged;

    public static void Initialize()
    {
        EnsurePatched();
    }

    public static void Update()
    {
        if (!_patched && !_patchFailed)
        {
            if (Time.unscaledTime >= _nextTry) EnsurePatched();
        }

        if (_marks.Count == 0) return;

        float now = Time.unscaledTime;
        _marks.RemoveAll(m => now - m.Time > Duration);
    }

    public static void Dispose()
    {
        try { _harmony?.UnpatchSelf(); } catch { }
        _harmony = null;
        _patched = false;
        _patchFailed = false;
        _nextTry = 0f;
        _marks.Clear();
    }

    private static void EnsurePatched()
    {
        if (_patched || _patchFailed) return;
        _nextTry = Time.unscaledTime + 3f;

        try
        {
            Type sound = FindTypeByName("SoundManager");
            if (sound == null) return;

            MethodInfo target = null;
            foreach (var m in sound.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (m.Name != "mge") continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[1].ParameterType == typeof(Vector3))
                {
                    target = m;
                    break;
                }
            }

            if (target == null)
            {
                _patchFailed = true;
                Plugin.LogSource?.LogInfo("[SoundESP] SoundManager.mge(Vector3) not found");
                return;
            }

            _harmony = new Harmony("com.you.dynamicesp.soundesp");
            MethodInfo postfix = typeof(SoundEspModule).GetMethod(
                nameof(OnSoundPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            _harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            _patched = true;
            Plugin.LogSource?.LogInfo("[SoundESP] sound hook installed");
        }
        catch (Exception e)
        {
            _patchFailed = true;
            Plugin.LogSource?.LogError($"[SoundESP] hook failed: {e.Message}");
        }
    }

    private static void OnSoundPostfix(object[] __args)
    {
        if (!Enabled || __args == null || __args.Length < 2) return;

        Vector3 position;
        try
        {
            if (__args[1] is Vector3 v) position = v;
            else return;
        }
        catch { return; }

        if (position.sqrMagnitude < 0.04f) return;

        Camera cam;
        try { cam = Camera.main; } catch { return; }
        if (cam == null) return;

        float dist = Vector3.Distance(cam.transform.position, position);
        if (dist > Range) return;

        float now = Time.unscaledTime;
        if (_marks.Count > 128) _marks.RemoveAt(0);

        // Collapse identical sounds emitted by several emitters in one frame.
        for (int i = _marks.Count - 1; i >= 0; i--)
        {
            var last = _marks[i];
            if (now - last.Time > 0.06f) break;
            if (Vector3.Distance(last.Position, position) < 0.5f) return;
        }

        _marks.Add(new Mark { Position = position, Time = now });
        if (_logged < 1)
        {
            _logged++;
            Plugin.LogSource?.LogInfo($"[SoundESP] tracking sounds, first at {position} ({dist:F0}m)");
        }
    }

    public static void Draw(Camera cam)
    {
        if (!Enabled || cam == null || _marks.Count == 0) return;
        if (Event.current == null || Event.current.type != EventType.Repaint) return;

        MenuRenderer.EnsureTextures();
        Texture2D ring = MenuRenderer.RingTexture;
        Texture2D circle = MenuRenderer.CircleTexture;
        if (ring == null || circle == null) return;

        float now = Time.unscaledTime;
        for (int i = _marks.Count - 1; i >= 0; i--)
        {
            var mark = _marks[i];
            float age = now - mark.Time;
            if (age < 0f || age > Duration) continue;

            Vector3 sp;
            try { sp = cam.WorldToScreenPoint(mark.Position); } catch { continue; }
            if (sp.z <= 0f) continue;

            float t = age / Duration;
            float alpha = 1f - t;
            float dist = Vector3.Distance(cam.transform.position, mark.Position);

            float size = Mathf.Lerp(52f, 20f, Mathf.Clamp01(dist / Mathf.Max(1f, Range)));
            size *= 1f + t * 1.3f;
            float x = sp.x - size * 0.5f;
            float y = Screen.height - sp.y - size * 0.5f;

            Rect r = new Rect(x, y, size, size);
            GUI.color = new Color(Color.r, Color.g, Color.b, alpha * 0.22f);
            GUI.DrawTexture(r, circle);
            GUI.color = new Color(Color.r, Color.g, Color.b, alpha);
            GUI.DrawTexture(r, ring);
        }

        GUI.color = UnityEngine.Color.white;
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
                    if (t != null && t.Name == shortName) return t;
            }
            catch { }
        }
        return null;
    }
}
