using UnityEngine;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes;

namespace MyDynamicESP;

public partial class EspBehaviour : MonoBehaviour
{
    public static EspBehaviour Instance { get; private set; }

    private Camera _cam;
    private Texture2D _whiteTex;
    private float _scanTimer;
    private const float ScanInterval = 1.0f;
    private float _watchdogTimer;
    private const float WatchdogInterval = 3.0f;
    private int _watchdogTicks;

    private static Il2CppSystem.Type _botType;
    private static Il2CppSystem.Type _playerType;
    private static bool _resolved;
    private static MemberInfo _playerTeamMember;
    private static Il2CppSystem.Type _playerManagerType;
    private int _localTeam = -1;
    private float _teamCheckTimer;
    private const float TeamCheckInterval = 0.25f;
    private string _lastMapName = "";

    private Component _cachedPm;
    private float _pmRetryTimer;
    private const float PmRetryInterval = 2.0f;

    private Transform _mainCameraHolder;
    private float _holderCheckTimer;
    private const float HolderCheckInterval = 2.0f;

    private const int OFF_PM_CFOG = 0x40;
    private const int OFF_BOT_TEAM = 0x24;
    private const int OFF_PC_CFMP = 0x159;
    private const int OFF_PC_MAINCAMHOLDER = 0x20;

    private readonly Dictionary<string, float> _lastLogTime = new();
    private const float LogCooldown = 1.5f;

    private void LogThrottled(string key, string message, bool isError = false)
    {
        float now = Time.time;
        if (_lastLogTime.TryGetValue(key, out float last) && now - last < LogCooldown) return;
        _lastLogTime[key] = now;
        if (isError) { Debug.LogError(message); Plugin.LogSource?.LogError(message); }
        else { Debug.Log(message); Plugin.LogSource?.LogInfo(message); }
    }

    void Awake()
    {
        try
        {
            Instance = this;
            Debug.Log("[ESP] ===== Awake() =====");
            _whiteTex = new Texture2D(1, 1);
            _whiteTex.SetPixel(0, 0, Color.white);
            _whiteTex.Apply();
            MenuRenderer.EnsureTextures();

            enabled = true;
            gameObject.SetActive(true);

            EspModule.BoxesEnabled = Plugin.CfgEspBoxes.Value;
            EspModule.NamesEnabled = Plugin.CfgEspNames.Value;
            EspModule.DistanceEnabled = Plugin.CfgEspDistance.Value;

            AimbotModule.Enabled = Plugin.CfgAimbotEnabled.Value;
            AimbotModule.Fov = Plugin.CfgAimbotFov.Value;
            AimbotModule.DrawFovCircle = Plugin.CfgAimbotDrawFov.Value;
            AimbotModule.Sensitivity = Plugin.CfgAimbotSensitivity.Value;
            AimbotModule.AimOnTeammates = Plugin.CfgAimbotAimOnTeammates.Value;
            if (Enum.TryParse(Plugin.CfgAimbotBone.Value, out AimBone bone)) AimbotModule.Bone = bone;
            else AimbotModule.Bone = AimBone.Neck;

            KeybindState.Aimbot.ToggleMode = Plugin.CfgAimbotToggleMode.Value;
            if (Enum.TryParse(Plugin.CfgAimbotKey.Value, out KeyCode kc)) KeybindState.Aimbot.Key = kc;
            else KeybindState.Aimbot.Key = KeyCode.Mouse0;

            WatermarkModule.Enabled = Plugin.CfgWatermarkEnabled.Value;
            WatermarkModule.Position = new Vector2(Plugin.CfgWatermarkX.Value, Plugin.CfgWatermarkY.Value);

            BindListState.Enabled = Plugin.CfgShowBindList.Value;
            BindListState.Position = new Vector2(Plugin.CfgBindListX.Value, Plugin.CfgBindListY.Value);
            BombStatusRenderer.Enabled = Plugin.CfgShowBombStatus.Value;
            BombStatusRenderer.Position = new Vector2(Plugin.CfgBombStatusX.Value, Plugin.CfgBombStatusY.Value);

            UiState.MenuScale = Mathf.Clamp(Plugin.CfgMenuScale.Value, MenuRenderer.MinScale, MenuRenderer.MaxScale);
            UiState.HudWatermark = Plugin.CfgHudWatermark.Value;

            BunnyhopModule.Enabled = Plugin.CfgBunnyhopEnabled.Value;
            BunnyhopModule.Multiplier = Plugin.CfgBunnyhopMultiplier.Value;

            AntiAimModule.Enabled = Plugin.CfgAntiAimEnabled.Value;
            if (Enum.TryParse(Plugin.CfgAntiAimPitch.Value, out AntiAimPitch ap)) AntiAimModule.Pitch = ap;
            if (Enum.TryParse(Plugin.CfgAntiAimYaw.Value, out AntiAimYaw ay)) AntiAimModule.Yaw = ay;

            ThirdPersonModule.Enabled = Plugin.CfgThirdPersonEnabled.Value;
            ThirdPersonModule.Distance = Plugin.CfgThirdPersonDistance.Value;
            if (Enum.TryParse(Plugin.CfgThirdPersonKey.Value, out KeyCode tpKey)) KeybindState.ThirdPerson.Key = tpKey;
            KeybindState.ThirdPerson.ToggleMode = Plugin.CfgThirdPersonToggleMode.Value;

            RageBotModule.Enabled = Plugin.CfgRageBotEnabled.Value;
            RageBotModule.SilentAim = Plugin.CfgRageBotSilentAim.Value;
            RageBotModule.AutoShoot = Plugin.CfgRageBotAutoShoot.Value;
            RageBotModule.AutoWall = Plugin.CfgRageBotAutoWall.Value;
            RageBotModule.Fov = Plugin.CfgRageBotFov.Value;
            if (Enum.TryParse(Plugin.CfgRageBotKey.Value, out KeyCode rbKey)) KeybindState.RageBot.Key = rbKey;
            KeybindState.RageBot.ToggleMode = Plugin.CfgRageBotToggleMode.Value;

            WeaponCheats.Initialize(Plugin.CfgWeaponNoSpread.Value);

            HitNotifyModule.Initialize();

            if (!KeybindState.IntroPlayed)
            {
                KeybindState.IntroPlayed = true;
                KeybindState.IntroActive = true;
                KeybindState.IntroDone = false;
                KeybindState.IntroAnimTime = 0f;
                KeybindState.MenuOpen = false;
                UiState.MenuVisible = false;
                Plugin.LogSource?.LogInfo("[ESP] Intro animation started");
            }

            Debug.Log("[ESP] ===== Awake() done =====");
        }
        catch (Exception e) { Plugin.LogSource?.LogError($"[ESP] Awake EX: {e}"); }
    }

