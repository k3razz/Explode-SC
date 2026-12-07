using UnityEngine;
using System;
using System.Runtime.InteropServices;

namespace MyDynamicESP;

public static class BunnyhopModule
{
    public static bool Enabled = false;
    public static float Multiplier = 2f;

    // StandChillow IL2CPP offsets supplied for the matching game build.
    private const int MovementControllerBbc = 0x88;
    private const int MovementControllerTranslationParameters = 0xA8;
    private const int BbcBhopEnabled = 0x6F;
    private const int ParametersBhopSpeedStep = 0x9C;
    private const int ParametersBhopMaxSpeed = 0xA4;

    private static IntPtr _movementController;
    private static IntPtr _bbc;
    private static IntPtr _parameters;
    private static byte _originalBhopEnabled;
    private static float _originalSpeedStep;
    private static float _originalMaxSpeed;
    private static bool _nativeValuesSaved;

    private static Component _cachedPlayer;
    private static Rigidbody _rb;
    private static Transform _playerTransform;
    private static float _lastHeight = -1f;
    private static bool _wasFalling;

    public static void Update(Component localPlayer)
    {
        if (!Enabled || localPlayer == null)
        {
            RestoreNativeValues();
            ResetMovementTracking();
            return;
        }

        if (_cachedPlayer != localPlayer)
        {
            RestoreNativeValues();
            ResetMovementTracking();
            _cachedPlayer = localPlayer;
            _playerTransform = localPlayer.transform;
            _rb = localPlayer.GetComponent<Rigidbody>();
        }

        if (TryApplyNativeBhop(localPlayer))
            return;

        // Fallback for builds where the native MovementController component
        // cannot be resolved. CharacterController has no writable velocity.
        UpdateRigidbodyFallback();
    }

    private static bool TryApplyNativeBhop(Component localPlayer)
    {
        try
        {
            Component controller = null;
            try { controller = localPlayer.GetComponent("MovementController"); } catch { }
            if (controller == null || controller.Pointer == IntPtr.Zero)
            {
                RestoreNativeValues();
                return false;
            }

            IntPtr controllerPtr = controller.Pointer;
            if (controllerPtr != _movementController)
                RestoreNativeValues();

            IntPtr bbc = Marshal.ReadIntPtr(controllerPtr, MovementControllerBbc);
            IntPtr parameters = Marshal.ReadIntPtr(controllerPtr, MovementControllerTranslationParameters);
            if (bbc == IntPtr.Zero || parameters == IntPtr.Zero)
            {
                RestoreNativeValues();
                return false;
            }

            if (parameters != _parameters || bbc != _bbc)
            {
                RestoreNativeValues();
                _bbc = bbc;
                _parameters = parameters;
                _originalBhopEnabled = Marshal.ReadByte(_bbc, BbcBhopEnabled);
                _originalSpeedStep = ReadFloat(_parameters, ParametersBhopSpeedStep);
                _originalMaxSpeed = ReadFloat(_parameters, ParametersBhopMaxSpeed);
                _nativeValuesSaved = true;
            }

            _movementController = controllerPtr;
            float multiplier = Mathf.Clamp(Multiplier, 2f, 5f);
            Marshal.WriteByte(_bbc, BbcBhopEnabled, 1);
            WriteFloat(_parameters, ParametersBhopSpeedStep, _originalSpeedStep * multiplier);
            WriteFloat(_parameters, ParametersBhopMaxSpeed, _originalMaxSpeed * multiplier);
            return true;
        }
        catch (Exception e)
        {
            RestoreNativeValues();
            Plugin.LogSource?.LogDebug($"[Bunnyhop] Native mode unavailable: {e.Message}");
            return false;
        }
    }

    private static float ReadFloat(IntPtr address, int offset)
    {
        int bits = Marshal.ReadInt32(address, offset);
        return BitConverter.Int32BitsToSingle(bits);
    }

    private static void WriteFloat(IntPtr address, int offset, float value)
    {
        Marshal.WriteInt32(address, offset, BitConverter.SingleToInt32Bits(value));
    }

    private static void RestoreNativeValues()
    {
        try
        {
            if (_nativeValuesSaved)
            {
                if (_bbc != IntPtr.Zero)
                    Marshal.WriteByte(_bbc, BbcBhopEnabled, _originalBhopEnabled);
                if (_parameters != IntPtr.Zero)
                {
                    WriteFloat(_parameters, ParametersBhopSpeedStep, _originalSpeedStep);
                    WriteFloat(_parameters, ParametersBhopMaxSpeed, _originalMaxSpeed);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogDebug($"[Bunnyhop] Restore skipped: {e.Message}");
        }
        finally
        {
            _movementController = IntPtr.Zero;
            _bbc = IntPtr.Zero;
            _parameters = IntPtr.Zero;
            _nativeValuesSaved = false;
        }
    }

    private static void UpdateRigidbodyFallback()
    {
        if (_playerTransform == null || _rb == null)
            return;

        var kb = UnityEngine.InputSystem.Keyboard.current;
        if (kb == null || !kb.spaceKey.isPressed)
        {
            _wasFalling = false;
            _lastHeight = _playerTransform.position.y;
            return;
        }

        float currentHeight = _playerTransform.position.y;
        if (_lastHeight >= 0f && currentHeight < _lastHeight)
            _wasFalling = true;

        if (_wasFalling && currentHeight > _lastHeight)
        {
            Vector3 velocity = _rb.velocity;
            float multiplier = Mathf.Clamp(Multiplier, 2f, 5f);
            _rb.velocity = new Vector3(velocity.x * multiplier, velocity.y, velocity.z * multiplier);
            _wasFalling = false;
        }

        _lastHeight = currentHeight;
    }

    private static void ResetMovementTracking()
    {
        _cachedPlayer = null;
        _playerTransform = null;
        _rb = null;
        _lastHeight = -1f;
        _wasFalling = false;
    }

    public static void Clear()
    {
        RestoreNativeValues();
        ResetMovementTracking();
    }
}
