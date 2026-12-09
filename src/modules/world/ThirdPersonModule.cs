using UnityEngine;

namespace MyDynamicESP;

// Moves the first-person camera backwards to produce a third-person view.
// The offset is clamped against world geometry while ignoring the local player.
public static class ThirdPersonModule
{
    public static bool Enabled = false;
    public static float Distance = 2.5f;

    private static Vector3 _restorePos;
    private static bool _hasRestore;
    private static bool _wasActive;
    private static Vector3 _basePos;
    private static Vector3 _lastApplied;
    private static bool _hasApplied;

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
            _wasActive = false;
            _hasApplied = false;
            return;
        }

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

    public static void Reset()
    {
        _wasActive = false;
        _hasRestore = false;
        _hasApplied = false;
    }
}
