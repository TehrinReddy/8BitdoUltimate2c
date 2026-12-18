using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Ultimate2CStudio.Models;
using Ultimate2CStudio.Services;

namespace Ultimate2CStudio;

public partial class MainWindow : Window
{
    public class MappingRow
    {
        public ControllerInput Input { get; set; }
        public string InputName => Input.ToString();
        public string ActionSummary { get; set; } = "Pass-Through";
        public string BehaviorText { get; set; } = "Hold";
    }

    private readonly ProfileStore _store = new();
    private readonly XInputService _xinput = new();
    private readonly HidDeviceService _hid = new();
    private readonly MappingEngine _engine;
    private readonly CircularityTracker _circL = new();
    private readonly CircularityTracker _circR = new();
    private readonly DriftAnalyzer _driftL = new();
    private readonly DriftAnalyzer _driftR = new();

    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _hidRefreshTimer;
    private readonly List<double> _hzHistory = new();
    private readonly ObservableCollection<InputEventEntry> _events = new();
    private readonly ObservableCollection<PacketLogEntry> _packets = new();
    private readonly ObservableCollection<HidDeviceInfo> _hidDevices = new();
    private readonly ObservableCollection<MappingRow> _mappingRows = new();
    private readonly ObservableCollection<MacroStep> _macroSteps = new();

    private ControllerInput? _selectedMappingInput;
    private MacroDefinition? _selectedMacro;
    private bool _suppressUiEvents = true;
    private ushort _prevVisButtons;
    private bool _recordingMacro;
    private long _lastMacroEventTicks;
    private ushort _prevMacroButtons;
    private int _batteryTickCounter;

    // Cached brushes
    private readonly SolidColorBrush _activeAccent = new(Color.FromRgb(0xFF, 0x6B, 0x35));
    private readonly SolidColorBrush _activeMint = new(Color.FromRgb(0x00, 0xD4, 0xAA));
    private readonly SolidColorBrush _activeBlue = new(Color.FromRgb(0x5C, 0x85, 0xFF));
    private readonly SolidColorBrush _idleBtn = new(Color.FromRgb(0x1E, 0x27, 0x3B));
    private readonly SolidColorBrush _dangerBrush = new(Color.FromRgb(0xFF, 0x4D, 0x6A));
    private readonly SolidColorBrush _mutedBrush = new(Color.FromRgb(0x5B, 0x67, 0x7E));

