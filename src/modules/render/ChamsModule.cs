using System;
using UnityEngine;

namespace MyDynamicESP;

// Chams paints a colored player silhouette on top of the world. Visible and
// through-wall states use separate team/enemy colors. The silhouette is built
// from simple primitives (head, torso, legs) so it reads like a body instead of
// a plain rectangle and does not depend on the game's shaders.
public static class ChamsModule
{
    public static bool Enabled = false;
    public static bool Visible = true;
    public static bool NonVisible = true;

    public static Color TeamVisible = new Color32(0x3A, 0x9B, 0xFF, 150);
    public static Color EnemyVisible = new Color32(0xFF, 0x50, 0x50, 150);
    public static Color TeamNonVisible = new Color32(0x3A, 0x9B, 0xFF, 70);
    public static Color EnemyNonVisible = new Color32(0xFF, 0x50, 0x50, 70);

    public static void Draw(Texture2D whiteTex, Camera cam, int localTeam)
    {
        if (!Enabled || cam == null || whiteTex == null) return;

        MenuRenderer.EnsureTextures();
        Texture2D circle = MenuRenderer.CircleTexture;

        Transform camTransform = cam.transform;
        var source = EspModule.ToDraw.Count > 0
            ? (System.Collections.Generic.IEnumerable<Tracked>)EspModule.ToDraw
            : EspModule.TrackedDict.Values;

        foreach (var t in source)
        {
            try
            {
                if (t == null || t.Transform == null) continue;
                if (!EspModule.TryGetBox(cam, t, out float left, out float top,
                                         out float width, out float height, out float dist))
                    continue;

                bool visible = IsVisible(camTransform, t);
                if (visible && !Visible) continue;
                if (!visible && !NonVisible) continue;

                bool enemy = localTeam <= 0 || t.Team <= 0 || t.Team != localTeam;
                Color col = visible
                    ? (enemy ? EnemyVisible : TeamVisible)
                    : (enemy ? EnemyNonVisible : TeamNonVisible);

                DrawSilhouette(whiteTex, circle, left, top, width, height, col);
            }
            catch { }
        }

        GUI.color = Color.white;
    }

    private static void DrawSilhouette(Texture2D whiteTex, Texture2D circle,
                                       float left, float top, float width, float height,
                                       Color col)
    {
        Color fill = new Color(col.r, col.g, col.b, col.a * 0.35f);
        Color tint = new Color(col.r, col.g, col.b, Mathf.Clamp01(col.a + 0.25f));

        float cx = left + width * 0.5f;

        // Soft overall glow.
        GUI.color = fill;
        GUI.DrawTexture(new Rect(left, top, width, height), whiteTex);

        // Head.
        float headD = Mathf.Max(4f, width * 0.30f);
        Rect head = new Rect(cx - headD * 0.5f, top + height * 0.02f, headD, headD);
        GUI.color = tint;
        if (circle != null) GUI.DrawTexture(head, circle);
        else GUI.DrawTexture(head, whiteTex);

        // Torso.
        float torsoW = width * 0.62f;
        float torsoTop = top + height * 0.17f;
        float torsoH = height * 0.52f;
        Rect torso = new Rect(cx - torsoW * 0.5f, torsoTop, torsoW, torsoH);
        GUI.color = fill;
        GUI.DrawTexture(torso, whiteTex);

        GUI.color = tint;
        const float edge = 2f;
        GUI.DrawTexture(new Rect(torso.x, torso.y, edge, torso.height), whiteTex);
        GUI.DrawTexture(new Rect(torso.xMax - edge, torso.y, edge, torso.height), whiteTex);
        GUI.DrawTexture(new Rect(torso.x, torso.y, torso.width, edge), whiteTex);

        // Legs.
        float legW = width * 0.22f;
        float legTop = top + height * 0.67f;
        float legH = height * 0.30f;
        GUI.color = fill;
        GUI.DrawTexture(new Rect(cx - legW - width * 0.04f, legTop, legW, legH), whiteTex);
        GUI.DrawTexture(new Rect(cx + width * 0.04f, legTop, legW, legH), whiteTex);

        GUI.color = tint;
        GUI.DrawTexture(new Rect(cx - legW - width * 0.04f, legTop, edge, legH), whiteTex);
        GUI.DrawTexture(new Rect(cx + width * 0.04f, legTop, edge, legH), whiteTex);

        GUI.color = Color.white;
    }

    private static bool IsVisible(Transform cam, Tracked t)
    {
        try
        {
            Vector3 origin = cam.position;
            Vector3 point = t.Transform.position + Vector3.up * (EspModule.HeadOffset * 0.55f);
            Vector3 dir = point - origin;
            float distance = dir.magnitude;
            if (distance < 0.1f) return true;
            dir /= distance;

            var hits = Physics.RaycastAll(origin, dir, distance + 0.15f, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return true;

            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance < 0.15f) continue;
                Transform ht = hit.collider != null ? hit.collider.transform : null;
                if (ht == null) continue;

                if (ht == t.Transform || ht.IsChildOf(t.Transform)) return true;
                if (IsTracked(ht)) continue;
                if (hit.distance > distance - 0.55f) continue;
                return false;
            }
        }
        catch { }
        return true;
    }

    private static bool IsTracked(Transform t)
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
}
