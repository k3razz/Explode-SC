using System;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace MyDynamicESP;

// While the menu is open, pointer/gamepad events are marked as handled so the
// game does not receive clicks or camera movement behind the UI. Keyboard
// events stay untouched so the menu key can still toggle the menu.
public static class InputBlocker
{
    private static bool _installed;
    private static Action<InputEventPtr, InputDevice> _handler;

    public static void Install()
    {
        if (_installed) return;
        try
        {
            _handler = OnEvent;
            InputSystem.onEvent += _handler;
            _installed = true;
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Input] Blocker install failed: {e.Message}");
        }
    }

    public static void Uninstall()
    {
        if (!_installed) return;
        try { InputSystem.onEvent -= _handler; } catch { }
        _handler = null;
        _installed = false;
    }

    private static void OnEvent(InputEventPtr eventPtr, InputDevice device)
    {
        if (!UiState.MenuVisible || device == null) return;
        // Let the user pick mouse buttons while rebinding.
        if (KeybindState.IsCapturing) return;

        try
        {
            if (device is Pointer || device is Gamepad || device is Joystick ||
                device is Touchscreen || device is Pen)
            {
                eventPtr.handled = true;
            }
        }
        catch { }
    }
}