    public MainWindow()
    {
        InitializeComponent();

        _engine = new MappingEngine(_store);
        _engine.Enabled = _store.Settings.MappingEnabled;
        _engine.EngineStatusChanged += msg => Dispatcher.Invoke(() =>
        {
            UpdateEngineButton();
            AddEvent("Engine", "State", msg);
        });
        _engine.ProfileAutoSwitched += p => Dispatcher.Invoke(() =>
        {
            RefreshProfileSelectors();
            LoadActiveProfileToUi();
            AddEvent("Profile", "Auto-Switch", p.Name);
        });

        _hid.PacketLogged += pkt => Dispatcher.Invoke(() =>
        {
            _packets.Insert(0, pkt);
            while (_packets.Count > 200) _packets.RemoveAt(_packets.Count - 1);
        });

        GridEvents.ItemsSource = _events;
        GridPackets.ItemsSource = _packets;
        GridHidDevices.ItemsSource = _hidDevices;
        GridMappings.ItemsSource = _mappingRows;
        GridMacroSteps.ItemsSource = _macroSteps;

        PopulateStaticDropdowns();
        RefreshProfileSelectors();
        LoadActiveProfileToUi();
        RefreshHidDevices();

        _xinput.TargetPollingHz = _store.Settings.TargetPollingHz;
        _xinput.SnapshotReceived += snap =>
        {
            _engine.ProcessSnapshot(snap);
            if (snap.Connected)
            {
                _circL.Record(snap.LeftX, snap.LeftY);
                _circR.Record(snap.RightX, snap.RightY);
                _driftL.Record(snap.LeftX, snap.LeftY);
                _driftR.Record(snap.RightX, snap.RightY);
            }
        };
        _xinput.Start();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) }; // ~60fps
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        _hidRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _hidRefreshTimer.Tick += (_, _) =>
        {
            if (PageHid.Visibility == Visibility.Visible) return;
            UpdateHidSummaryCards();
        };
        _hidRefreshTimer.Start();
    }

    private void PopulateStaticDropdowns()
    {
        _suppressUiEvents = true;

        var stickModes = Enum.GetValues<StickMode>();
        var curves = Enum.GetValues<CurvePreset>();
        CmbLSMode.ItemsSource = stickModes;
        CmbRSMode.ItemsSource = stickModes;
        CmbLSCurve.ItemsSource = curves;
        CmbRSCurve.ItemsSource = curves;

        CmbMacroAddKey.Items.Clear();
        foreach (var k in InputInjectionService.CommonKeys)
            CmbMacroAddKey.Items.Add(new ComboBoxItem { Content = k.Name, Tag = k.Vk });
        if (CmbMacroAddKey.Items.Count > 0) CmbMacroAddKey.SelectedIndex = 0;

        foreach (ComboBoxItem item in CmbPollingRate.Items)
        {
            if (item.Tag is string s && int.TryParse(s, out int hz) && hz == _store.Settings.TargetPollingHz)
            {
                CmbPollingRate.SelectedItem = item;
                break;
            }
        }
        ChkAutoSwitch.IsChecked = _store.Settings.AutoSwitchProfiles;
        CmbActionKind.SelectedIndex = 0;
        CmbBehavior.SelectedIndex = 0;

        _suppressUiEvents = false;
    }

    private void RefreshProfileSelectors()
    {
        _suppressUiEvents = true;
        CmbActiveProfile.ItemsSource = null;
        CmbActiveProfile.ItemsSource = _store.Profiles;
        CmbActiveProfile.DisplayMemberPath = "Name";
        CmbActiveProfile.SelectedItem = _store.GetActiveProfile();

        LstProfiles.ItemsSource = null;
        LstProfiles.ItemsSource = _store.Profiles;
        LstProfiles.SelectedItem = _store.GetActiveProfile();
        _suppressUiEvents = false;
    }

    private void LoadActiveProfileToUi()
    {
        _suppressUiEvents = true;
        var p = _store.GetActiveProfile();

        // Remappings grid
        _mappingRows.Clear();
        foreach (var input in Enum.GetValues<ControllerInput>())
        {
            p.Mappings.TryGetValue(input, out var act);
            _mappingRows.Add(new MappingRow
            {
                Input = input,
                ActionSummary = (act == null || act.Kind == ActionKind.None) ? "Pass-Through" : $"{act.Kind}: {act.DisplayName}",
                BehaviorText = (act == null || act.Kind == ActionKind.None) ? "—" : act.Behavior == TriggerBehavior.Turbo ? $"Turbo {act.TurboRateHz:0}Hz" : act.Behavior.ToString()
            });
        }
        KpiRemaps.Text = p.Mappings.Values.Count(m => m.Kind != ActionKind.None).ToString();

        // Sticks
        CmbLSMode.SelectedItem = p.LeftStick.Mode;
        CmbLSCurve.SelectedItem = p.LeftStick.Curve;
        SldLSInner.Value = p.LeftStick.InnerDeadzone;
        SldLSOuter.Value = p.LeftStick.OuterDeadzone;
        SldLSAnti.Value = p.LeftStick.AntiDeadzone;
        SldLSSens.Value = p.LeftStick.Sensitivity;
        ChkLSInvX.IsChecked = p.LeftStick.InvertX;
        ChkLSInvY.IsChecked = p.LeftStick.InvertY;

        CmbRSMode.SelectedItem = p.RightStick.Mode;
        CmbRSCurve.SelectedItem = p.RightStick.Curve;
        SldRSInner.Value = p.RightStick.InnerDeadzone;
        SldRSOuter.Value = p.RightStick.OuterDeadzone;
        SldRSAnti.Value = p.RightStick.AntiDeadzone;
        SldRSSens.Value = p.RightStick.Sensitivity;
        ChkRSInvX.IsChecked = p.RightStick.InvertX;
        ChkRSInvY.IsChecked = p.RightStick.InvertY;

        UpdateStickLabels(p);

        // Macros
        LstMacros.ItemsSource = null;
        LstMacros.ItemsSource = p.Macros;
        if (p.Macros.Count > 0) LstMacros.SelectedIndex = 0;
        else { _selectedMacro = null; _macroSteps.Clear(); TxtMacroName.Text = ""; }

        // Profile properties
        TxtProfileName.Text = p.Name;
        TxtProfileDesc.Text = p.Description;
        TxtProfileProcess.Text = p.AutoSwitchProcess ?? "";

        UpdateEngineButton();
        _suppressUiEvents = false;
    }

    private void UpdateStickLabels(Profile p)
    {
        LblLSInner.Text = $"{p.LeftStick.InnerDeadzone * 100:0}%";
        LblLSOuter.Text = $"{p.LeftStick.OuterDeadzone * 100:0}%";
        LblLSAnti.Text = $"{p.LeftStick.AntiDeadzone * 100:0}%";
        LblLSSens.Text = $"{p.LeftStick.Sensitivity:0}";
        LblRSInner.Text = $"{p.RightStick.InnerDeadzone * 100:0}%";
        LblRSOuter.Text = $"{p.RightStick.OuterDeadzone * 100:0}%";
        LblRSAnti.Text = $"{p.RightStick.AntiDeadzone * 100:0}%";
        LblRSSens.Text = $"{p.RightStick.Sensitivity:0}";
    }

    private void UpdateEngineButton()
    {
        if (_engine.Enabled)
        {
            BtnMasterEngine.Content = "Engine: ACTIVE";
            BtnMasterEngine.Background = _activeMint;
            KpiEngineState.Text = "Remapping Active";
        }
        else
        {
            BtnMasterEngine.Content = "Engine: OFF";
            BtnMasterEngine.Background = _activeAccent;
            KpiEngineState.Text = "Pass-Through Mode";
        }
    }

    private void RefreshHidDevices()
    {
        var list = _hid.Enumerate8BitDoDevices();
        _hidDevices.Clear();
        foreach (var d in list) _hidDevices.Add(d);
        UpdateHidSummaryCards();
    }

    private void UpdateHidSummaryCards()
    {
        var ctrl = _hidDevices.FirstOrDefault(d => d.ProductId == HidDeviceService.PidUltimate2CUsb);
        var dongle = _hidDevices.FirstOrDefault(d => d.ProductId == HidDeviceService.PidUltimate2CDongle);

        if (ctrl != null)
        {
            TxtCardCtrlName.Text = string.IsNullOrWhiteSpace(ctrl.ProductName) ? "8BitDo Ultimate 2C Wireless" : ctrl.ProductName;
            TxtCardCtrlMeta.Text = $"VID:{ctrl.VendorId:X4} PID:{ctrl.ProductId:X4} | SN:{ctrl.SerialNumber} | FW:{ctrl.VersionFormatted}";
        }
        else
        {
            TxtCardCtrlName.Text = "Not Connected";
            TxtCardCtrlMeta.Text = "Connect via USB cable or switch to 2.4GHz";
        }

        if (dongle != null)
        {
            DotDongle.Fill = _activeMint;
            TxtSidebarDongleStatus.Text = "Dongle: 2DC8:301C Ready";
            TxtCardDongleName.Text = $"2.4GHz Receiver ({dongle.ProductName})";
            TxtCardDongleMeta.Text = $"VID:{dongle.VendorId:X4} PID:{dongle.ProductId:X4} | SN:{dongle.SerialNumber} | FW:{dongle.VersionFormatted}";
        }
        else
        {
            DotDongle.Fill = _mutedBrush;
            TxtSidebarDongleStatus.Text = "Dongle: Not Detected";
            TxtCardDongleName.Text = "Not Detected";
            TxtCardDongleMeta.Text = "Plug in the 2.4GHz USB receiver";
        }
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        var snap = _xinput.LatestSnapshot;

        // Sidebar & Header status
        if (snap.Connected)
        {
            DotController.Fill = _activeMint;
            TxtSidebarCtrlStatus.Text = $"Connected (Slot {snap.UserIndex})";
        }
        else
        {
            DotController.Fill = _dangerBrush;
            TxtSidebarCtrlStatus.Text = "Controller Offline";
        }

        double effHz = _xinput.EffectivePacketHz;
        TxtHeaderHz.Text = $"{effHz:0} Hz";
        KpiPacketHz.Text = $"{effHz:0.0} Hz";
        KpiPollHz.Text = $"Polling loop: {_xinput.PollRateHz:0} Hz";
        KpiLatencyMs.Text = _xinput.LastPacketDeltaMs > 0 ? $"{_xinput.LastPacketDeltaMs:0.00} ms" : "— ms";
        KpiAvgMs.Text = _xinput.AvgDeltaMs > 0 ? $"Avg: {_xinput.AvgDeltaMs:0.00} ms" : "Avg: — ms";

        // Update Hz waveform every tick (~16ms -> keep last 180 points)
        _hzHistory.Add(effHz);
        if (_hzHistory.Count > 180) _hzHistory.RemoveAt(0);

        // Battery every ~2s
        if (++_batteryTickCounter >= 120)
        {
            _batteryTickCounter = 0;
            if (snap.Connected)
            {
                var bat = _xinput.QueryBattery();
                KpiBattery.Text = bat.DeviceType.Contains("Wired") ? "Wired" : bat.Level;
                KpiBatterySub.Text = bat.PercentEstimate >= 0 ? $"{bat.DeviceType} (~{bat.PercentEstimate}%)" : bat.DeviceType;
            }
            else
            {
                KpiBattery.Text = "Offline";
                KpiBatterySub.Text = "No XInput controller";
            }
        }

        // Event stream transitions
        if (snap.Connected && snap.Buttons != _prevVisButtons)
        {
            ushort diff = (ushort)(snap.Buttons ^ _prevVisButtons);
            foreach (ControllerInput inp in Enum.GetValues<ControllerInput>())
            {
                if (inp >= ControllerInput.LT) break;
                bool now = snap.IsPressed(inp);
                bool was = new ControllerSnapshot { Buttons = _prevVisButtons }.IsPressed(inp);
                if (now != was)
                {
                    AddEvent(inp.ToString(), now ? "PRESS" : "RELEASE", $"0x{snap.Buttons:X4}");
                }
            }
            _prevVisButtons = snap.Buttons;
        }

        // Macro Live Record
        if (_recordingMacro && _selectedMacro != null && snap.Connected)
        {
            if (snap.Buttons != _prevMacroButtons)
            {
                long now = Stopwatch.GetTimestamp();
                int delay = (int)Math.Clamp((now - _lastMacroEventTicks) * 1000.0 / Stopwatch.Frequency, 10, 5000);
                _lastMacroEventTicks = now;
                foreach (ControllerInput inp in Enum.GetValues<ControllerInput>())
                {
                    if (inp >= ControllerInput.LT) break;
                    bool nowP = snap.IsPressed(inp);
                    bool wasP = new ControllerSnapshot { Buttons = _prevMacroButtons }.IsPressed(inp);
                    if (nowP != wasP)
                    {
                        var step = new MacroStep
                        {
                            Kind = ActionKind.Key,
                            Value = "32",
                            DisplayName = $"{inp} (map to Space)",
                            IsKeyDown = nowP,
                            DelayMs = delay
                        };
                        _selectedMacro.Steps.Add(step);
                        _macroSteps.Add(step);
                    }
                }
                _prevMacroButtons = snap.Buttons;
            }
        }

        // Page-specific renders
        if (PageDashboard.Visibility == Visibility.Visible) UpdateControllerVisuals(snap);
        if (PageSticks.Visibility == Visibility.Visible) RenderSticksAndCurves(snap);
        if (PageTelemetry.Visibility == Visibility.Visible) RenderHzChart();
    }

    private void UpdateControllerVisuals(ControllerSnapshot snap)
    {
        TxtRawButtonsHex.Text = $"Buttons: 0x{snap.Buttons:X4} | Packet: {snap.PacketNumber}";

        VisA.Background = snap.IsPressed(ControllerInput.A) ? _activeMint : _idleBtn;
        VisB.Background = snap.IsPressed(ControllerInput.B) ? _dangerBrush : _idleBtn;
        VisX.Background = snap.IsPressed(ControllerInput.X) ? _activeBlue : _idleBtn;
        VisY.Background = snap.IsPressed(ControllerInput.Y) ? new SolidColorBrush(Color.FromRgb(0xF5, 0xB7, 0x00)) : _idleBtn;
        VisLB.Background = snap.IsPressed(ControllerInput.LB) ? _activeAccent : _idleBtn;
        VisRB.Background = snap.IsPressed(ControllerInput.RB) ? _activeAccent : _idleBtn;
        VisBack.Background = snap.IsPressed(ControllerInput.Back) ? _activeAccent : _idleBtn;
        VisStart.Background = snap.IsPressed(ControllerInput.Start) ? _activeAccent : _idleBtn;
        VisGuide.Background = snap.IsPressed(ControllerInput.Guide) ? _activeAccent : _idleBtn;
        VisDUp.Background = snap.IsPressed(ControllerInput.DPadUp) ? _activeBlue : _idleBtn;
        VisDDown.Background = snap.IsPressed(ControllerInput.DPadDown) ? _activeBlue : _idleBtn;
        VisDLeft.Background = snap.IsPressed(ControllerInput.DPadLeft) ? _activeBlue : _idleBtn;
        VisDRight.Background = snap.IsPressed(ControllerInput.DPadRight) ? _activeBlue : _idleBtn;

        VisLTBar.Width = snap.LeftTrigger * 107;
        VisLTTxt.Text = $"LT {snap.LeftTrigger * 100:0}%";
        VisRTBar.Width = snap.RightTrigger * 107;
        VisRTTxt.Text = $"RT {snap.RightTrigger * 100:0}%";

        double lsMax = 22;
        Canvas.SetLeft(VisLSKnob, 196 + snap.LeftX * lsMax);
        Canvas.SetTop(VisLSKnob, 130 - snap.LeftY * lsMax);
        VisLSKnob.Fill = snap.IsPressed(ControllerInput.LS) ? _activeAccent : new SolidColorBrush(Color.FromRgb(0x27, 0x34, 0x4E));
        VisLSTxt.Text = $"LS {snap.LeftX:0.00},{snap.LeftY:0.00}";

        Canvas.SetLeft(VisRSKnob, 484 + snap.RightX * lsMax);
        Canvas.SetTop(VisRSKnob, 184 - snap.RightY * lsMax);
        VisRSKnob.Fill = snap.IsPressed(ControllerInput.RS) ? _activeAccent : new SolidColorBrush(Color.FromRgb(0x27, 0x34, 0x4E));
        VisRSTxt.Text = $"RS {snap.RightX:0.00},{snap.RightY:0.00}";
    }

    private void RenderSticksAndCurves(ControllerSnapshot snap)
    {
        var p = _store.GetActiveProfile();
        DrawStickCanvas(CanvasLeftStick, snap.LeftX, snap.LeftY, p.LeftStick, _circL, _activeAccent);
        DrawStickCanvas(CanvasRightStick, snap.RightX, snap.RightY, p.RightStick, _circR, _activeBlue);

        TxtLSCirc.Text = $"Circ Err: {_circL.AverageErrorPercent:0.0}% | Raw: {snap.LeftX:0.00}, {snap.LeftY:0.00}";
        TxtRSCirc.Text = $"Circ Err: {_circR.AverageErrorPercent:0.0}% | Raw: {snap.RightX:0.00}, {snap.RightY:0.00}";

        DrawCurveCanvas(CanvasCurve, p.LeftStick, p.RightStick);

        if (_driftL.IsSampling)
        {
            TxtDriftResult.Text = $"Sampling... ({_driftL.SampleCount} pts)\nL Offset: ({_driftL.AvgX:0.000}, {_driftL.AvgY:0.000}) Max: {_driftL.MaxJitter:0.000}\nR Offset: ({_driftR.AvgX:0.000}, {_driftR.AvgY:0.000}) Max: {_driftR.MaxJitter:0.000}";
        }
    }

    private static void DrawStickCanvas(Canvas c, double rx, double ry, StickConfig cfg, CircularityTracker circ, SolidColorBrush accent)
    {
        c.Children.Clear();
        double w = c.Width, h = c.Height, cx = w / 2, cy = h / 2, rMax = 96;

        // Crosshair
        c.Children.Add(new Line { X1 = 0, Y1 = cy, X2 = w, Y2 = cy, Stroke = new SolidColorBrush(Color.FromRgb(0x20, 0x2A, 0x3D)), StrokeThickness = 1 });
        c.Children.Add(new Line { X1 = cx, Y1 = 0, X2 = cx, Y2 = h, Stroke = new SolidColorBrush(Color.FromRgb(0x20, 0x2A, 0x3D)), StrokeThickness = 1 });

        // Ideal outer unit circle
        var outer = new Ellipse { Width = rMax * 2, Height = rMax * 2, Stroke = new SolidColorBrush(Color.FromRgb(0x36, 0x46, 0x66)), StrokeThickness = 1.5 };
        Canvas.SetLeft(outer, cx - rMax); Canvas.SetTop(outer, cy - rMax);
        c.Children.Add(outer);

        // Inner deadzone circle
        double dzR = cfg.InnerDeadzone * rMax;
        var dz = new Ellipse { Width = dzR * 2, Height = dzR * 2, Fill = new SolidColorBrush(Color.FromArgb(40, 255, 107, 53)), Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x35)), StrokeThickness = 1 };
        Canvas.SetLeft(dz, cx - dzR); Canvas.SetTop(dz, cy - dzR);
        c.Children.Add(dz);

        // Circularity polygon
        var poly = new Polygon { Stroke = new SolidColorBrush(Color.FromRgb(0x00, 0xD4, 0xAA)), Fill = new SolidColorBrush(Color.FromArgb(28, 0, 212, 170)), StrokeThickness = 1.2 };
        var radii = circ.MaxRadii;
        bool hasAny = false;
        for (int i = 0; i < CircularityTracker.Sectors; i++)
        {
            double rad = radii[i] > 0.1 ? radii[i] : 0.0;
            if (rad > 0.1) hasAny = true;
            double ang = i * (Math.PI * 2 / CircularityTracker.Sectors);
            poly.Points.Add(new Point(cx + Math.Cos(ang) * rad * rMax, cy - Math.Sin(ang) * rad * rMax));
        }
        if (hasAny) c.Children.Add(poly);

        // Raw point
        var dotRaw = new Ellipse { Width = 9, Height = 9, Fill = Brushes.White, Opacity = 0.55 };
        Canvas.SetLeft(dotRaw, cx + rx * rMax - 4.5); Canvas.SetTop(dotRaw, cy - ry * rMax - 4.5);
        c.Children.Add(dotRaw);

        // Curved output point
        var (ox, oy) = CurveMath.ApplyStickConfig(rx, ry, cfg);
        var dotOut = new Ellipse { Width = 14, Height = 14, Fill = accent, Stroke = Brushes.White, StrokeThickness = 1.5 };
        Canvas.SetLeft(dotOut, cx + ox * rMax - 7); Canvas.SetTop(dotOut, cy - oy * rMax - 7);
        c.Children.Add(dotOut);
    }

    private void DrawCurveCanvas(Canvas c, StickConfig ls, StickConfig rs)
    {
        c.Children.Clear();
        double w = c.Width, h = c.Height;
        // Grid lines
        c.Children.Add(new Line { X1 = 0, Y1 = h, X2 = w, Y2 = 0, Stroke = new SolidColorBrush(Color.FromRgb(0x28, 0x34, 0x4C)), StrokeDashArray = new DoubleCollection { 4, 4 } });

        void DrawCurve(StickConfig cfg, Brush brush)
        {
            var pl = new Polyline { Stroke = brush, StrokeThickness = 2.2 };
            for (int i = 0; i <= 40; i++)
            {
                double x = i / 40.0;
                var (ox, _) = CurveMath.ApplyStickConfig(x, 0, cfg);
                pl.Points.Add(new Point(x * w, h - ox * h));
            }
            c.Children.Add(pl);
        }

        DrawCurve(ls, _activeAccent);
        DrawCurve(rs, _activeBlue);
    }

    private void RenderHzChart()
    {
        var c = CanvasHzChart;
        c.Children.Clear();
        double w = c.ActualWidth > 10 ? c.ActualWidth : 800;
        double h = c.Height;

        double maxHz = Math.Max(250, _store.Settings.TargetPollingHz * 1.15);
        for (int i = 1; i <= 3; i++)
        {
            double y = h * i / 4.0;
            c.Children.Add(new Line { X1 = 0, Y1 = y, X2 = w, Y2 = y, Stroke = new SolidColorBrush(Color.FromRgb(0x1C, 0x25, 0x36)) });
        }

        if (_hzHistory.Count >= 2)
        {
            var pl = new Polyline { Stroke = _activeMint, StrokeThickness = 2 };
            for (int i = 0; i < _hzHistory.Count; i++)
            {
                double x = i / (double)Math.Max(1, _hzHistory.Count - 1) * w;
                double y = h - Math.Clamp(_hzHistory[i] / maxHz, 0, 1) * (h - 10) - 5;
                pl.Points.Add(new Point(x, y));
            }
            c.Children.Add(pl);
        }

        double min = _xinput.MinDeltaMs == double.MaxValue ? 0 : _xinput.MinDeltaMs;
        TxtJitterSummary.Text = $"Min: {min:0.00} | Avg: {_xinput.AvgDeltaMs:0.00} | Max: {_xinput.MaxDeltaMs:0.00} ms";
    }

    private void AddEvent(string src, string state, string detail)
    {
        _events.Insert(0, new InputEventEntry { Source = src, State = state, Detail = detail });
        while (_events.Count > 150) _events.RemoveAt(_events.Count - 1);
    }

    // ============ NAVIGATION ============
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageDashboard == null) return;
        PageDashboard.Visibility = Visibility.Collapsed;
        PageRemapper.Visibility = Visibility.Collapsed;
        PageSticks.Visibility = Visibility.Collapsed;
        PageMacros.Visibility = Visibility.Collapsed;
        PageTelemetry.Visibility = Visibility.Collapsed;
        PageHid.Visibility = Visibility.Collapsed;
        PageProfiles.Visibility = Visibility.Collapsed;

        if (NavDashboard.IsChecked == true) { PageDashboard.Visibility = Visibility.Visible; TxtPageTitle.Text = "Dashboard & Live Controller"; }
        else if (NavRemapper.IsChecked == true) { PageRemapper.Visibility = Visibility.Visible; TxtPageTitle.Text = "Button & Trigger Remapper"; }
        else if (NavSticks.IsChecked == true) { PageSticks.Visibility = Visibility.Visible; TxtPageTitle.Text = "Sticks, Deadzones & Curves"; }
        else if (NavMacros.IsChecked == true) { PageMacros.Visibility = Visibility.Visible; TxtPageTitle.Text = "Macro Studio"; }
        else if (NavTelemetry.IsChecked == true) { PageTelemetry.Visibility = Visibility.Visible; TxtPageTitle.Text = "Telemetry & Haptics Lab"; }
        else if (NavHid.IsChecked == true) { PageHid.Visibility = Visibility.Visible; TxtPageTitle.Text = "HID Device & Packet Lab"; }
        else if (NavProfiles.IsChecked == true) { PageProfiles.Visibility = Visibility.Visible; TxtPageTitle.Text = "Profiles & Global Settings"; }
    }

    private void BtnMasterEngine_Click(object sender, RoutedEventArgs e)
    {
        _engine.Enabled = !_engine.Enabled;
        if (!_engine.Enabled) _engine.ReleaseAll();
        _store.Settings.MappingEnabled = _engine.Enabled;
        UpdateEngineButton();
    }

    private void CmbActiveProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (CmbActiveProfile.SelectedItem is Profile p)
        {
            _store.Settings.ActiveProfileId = p.Id;
            _engine.ReleaseAll();
            LoadActiveProfileToUi();
            _store.Save();
        }
    }

    private void BtnSaveAll_Click(object sender, RoutedEventArgs e)
    {
        _store.Save();
        AddEvent("System", "Saved", _store.StorageFolder);
        MessageBox.Show("All profiles and settings saved!", "Ultimate2C Studio", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ============ REMAPPER ============
    private void GridMappings_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GridMappings.SelectedItem is not MappingRow row) return;
        _selectedMappingInput = row.Input;
        TxtSelectedInput.Text = row.Input.ToString();

        var p = _store.GetActiveProfile();
        p.Mappings.TryGetValue(row.Input, out var act);
        act ??= new MappingAction();

        _suppressUiEvents = true;
        SelectComboByTag(CmbActionKind, act.Kind.ToString());
        PopulateActionTargets(act.Kind);
        SelectComboByTag(CmbActionTarget, act.Value);
        ChkModCtrl.IsChecked = act.Modifiers.Contains(0x11);
        ChkModShift.IsChecked = act.Modifiers.Contains(0x10);
        ChkModAlt.IsChecked = act.Modifiers.Contains(0x12);
        SelectComboByTag(CmbBehavior, act.Behavior.ToString());
        SliderTurboRate.Value = Math.Clamp(act.TurboRateHz, 2, 30);
        TxtTurboRate.Text = $"{SliderTurboRate.Value:0} Hz";
        PanelTurbo.Visibility = act.Behavior == TriggerBehavior.Turbo ? Visibility.Visible : Visibility.Collapsed;
        PanelModifiers.Visibility = act.Kind == ActionKind.Key ? Visibility.Visible : Visibility.Collapsed;
        _suppressUiEvents = false;
    }

    private void CmbActionKind_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (CmbActionKind.SelectedItem is ComboBoxItem ci && Enum.TryParse<ActionKind>(ci.Tag?.ToString(), out var kind))
        {
            PopulateActionTargets(kind);
            PanelModifiers.Visibility = kind == ActionKind.Key ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void PopulateActionTargets(ActionKind kind)
    {
        CmbActionTarget.Items.Clear();
        switch (kind)
        {
            case ActionKind.Key:
                foreach (var k in InputInjectionService.CommonKeys)
                    CmbActionTarget.Items.Add(new ComboBoxItem { Content = k.Name, Tag = k.Vk.ToString() });
                break;
            case ActionKind.MouseButton:
                foreach (var b in new[] { "Left", "Right", "Middle", "X1", "X2" })
                    CmbActionTarget.Items.Add(new ComboBoxItem { Content = $"Mouse {b}", Tag = b });
                break;
            case ActionKind.MouseWheel:
                CmbActionTarget.Items.Add(new ComboBoxItem { Content = "Wheel Up", Tag = "Up" });
                CmbActionTarget.Items.Add(new ComboBoxItem { Content = "Wheel Down", Tag = "Down" });
                break;
            case ActionKind.MediaKey:
                foreach (var m in InputInjectionService.MediaKeys)
                    CmbActionTarget.Items.Add(new ComboBoxItem { Content = m.Name, Tag = m.Vk.ToString() });
                break;
            case ActionKind.Macro:
                foreach (var m in _store.GetActiveProfile().Macros)
                    CmbActionTarget.Items.Add(new ComboBoxItem { Content = m.Name, Tag = m.Id });
                break;
        }
        if (CmbActionTarget.Items.Count > 0) CmbActionTarget.SelectedIndex = 0;
    }

    private void CmbBehavior_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PanelTurbo == null) return;
        PanelTurbo.Visibility = (CmbBehavior.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Turbo" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SliderTurboRate_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtTurboRate != null) TxtTurboRate.Text = $"{SliderTurboRate.Value:0} Hz";
    }

    private void BtnApplyBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMappingInput == null) return;
        var p = _store.GetActiveProfile();
        var kind = Enum.Parse<ActionKind>((CmbActionKind.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "None");
        if (kind == ActionKind.None)
        {
            p.Mappings.Remove(_selectedMappingInput.Value);
        }
        else
        {
            var tgt = CmbActionTarget.SelectedItem as ComboBoxItem;
            var act = new MappingAction
            {
                Kind = kind,
                Value = tgt?.Tag?.ToString() ?? "",
                DisplayName = tgt?.Content?.ToString() ?? "",
                Behavior = Enum.Parse<TriggerBehavior>((CmbBehavior.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Hold"),
                TurboRateHz = SliderTurboRate.Value
            };
            if (kind == ActionKind.Key)
            {
                if (ChkModCtrl.IsChecked == true) act.Modifiers.Add(0x11);
                if (ChkModShift.IsChecked == true) act.Modifiers.Add(0x10);
                if (ChkModAlt.IsChecked == true) act.Modifiers.Add(0x12);
            }
            p.Mappings[_selectedMappingInput.Value] = act;
        }
        _store.Save();
        LoadActiveProfileToUi();
    }

    private void BtnClearBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMappingInput == null) return;
        _store.GetActiveProfile().Mappings.Remove(_selectedMappingInput.Value);
        _store.Save();
        LoadActiveProfileToUi();
    }

    private void BtnClearAllMappings_Click(object sender, RoutedEventArgs e)
    {
        _store.GetActiveProfile().Mappings.Clear();
        _store.Save();
        LoadActiveProfileToUi();
    }

    private static void SelectComboByTag(ComboBox cb, string tag)
    {
        foreach (ComboBoxItem item in cb.Items)
        {
            if (item.Tag?.ToString() == tag) { cb.SelectedItem = item; return; }
        }
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;
    }

    // ============ STICKS & CURVES ============
    private void StickConfig_Changed(object sender, EventArgs e)
    {
        if (_suppressUiEvents || CmbLSMode == null || SldLSOuter == null || SldRSOuter == null || ChkRSInvY == null) return;
        var p = _store.GetActiveProfile();
        p.LeftStick.Mode = CmbLSMode.SelectedItem is StickMode lsm ? lsm : StickMode.PassThrough;
        p.LeftStick.Curve = CmbLSCurve.SelectedItem is CurvePreset lsc ? lsc : CurvePreset.Linear;
        p.LeftStick.InnerDeadzone = SldLSInner.Value;
        p.LeftStick.OuterDeadzone = SldLSOuter.Value;
        p.LeftStick.AntiDeadzone = SldLSAnti.Value;
        p.LeftStick.Sensitivity = SldLSSens.Value;
        p.LeftStick.InvertX = ChkLSInvX.IsChecked == true;
        p.LeftStick.InvertY = ChkLSInvY.IsChecked == true;

        p.RightStick.Mode = CmbRSMode.SelectedItem is StickMode rsm ? rsm : StickMode.PassThrough;
        p.RightStick.Curve = CmbRSCurve.SelectedItem is CurvePreset rsc ? rsc : CurvePreset.Linear;
        p.RightStick.InnerDeadzone = SldRSInner.Value;
        p.RightStick.OuterDeadzone = SldRSOuter.Value;
        p.RightStick.AntiDeadzone = SldRSAnti.Value;
        p.RightStick.Sensitivity = SldRSSens.Value;
        p.RightStick.InvertX = ChkRSInvX.IsChecked == true;
        p.RightStick.InvertY = ChkRSInvY.IsChecked == true;

        UpdateStickLabels(p);
    }

    private void BtnResetCirc_Click(object sender, RoutedEventArgs e)
    {
        _circL.Reset();
        _circR.Reset();
    }

    private void BtnDriftTest_Click(object sender, RoutedEventArgs e)
    {
        if (!_driftL.IsSampling)
        {
            _driftL.Start();
            _driftR.Start();
            BtnDriftTest.Content = "Stop Drift Test";
        }
        else
        {
            _driftL.Stop();
            _driftR.Stop();
            BtnDriftTest.Content = "Drift Test";
            TxtDriftResult.Text = $"Done ({_driftL.SampleCount} pts)\nL Center: ({_driftL.AvgX:0.000}, {_driftL.AvgY:0.000}) Max: {_driftL.MaxJitter:0.000}\nR Center: ({_driftR.AvgX:0.000}, {_driftR.AvgY:0.000}) Max: {_driftR.MaxJitter:0.000}";
        }
    }

    // ============ MACROS ============
    private void LstMacros_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedMacro = LstMacros.SelectedItem as MacroDefinition;
        _macroSteps.Clear();
        if (_selectedMacro != null)
        {
            _suppressUiEvents = true;
            TxtMacroName.Text = _selectedMacro.Name;
            ChkMacroLoop.IsChecked = _selectedMacro.LoopWhileHeld;
            foreach (var s in _selectedMacro.Steps) _macroSteps.Add(s);
            _suppressUiEvents = false;
        }
    }

    private void TxtMacroName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents || _selectedMacro == null) return;
        _selectedMacro.Name = TxtMacroName.Text;
    }

    private void ChkMacroLoop_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _selectedMacro == null) return;
        _selectedMacro.LoopWhileHeld = ChkMacroLoop.IsChecked == true;
        _store.Save();
    }

    private void BtnMacroNew_Click(object sender, RoutedEventArgs e)
    {
        var m = new MacroDefinition { Name = $"Macro {_store.GetActiveProfile().Macros.Count + 1}" };
        _store.GetActiveProfile().Macros.Add(m);
        LstMacros.ItemsSource = null;
        LstMacros.ItemsSource = _store.GetActiveProfile().Macros;
        LstMacros.SelectedItem = m;
        _store.Save();
    }

    private void BtnMacroDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMacro == null) return;
        _store.GetActiveProfile().Macros.Remove(_selectedMacro);
        _selectedMacro = null;
        _macroSteps.Clear();
        LstMacros.ItemsSource = null;
        LstMacros.ItemsSource = _store.GetActiveProfile().Macros;
        _store.Save();
    }

    private void BtnMacroRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMacro == null) return;
        _recordingMacro = !_recordingMacro;
        if (_recordingMacro)
        {
            _lastMacroEventTicks = Stopwatch.GetTimestamp();
            _prevMacroButtons = _xinput.LatestSnapshot.Buttons;
            BtnMacroRecord.Content = "■ Stop Recording";
            TxtMacroStatus.Text = "Recording... Press controller buttons now!";
        }
        else
        {
            BtnMacroRecord.Content = "● Record from Controller";
            TxtMacroStatus.Text = $"Stopped. {_selectedMacro.Steps.Count} steps in macro.";
            _store.Save();
        }
    }

    private void BtnMacroTest_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMacro == null) return;
        MappingEngine.RunMacroAsync(_selectedMacro);
        TxtMacroStatus.Text = $"Executed '{_selectedMacro.Name}' ({_selectedMacro.Steps.Count} steps).";
    }

    private void BtnMacroAddStep_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMacro == null) return;
        if (CmbMacroAddKey.SelectedItem is not ComboBoxItem ki) return;
        bool isDown = (CmbMacroAddAction.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Down";
        int.TryParse(TxtMacroAddDelay.Text, out int delay);
        var step = new MacroStep
        {
            Kind = ActionKind.Key,
            Value = ki.Tag?.ToString() ?? "32",
            DisplayName = ki.Content?.ToString() ?? "Space",
            IsKeyDown = isDown,
            DelayMs = Math.Clamp(delay, 0, 10000)
        };
        _selectedMacro.Steps.Add(step);
        _macroSteps.Add(step);
        _store.Save();
    }

    private void BtnMacroClearSteps_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMacro == null) return;
        _selectedMacro.Steps.Clear();
        _macroSteps.Clear();
        _store.Save();
    }

    // ============ TELEMETRY & RUMBLE ============
    private void BtnResetJitter_Click(object sender, RoutedEventArgs e)
    {
        _xinput.ResetJitterStats();
        _hzHistory.Clear();
    }

    private void BtnClearEvents_Click(object sender, RoutedEventArgs e) => _events.Clear();

    private void RumbleSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || LblRumbleL == null || LblRumbleR == null) return;
        LblRumbleL.Text = $"{SldRumbleL.Value:0}%";
        LblRumbleR.Text = $"{SldRumbleR.Value:0}%";
        _xinput.SetRumble(SldRumbleL.Value / 100.0, SldRumbleR.Value / 100.0);
    }

    private async void BtnRumbleHeartbeat_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < 3; i++)
        {
            _xinput.SetRumble(0.85, 0.25); await Task.Delay(110);
            _xinput.SetRumble(0, 0); await Task.Delay(110);
            _xinput.SetRumble(0.55, 0.15); await Task.Delay(90);
            _xinput.SetRumble(0, 0); await Task.Delay(420);
        }
    }

    private async void BtnRumbleImpact_Click(object sender, RoutedEventArgs e)
    {
        _xinput.SetRumble(1.0, 1.0); await Task.Delay(250);
        _xinput.SetRumble(0.3, 0.6); await Task.Delay(180);
        _xinput.SetRumble(0, 0);
    }

    private async void BtnRumbleEngine_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i <= 10; i++)
        {
            double t = i / 10.0;
            _xinput.SetRumble(t * 0.7, t * 0.9);
            await Task.Delay(75);
        }
        _xinput.SetRumble(0, 0);
    }

    private void BtnRumbleStop_Click(object sender, RoutedEventArgs e)
    {
        SldRumbleL.Value = 0;
        SldRumbleR.Value = 0;
        _xinput.SetRumble(0, 0);
    }

    // ============ HID & PACKET LAB ============
    private void BtnRefreshHid_Click(object sender, RoutedEventArgs e) => RefreshHidDevices();

    private void BtnHidListen_Click(object sender, RoutedEventArgs e)
    {
        if (_hid.IsListening)
        {
            _hid.StopListening();
            BtnHidListen.Content = "Start Passive Listener";
            return;
        }

        var dev = GridHidDevices.SelectedItem as HidDeviceInfo
                  ?? _hidDevices.FirstOrDefault(d => d.IsVendorChannel);
        if (dev == null)
        {
            MessageBox.Show("Select a vendor HID interface (e.g. 0xFF7A or 0xFFA0) first.", "HID Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_hid.StartListening(dev))
        {
            BtnHidListen.Content = "Stop Listener";
            AddEvent("HID", "Listen", dev.Role);
        }
        else
        {
            MessageBox.Show($"Could not open {dev.Role} for listening (may be exclusively held by another app).", "HID Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnSendRawHid_Click(object sender, RoutedEventArgs e)
    {
        var dev = GridHidDevices.SelectedItem as HidDeviceInfo
                  ?? _hidDevices.FirstOrDefault(d => d.IsVendorChannel);
        if (dev == null)
        {
            MessageBox.Show("No vendor HID interface selected.", "HID Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            byte[] payload = HidDeviceService.ParseHexString(TxtRawHex.Text);
            var (ok, msg) = _hid.SendRawReport(dev, payload);
            if (!ok) MessageBox.Show(msg, "HID Write", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Invalid hex string: {ex.Message}", "HID Write", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnClearPackets_Click(object sender, RoutedEventArgs e) => _packets.Clear();

    // ============ PROFILES & SETTINGS ============
    private void LstProfiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (LstProfiles.SelectedItem is Profile p)
        {
            _store.Settings.ActiveProfileId = p.Id;
            RefreshProfileSelectors();
            LoadActiveProfileToUi();
            _store.Save();
        }
    }

    private void ProfileMeta_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var p = _store.GetActiveProfile();
        p.Name = TxtProfileName.Text;
        p.Description = TxtProfileDesc.Text;
        p.AutoSwitchProcess = string.IsNullOrWhiteSpace(TxtProfileProcess.Text) ? null : TxtProfileProcess.Text.Trim();
    }

    private void BtnProfileNew_Click(object sender, RoutedEventArgs e)
    {
        var p = new Profile { Name = $"Profile {_store.Profiles.Count + 1}" };
        _store.Profiles.Add(p);
        _store.Settings.ActiveProfileId = p.Id;
        _store.Save();
        RefreshProfileSelectors();
        LoadActiveProfileToUi();
    }

    private void BtnProfileDup_Click(object sender, RoutedEventArgs e)
    {
        var cur = _store.GetActiveProfile();
        var copy = new Profile
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = cur.Name + " Copy",
            Description = cur.Description,
            AutoSwitchProcess = cur.AutoSwitchProcess,
            LeftStick = cur.LeftStick.Clone(),
            RightStick = cur.RightStick.Clone(),
            LeftTrigger = cur.LeftTrigger.Clone(),
            RightTrigger = cur.RightTrigger.Clone(),
            Mappings = cur.Mappings.ToDictionary(k => k.Key, v => v.Value.Clone()),
            Macros = cur.Macros.Select(m => new MacroDefinition
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = m.Name,
                LoopWhileHeld = m.LoopWhileHeld,
                Steps = m.Steps.Select(s => new MacroStep
                {
                    Kind = s.Kind,
                    Value = s.Value,
                    DisplayName = s.DisplayName,
                    IsKeyDown = s.IsKeyDown,
                    DelayMs = s.DelayMs
                }).ToList()
            }).ToList(),
            RumbleScale = cur.RumbleScale
        };
        _store.Profiles.Add(copy);
        _store.Settings.ActiveProfileId = copy.Id;
        _store.Save();
        RefreshProfileSelectors();
        LoadActiveProfileToUi();
    }

    private void BtnProfileDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_store.Profiles.Count <= 1)
        {
            MessageBox.Show("You must keep at least one profile.", "Profiles", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var cur = _store.GetActiveProfile();
        _store.Profiles.Remove(cur);
        _store.Settings.ActiveProfileId = _store.Profiles[0].Id;
        _store.Save();
        RefreshProfileSelectors();
        LoadActiveProfileToUi();
    }

    private void BtnProfileImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "JSON Profile|*.json" };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var p = _store.ImportProfile(dlg.FileName);
                _store.Settings.ActiveProfileId = p.Id;
                RefreshProfileSelectors();
                LoadActiveProfileToUi();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Import failed: {ex.Message}", "Profiles", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void BtnProfileExport_Click(object sender, RoutedEventArgs e)
    {
        var cur = _store.GetActiveProfile();
        var dlg = new SaveFileDialog { Filter = "JSON Profile|*.json", FileName = $"{cur.Name.Replace(' ', '_')}.json" };
        if (dlg.ShowDialog() == true)
        {
            _store.ExportProfile(cur, dlg.FileName);
        }
    }

    private void CmbPollingRate_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (CmbPollingRate.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int hz))
        {
            _store.Settings.TargetPollingHz = hz;
            _xinput.TargetPollingHz = hz;
            _store.Save();
        }
    }

    private void ChkAutoSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _store.Settings.AutoSwitchProfiles = ChkAutoSwitch.IsChecked == true;
        _store.Save();
    }

    private void BtnOpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = _store.StorageFolder, UseShellExecute = true });
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _uiTimer.Stop();
        _hidRefreshTimer.Stop();
        _store.Save();
        _engine.Dispose();
        _hid.Dispose();
        _xinput.Dispose();
    }
}