    void Start()
    {
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;
    }

    void OnDestroy()
    {
        try { if (_whiteTex != null) Destroy(_whiteTex); } catch { }
        BunnyhopModule.Clear();
        WeaponCheats.Clear();
        AntiAimModule.Reset();
        ThirdPersonModule.Reset();
        RageBotModule.Reset();
        HitNotifyModule.Dispose();
        if (Instance == this) Instance = null;
    }

    void Update()
    {
        try
        {
            if (_cam == null) _cam = Camera.main;

            WatermarkModule.Update();
            BombEspModule.Update();

            if (KeybindState.IntroActive && !KeybindState.IntroDone)
            {
                KeybindState.IntroAnimTime += Time.deltaTime;
                if (KeybindState.IntroAnimTime >= MenuRenderer.IntroDuration)
                {
                    KeybindState.IntroActive = false;
                    KeybindState.IntroDone = true;
                    KeybindState.MenuOpen = true;
                    UiState.MenuVisible = true;
                    Plugin.LogSource?.LogInfo("[ESP] Intro finished, menu opened");
                }
            }

            if (UiState.MenuVisible)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }

            if (UiState.MenuPosition.x < 0 || UiState.MenuPosition.y < 0)
                UiState.MenuPosition = new Vector2(
                    (Screen.width - Screen.width * UiState.MenuScale) / 2f,
                    (Screen.height - Screen.height * UiState.MenuScale) / 2f);

            try
            {
                string currentScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                if (currentScene != _lastMapName)
                {
                    _lastMapName = currentScene;
                    _localTeam = -1;
                    _cachedPm = null;
                    WeaponCheats.OnSceneChanged();
                    AntiAimModule.Reset();
                    ThirdPersonModule.Reset();
                    RageBotModule.Reset();
                    HitNotifyModule.Reset();
                    Plugin.LogSource?.LogInfo($"[ESP] Scene changed to '{currentScene}', localTeam reset.");
                }
            }
            catch { }

            _teamCheckTimer += Time.deltaTime;
            if (_teamCheckTimer >= TeamCheckInterval)
            {
                _teamCheckTimer = 0f;
                _cachedPm = null;
                UpdateLocalTeam();
            }

            _holderCheckTimer += Time.deltaTime;
            if (_holderCheckTimer >= HolderCheckInterval)
            {
                _holderCheckTimer = 0f;
                if (_mainCameraHolder == null || AimShared.MainCameraHolder == null) FindMainCameraHolder();
            }

            _watchdogTimer += Time.deltaTime;
            if (_watchdogTimer >= WatchdogInterval) { _watchdogTimer = 0f; RunWatchdog(); }

            _scanTimer += Time.deltaTime;
            if (_scanTimer >= ScanInterval) { _scanTimer = 0f; DoScan(); }

            EspModule.ToDraw.Clear();
            foreach (var t in EspModule.TrackedDict.Values)
            {
                if (t.Transform == null) continue;
                var go = t.Transform.gameObject;
                if (go == null || !go.activeInHierarchy) continue;

                if (TeamFilter.OnlyEnemies && _localTeam > 0 && t.Team == _localTeam) continue;
                if (!EspModule.IsTeamVisible(t.Team)) continue;
                EspModule.ToDraw.Add(t);
            }
        }
        catch (Exception e) { LogThrottled("update_ex", $"[ESP] Update EX: {e}", true); _scanTimer = 0f; }
    }

    void LateUpdate()
    {
        try
        {
            // Aimbot
            if (AimbotModule.Enabled)
            {
                if (_cam == null) _cam = Camera.main;
                if (_cam != null)
                {
                    AimbotModule.Update(_cam, _localTeam, EspModule.TrackedDict);

                    if (KeybindState.Aimbot.Active && AimbotModule.HasTarget)
                    {
                        var cur = AimbotModule.CurrentTarget;
                        if (!AimbotModule.AimOnTeammates && cur != null && _localTeam > 0 && cur.Team > 0 && cur.Team == _localTeam)
                        {
                            // skip
                        }
                        else
                        {
                            float angleX = AimbotModule.TargetAngleX;
                            float angleY = AimbotModule.TargetAngleY;
                            float sens = Mathf.Clamp(AimbotModule.Sensitivity, 0.01f, 3f);
                            float px = angleX * sens;
                            float py = angleY * sens;

                            const float MaxStep = 150f;
                            if (px > MaxStep) px = MaxStep;
                            if (px < -MaxStep) px = -MaxStep;
                            if (py > MaxStep) py = MaxStep;
                            if (py < -MaxStep) py = -MaxStep;

                            int dx = Mathf.RoundToInt(px);
                            int dy = Mathf.RoundToInt(py);

                            if (dx == 0 && Mathf.Abs(px) > 0.01f) dx = px > 0 ? 1 : -1;
                            if (dy == 0 && Mathf.Abs(py) > 0.01f) dy = py > 0 ? 1 : -1;

                            if (dx != 0 || dy != 0) MouseEmulator.Move(dx, dy);
                        }
                    }
                }
            }

            // Bunnyhop is updated even while disabled so native values can be restored.
            var pm = FindPlayerManager();
            var localPlayer = pm != null ? ReadLocalPlayerFromPm(pm) : null;
            BunnyhopModule.Update(localPlayer);
            WeaponCheats.Update(localPlayer);

            AntiAimModule.Update(localPlayer);
            ThirdPersonModule.Update(localPlayer);

            if (_cam == null) _cam = Camera.main;
            if (_cam != null)
                RageBotModule.Update(_cam, _localTeam, EspModule.TrackedDict, localPlayer);
            else
                RageBotModule.Reset();
        }
        catch (Exception e) { LogThrottled("aim_ex", $"[ESP] LateUpdate EX: {e.Message}", true); }
    }

    [HideFromIl2Cpp]
    void FindMainCameraHolder()
    {
        try
        {
            var pm = FindPlayerManager();
            if (pm == null) return;

            var localPlayer = ReadLocalPlayerFromPm(pm);
            if (localPlayer == null) return;

            AimShared.LocalPlayer = localPlayer;

            IntPtr ptr = Marshal.ReadIntPtr(localPlayer.Pointer, OFF_PC_MAINCAMHOLDER);
            if (ptr == IntPtr.Zero)
            {
                Plugin.LogSource?.LogInfo("[ESP] _mainCameraHolder = null");
                return;
            }

            var tr = new Transform(ptr);
            if (tr != null && tr.Pointer != IntPtr.Zero)
            {
                _mainCameraHolder = tr;
                AimShared.MainCameraHolder = tr;
                Plugin.LogSource?.LogInfo($"[ESP] _mainCameraHolder found: {tr.name} (parent={tr.parent?.name})");
            }
        }
        catch (Exception e)
        {
            Plugin.LogSource?.LogError($"[ESP] FindMainCameraHolder EX: {e.Message}");
        }
    }

    void OnGUI()
    {
        try
        {
            if (_whiteTex == null) { _whiteTex = new Texture2D(1, 1); _whiteTex.SetPixel(0, 0, Color.white); _whiteTex.Apply(); }
            if (_cam == null) return;

            var e = Event.current;
            bool isRepaint = e == null || e.type == EventType.Repaint;
            bool isMouse = e != null && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag || e.type == EventType.MouseUp);

            if (isRepaint)
            {
                if (EspModule.BoxesEnabled && !UiState.MenuVisible)
                {
                    foreach (var t in EspModule.ToDraw)
                    {
                        try
                        {
                            if (t.Transform == null) continue;
                            Vector3 hw = t.Transform.position + Vector3.up * EspModule.HeadOffset;
                            Vector3 fw = t.Transform.position - Vector3.up * EspModule.FootOffset;
                            Vector3 sh = _cam.WorldToScreenPoint(hw);
                            Vector3 sf = _cam.WorldToScreenPoint(fw);
                            if (sh.z < 0 || sf.z < 0) continue;

                            float x = sh.x;
                            float top = Screen.height - sh.y;
                            float bottom = Screen.height - sf.y;
                            float height = Mathf.Abs(bottom - top);
                            float width = height * EspModule.BoxWidthRatio;
                            if (width < 4f) width = 4f;
                            if (height < 8f) height = 8f;
                            float left = x - width / 2f;

                            Color fill = t.Team == 1 ? new Color(1f, 0f, 0f, 0.12f) : new Color(0f, 0.5f, 1f, 0.12f);
                            Color outl = t.Team == 1 ? Color.red : Color.cyan;

                            GUI.color = fill;
                            GUI.DrawTexture(new Rect(left, top, width, height), _whiteTex);
                            GUI.color = outl;
                            float th = 2f;
                            GUI.DrawTexture(new Rect(left, top, width, th), _whiteTex);
                            GUI.DrawTexture(new Rect(left, top + height - th, width, th), _whiteTex);
                            GUI.DrawTexture(new Rect(left, top, th, height), _whiteTex);
                            GUI.DrawTexture(new Rect(left + width - th, top, th, height), _whiteTex);
                            GUI.color = Color.white;
                        }
                        catch { }
                    }
                }

                if (EspModule.NamesEnabled && !UiState.MenuVisible)
                {
                    foreach (var t in EspModule.ToDraw)
                    {
                        try
                        {
                            if (t.Transform == null) continue;
                            Vector3 hw = t.Transform.position + Vector3.up * EspModule.HeadOffset;
                            Vector3 sh = _cam.WorldToScreenPoint(hw);
                            if (sh.z < 0) continue;
                            float x = sh.x;
                            float top = Screen.height - sh.y;
                            float dist = Vector3.Distance(_cam.transform.position, t.Transform.position);
                            if (dist > EspModule.NameMaxDist) continue;

                            string lbl = t.Name + (EspModule.DistanceEnabled ? $" [{dist:F0}m]" : "");
                            Vector2 size = GUI.skin.label.CalcSize(new GUIContent(lbl));
                            float lw = size.x + 10f;
                            float ll = x - lw / 2f;

                            GUI.color = new Color(0f, 0f, 0f, 0.65f);
                            GUI.DrawTexture(new Rect(ll - 2f, top - 22f, lw + 4f, 20f), _whiteTex);
                            GUI.color = Color.white;
                            GUI.Label(new Rect(ll, top - 21f, lw, 18f), lbl);
                        }
                        catch { }
                    }
                }

                MenuRenderer.DrawFovCircle();
                Watermark.DrawBackground(_whiteTex);
                Watermark.DrawText();
                BindListRenderer.Draw();
                BombStatusRenderer.Draw();
                HitNotification.Draw(_whiteTex);
            }

            if (isMouse)
            {
                Watermark.HandleDrag();
                BindListRenderer.HandleDrag();
                BombStatusRenderer.HandleDrag();
            }

            if (KeybindState.IntroActive && !KeybindState.IntroDone)
            {
                if (isRepaint) MenuRenderer.DrawIntroAnimation(_whiteTex, KeybindState.IntroAnimTime);
                return;
            }

            if (UiState.MenuVisible)
                MenuRenderer.DrawMenu(_whiteTex);
        }
        catch { }
        finally { GUI.color = Color.white; }
    }

    void RunWatchdog()
    {
        _watchdogTicks++;
        try
        {
            if (_botType == null && _playerType == null) { _resolved = false; ResolveTypes(); }
            if (_watchdogTicks % 6 == 0)
            {
                UpdateLocalTeam();
                string holderInfo = _mainCameraHolder == null ? "null" : _mainCameraHolder.name;
                Plugin.LogSource?.LogInfo($"[ESP] Watchdog #{_watchdogTicks}: tracked={EspModule.TrackedDict.Count}, localTeam={_localTeam}, aimlock={AimbotModule.Enabled}, active={KeybindState.Aimbot.Active}, hasTarget={AimbotModule.HasTarget}, holder={holderInfo}");
            }
        }
        catch (Exception e) { Plugin.LogSource?.LogError($"[ESP] Watchdog EX: {e}"); }
    }
}
