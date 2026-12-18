using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Ultimate2CStudio.Models;

namespace Ultimate2CStudio.Services;

public sealed class MappingEngine : IDisposable
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private readonly ProfileStore _store;
    private readonly Dictionary<ControllerInput, bool> _prevPressed = new();
    private readonly Dictionary<ControllerInput, bool> _toggledActive = new();
    private readonly Dictionary<ControllerInput, long> _lastTurboTicks = new();
    private readonly Dictionary<ControllerInput, bool> _turboPhaseDown = new();
    private readonly HashSet<int> _heldWasdKeys = new();
    private readonly HashSet<int> _heldMappedKeys = new();
    private readonly HashSet<string> _heldMouseButtons = new();
    private readonly Dictionary<string, CancellationTokenSource> _runningMacros = new();
    private double _mouseAccumX, _mouseAccumY, _scrollAccumY;
    private long _lastAutoSwitchCheck;
    private bool _panicKeyPrev;

    public bool Enabled { get; set; }
    public event Action<string>? EngineStatusChanged;
    public event Action<Profile>? ProfileAutoSwitched;

    private static readonly ControllerInput[] AllInputs = Enum.GetValues<ControllerInput>();

    public MappingEngine(ProfileStore store)
    {
        _store = store;
    }

    public void ProcessSnapshot(ControllerSnapshot snap)
    {
        // Panic kill switch (e.g., F12)
        int panicVk = _store.Settings.PanicStopVirtualKey;
        if (panicVk > 0)
        {
            bool panicDown = (InputInjectionService.GetAsyncKeyState(panicVk) & 0x8000) != 0;
            if (panicDown && !_panicKeyPrev && Enabled)
            {
                Enabled = false;
                ReleaseAll();
                EngineStatusChanged?.Invoke("Mapping Engine stopped via panic hotkey (F12).");
            }
            _panicKeyPrev = panicDown;
        }

        if (!Enabled || !snap.Connected)
        {
            if (_heldWasdKeys.Count > 0) ReleaseAll();
            return;
        }

        long now = Stopwatch.GetTimestamp();

        // Check active window auto-profile switch every 750ms
        if (_store.Settings.AutoSwitchProfiles && (now - _lastAutoSwitchCheck) > Stopwatch.Frequency * 0.75)
        {
            _lastAutoSwitchCheck = now;
            CheckAutoSwitchProfile();
        }

        var profile = _store.GetActiveProfile();

        // 1. Handle digital / mapped buttons
        foreach (var input in AllInputs)
        {
            if (!profile.Mappings.TryGetValue(input, out var action) || action.Kind == ActionKind.None)
            {
                _prevPressed[input] = snap.IsPressed(input);
                continue;
            }

            bool isDown = snap.IsPressed(input);
            bool wasDown = _prevPressed.GetValueOrDefault(input);
            _prevPressed[input] = isDown;

            switch (action.Behavior)
            {
                case TriggerBehavior.Hold:
                    if (isDown && !wasDown) FireAction(action, profile, true);
                    else if (!isDown && wasDown) FireAction(action, profile, false);
                    break;

                case TriggerBehavior.Toggle:
                    if (isDown && !wasDown)
                    {
                        bool nextState = !_toggledActive.GetValueOrDefault(input);
                        _toggledActive[input] = nextState;
                        FireAction(action, profile, nextState);
                    }
                    break;

                case TriggerBehavior.Turbo:
                    if (isDown)
                    {
                        double halfPeriodSec = 1.0 / (Math.Clamp(action.TurboRateHz, 2, 30) * 2.0);
                        long last = _lastTurboTicks.GetValueOrDefault(input);
                        if ((now - last) / (double)Stopwatch.Frequency >= halfPeriodSec)
                        {
                            _lastTurboTicks[input] = now;
                            bool phase = !_turboPhaseDown.GetValueOrDefault(input);
                            _turboPhaseDown[input] = phase;
                            FireAction(action, profile, phase);
                        }
                    }
                    else if (wasDown && _turboPhaseDown.GetValueOrDefault(input))
                    {
                        _turboPhaseDown[input] = false;
                        FireAction(action, profile, false);
                    }
                    break;
            }
        }

        // 2. Handle stick modes (WASD, Arrows, Mouse Cursor, Mouse Scroll)
        HandleStickMode(snap.LeftX, snap.LeftY, profile.LeftStick, true);
        HandleStickMode(snap.RightX, snap.RightY, profile.RightStick, false);
    }

    private void HandleStickMode(double rawX, double rawY, StickConfig cfg, bool isLeft)
    {
        if (cfg.Mode == StickMode.PassThrough) return;

        var (x, y) = CurveMath.ApplyStickConfig(rawX, rawY, cfg);

        switch (cfg.Mode)
        {
            case StickMode.Wasd:
                UpdateDirectionalKey(0x57, y > 0.35);  // W
                UpdateDirectionalKey(0x53, y < -0.35); // S
                UpdateDirectionalKey(0x41, x < -0.35); // A
                UpdateDirectionalKey(0x44, x > 0.35);  // D
                break;

            case StickMode.ArrowKeys:
                UpdateDirectionalKey(0x26, y > 0.35);  // Up
                UpdateDirectionalKey(0x28, y < -0.35); // Down
                UpdateDirectionalKey(0x25, x < -0.35); // Left
                UpdateDirectionalKey(0x27, x > 0.35);  // Right
                break;

            case StickMode.MouseCursor:
                if (x != 0 || y != 0)
                {
                    double scale = cfg.Sensitivity * (60.0 / Math.Max(60, _store.Settings.TargetPollingHz));
                    _mouseAccumX += x * scale;
                    _mouseAccumY += -y * scale; // invert Y for screen coordinates
                    int dx = (int)_mouseAccumX;
                    int dy = (int)_mouseAccumY;
                    if (dx != 0 || dy != 0)
                    {
                        _mouseAccumX -= dx;
                        _mouseAccumY -= dy;
                        InputInjectionService.MouseMove(dx, dy);
                    }
                }
                break;

            case StickMode.MouseScroll:
                if (Math.Abs(y) > 0.01)
                {
                    double scale = cfg.Sensitivity * (12.0 / Math.Max(60, _store.Settings.TargetPollingHz));
                    _scrollAccumY += y * scale;
                    int delta = (int)_scrollAccumY;
                    if (Math.Abs(delta) >= 12)
                    {
                        _scrollAccumY -= delta;
                        InputInjectionService.MouseWheel(delta);
                    }
                }
                break;
        }
    }

    private void UpdateDirectionalKey(int vk, bool down)
    {
        bool wasDown = _heldWasdKeys.Contains(vk);
        if (down && !wasDown)
        {
            _heldWasdKeys.Add(vk);
            InputInjectionService.KeyDown(vk);
        }
        else if (!down && wasDown)
        {
            _heldWasdKeys.Remove(vk);
            InputInjectionService.KeyUp(vk);
        }
    }

    private void FireAction(MappingAction action, Profile profile, bool down)
    {
        switch (action.Kind)
        {
            case ActionKind.Key:
            case ActionKind.MediaKey:
                if (int.TryParse(action.Value, out int vk))
                {
                    if (down)
                    {
                        foreach (int mod in action.Modifiers)
                        {
                            _heldMappedKeys.Add(mod);
                            InputInjectionService.KeyDown(mod);
                        }
                        _heldMappedKeys.Add(vk);
                        InputInjectionService.KeyDown(vk);
                    }
                    else
                    {
                        InputInjectionService.KeyUp(vk);
                        _heldMappedKeys.Remove(vk);
                        foreach (int mod in action.Modifiers)
                        {
                            InputInjectionService.KeyUp(mod);
                            _heldMappedKeys.Remove(mod);
                        }
                    }
                }
                break;

            case ActionKind.MouseButton:
                InputInjectionService.MouseButton(action.Value, down);
                if (down) _heldMouseButtons.Add(action.Value);
                else _heldMouseButtons.Remove(action.Value);
                break;

            case ActionKind.MouseWheel:
                if (down)
                    InputInjectionService.MouseWheel(action.Value == "Down" ? -120 : 120);
                break;

            case ActionKind.Macro:
                if (down)
                {
                    var macro = profile.Macros.FirstOrDefault(m => m.Id == action.Value);
                    if (macro != null)
                    {
                        if (_runningMacros.TryGetValue(macro.Id, out var existing))
                        {
                            existing.Cancel();
                            existing.Dispose();
                        }
                        var cts = new CancellationTokenSource();
                        _runningMacros[macro.Id] = cts;
                        RunMacroAsync(macro, cts.Token);
                    }
                }
                else if (_runningMacros.TryGetValue(action.Value, out var cts))
                {
                    cts.Cancel();
                    cts.Dispose();
                    _runningMacros.Remove(action.Value);
                }
                break;
        }
    }

    public static void RunMacroAsync(MacroDefinition macro)
    {
        Task.Run(() => RunMacroStepsAsync(macro, CancellationToken.None));
    }

    private void RunMacroAsync(MacroDefinition macro, CancellationToken token)
    {
        Task.Run(() => RunMacroStepsAsync(macro, token));
    }

    private static async Task RunMacroStepsAsync(MacroDefinition macro, CancellationToken token)
    {
        do
        {
            foreach (var step in macro.Steps.ToList())
            {
                if (token.IsCancellationRequested) return;
                if (step.Kind == ActionKind.Key || step.Kind == ActionKind.MediaKey)
                {
                    if (int.TryParse(step.Value, out int vk))
                        InputInjectionService.SendKey(vk, !step.IsKeyDown);
                }
                else if (step.Kind == ActionKind.MouseButton)
                {
                    InputInjectionService.MouseButton(step.Value, step.IsKeyDown);
                }
                if (step.DelayMs > 0)
                {
                    try { await Task.Delay(step.DelayMs, token); }
                    catch (TaskCanceledException) { return; }
                }
            }
        } while (macro.LoopWhileHeld && token.CanBeCanceled && !token.IsCancellationRequested);
    }

    private void CheckAutoSwitchProfile()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName + ".exe";
            var match = _store.Profiles.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.AutoSwitchProcess) &&
                (p.AutoSwitchProcess.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                 p.AutoSwitchProcess.Equals(proc.ProcessName, StringComparison.OrdinalIgnoreCase)));
            if (match != null && match.Id != _store.Settings.ActiveProfileId)
            {
                _store.Settings.ActiveProfileId = match.Id;
                ReleaseAll();
                ProfileAutoSwitched?.Invoke(match);
            }
        }
        catch { }
    }

    public void ReleaseAll()
    {
        foreach (int vk in _heldWasdKeys.ToList())
            InputInjectionService.KeyUp(vk);
        _heldWasdKeys.Clear();

        foreach (int vk in _heldMappedKeys.ToList())
            InputInjectionService.KeyUp(vk);
        _heldMappedKeys.Clear();

        foreach (string button in _heldMouseButtons.ToList())
            InputInjectionService.MouseButton(button, false);
        _heldMouseButtons.Clear();

        foreach (var cts in _runningMacros.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }
        _runningMacros.Clear();

        var profile = _store.GetActiveProfile();
        foreach (var pair in _toggledActive.Where(p => p.Value).ToList())
        {
            if (profile.Mappings.TryGetValue(pair.Key, out var action))
                FireAction(action, profile, false);
        }
        _toggledActive.Clear();
        _turboPhaseDown.Clear();
    }

    public void Dispose()
    {
        ReleaseAll();
    }
}
