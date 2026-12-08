using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Skate3LiveTrainer.Core;
using Skate3LiveTrainer.UI;

namespace Skate3LiveTrainer;

public partial class MainWindow : Window
{
    private readonly TrainerConfig _config;
    private readonly TrainerEngine _engine;
    private readonly GamepadMonitor _gamepad = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _padTimer;
    private readonly string _defaultConfigPath;
    private readonly Dictionary<FrameworkElement, string> _pinMap = new();
    private ControllerOverlayWindow? _overlay;
    private bool _syncingUi;

    private static readonly SolidColorBrush LimeBrush = new(Color.FromRgb(0xA3, 0xFF, 0x12));
    private static readonly SolidColorBrush CyanBrush = new(Color.FromRgb(0x00, 0xE5, 0xFF));
    private static readonly SolidColorBrush AmberBrush = new(Color.FromRgb(0xFF, 0xB0, 0x20));
    private static readonly SolidColorBrush RedBrush = new(Color.FromRgb(0xFF, 0x4D, 0x4F));

    public MainWindow()
    {
        InitializeComponent();
        _defaultConfigPath = Path.Combine(AppContext.BaseDirectory, "trainer_config.json");
        _config = TrainerConfig.LoadFrom(_defaultConfigPath);
        _engine = new TrainerEngine(_config);

        RegisterPinnableControls();
        SyncUiFromConfig();
        ApplyAlwaysOnTopUi();
        RefreshLocationsList();

        // 30 Hz UI telemetry refresh
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        // 60 Hz responsive controller overlay & preview polling
        _padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _padTimer.Tick += PadTimer_Tick;
        _padTimer.Start();
    }

    private void RegisterPinnableControls()
    {
        void Bind(FrameworkElement el, string key)
        {
            _pinMap[el] = key;
            el.PreviewMouseRightButtonUp += Pinnable_RightClick;
            el.ToolTip = "Right-click to PIN / UNPIN (cyan tick = protected from Restore All Vanilla)";
        }

        // CheckBoxes
        Bind(ChkContinuousAccel, "ContinuousAcceleration");
        Bind(ChkSpeedLimiter, "MaxSpeedLimiterEnabled");
        Bind(ChkNoFallDamage, "NoFallDamage");
        Bind(ChkNoBail, "NoBail");
        Bind(ChkInfiniteAir, "InfiniteAirTimer");
        Bind(ChkLandingAssist, "LandingAssist");
        Bind(ChkInfiniteHom, "InfiniteHomDuration");
        Bind(ChkSkate2Ragdoll, "Skate2Ragdoll");
        Bind(ChkFlyMode, "FlyMode");

        // Sliders (right-click slider or its value label to pin)
        Bind(SldSpeedMult, "SpeedMultiplier"); Bind(LblSpeedMult, "SpeedMultiplier");
        Bind(SldPushAccel, "PushAccelMultiplier"); Bind(LblPushAccel, "PushAccelMultiplier");
        Bind(SldFriction, "RollingFrictionMultiplier"); Bind(LblFriction, "RollingFrictionMultiplier");
        Bind(SldMomentum, "MomentumRetention"); Bind(LblMomentum, "MomentumRetention");
        Bind(SldGravity, "GravityMultiplier"); Bind(LblGravity, "GravityMultiplier");
        Bind(SldOllie, "OllieHeightMultiplier"); Bind(LblOllie, "OllieHeightMultiplier");
        Bind(SldSpin, "SpinSpeedMultiplier"); Bind(LblSpin, "SpinSpeedMultiplier");
        Bind(SldGrindFriction, "GrindFrictionMultiplier"); Bind(LblGrindFriction, "GrindFrictionMultiplier");
        Bind(SldPump, "PumpStrengthMultiplier"); Bind(LblPump, "PumpStrengthMultiplier");
        Bind(SldRunSpeed, "RunSpeedMultiplier"); Bind(LblRunSpeed, "RunSpeedMultiplier");
        Bind(SldRagdollGrav, "RagdollGravityMultiplier"); Bind(LblRagdollGrav, "RagdollGravityMultiplier");
        Bind(SldRagdollCtrl, "RagdollControlMultiplier"); Bind(LblRagdollCtrl, "RagdollControlMultiplier");
        Bind(SldRagdollStiff, "RagdollStiffnessMultiplier"); Bind(LblRagdollStiff, "RagdollStiffnessMultiplier");
    }

    private void Pinnable_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement el && _pinMap.TryGetValue(el, out string? key))
        {
            _config.TogglePin(key);
            RefreshPinVisuals();
            UpdateSliderLabels();
            try { _config.SaveTo(_defaultConfigPath); } catch { }
            e.Handled = true;
        }
    }

    private void RefreshPinVisuals()
    {
        foreach (var kv in _pinMap)
        {
            if (kv.Key is CheckBox cb)
            {
                cb.Tag = _config.IsPinned(kv.Value) ? "Pinned" : null;
            }
        }
    }

    private void ApplyAlwaysOnTopUi()
    {
        Topmost = _config.AlwaysOnTop;
        BtnAlwaysOnTop.Content = _config.AlwaysOnTop ? "ALWAYS ON TOP: ON" : "ALWAYS ON TOP: OFF";
        BtnAlwaysOnTop.Foreground = _config.AlwaysOnTop ? CyanBrush : Brushes.White;
        BtnAlwaysOnTop.BorderBrush = _config.AlwaysOnTop ? CyanBrush : (Brush)FindResource("BorderSubtleBrush");
        _syncingUi = true;
        ChkAlwaysOnTop.IsChecked = _config.AlwaysOnTop;
        _syncingUi = false;
    }

    private void SyncUiFromConfig()
    {
        _syncingUi = true;
        try
        {
            SldSpeedMult.Value = _config.SpeedMultiplier;
            SldPushAccel.Value = _config.PushAccelMultiplier;
            SldFriction.Value = _config.RollingFrictionMultiplier;
            SldMomentum.Value = _config.MomentumRetention * 100.0;
            ChkContinuousAccel.IsChecked = _config.ContinuousAcceleration;
            ChkSpeedLimiter.IsChecked = _config.MaxSpeedLimiterEnabled;
            SldSpeedLimit.Value = _config.MaxSpeedLimitKmh;
            SldBoostKmh.Value = _config.InstantBoostKmh;

            SldGravity.Value = _config.GravityMultiplier;
            SldOllie.Value = _config.OllieHeightMultiplier;
            SldSpin.Value = _config.SpinSpeedMultiplier;
            SldGrindFriction.Value = _config.GrindFrictionMultiplier;
            SldPump.Value = _config.PumpStrengthMultiplier;
            SldRunSpeed.Value = _config.RunSpeedMultiplier;
            ChkNoFallDamage.IsChecked = _config.NoFallDamage;
            ChkNoBail.IsChecked = _config.NoBail;
            ChkInfiniteAir.IsChecked = _config.InfiniteAirTimer;
            ChkLandingAssist.IsChecked = _config.LandingAssist;

            ChkInfiniteHom.IsChecked = _config.InfiniteHomDuration;
            ChkSkate2Ragdoll.IsChecked = _config.Skate2Ragdoll;
            SldRagdollLaunch.Value = _config.RagdollLaunchStrength;
            SldRagdollGrav.Value = _config.RagdollGravityMultiplier;
            SldRagdollCtrl.Value = _config.RagdollControlMultiplier;
            SldRagdollStiff.Value = _config.RagdollStiffnessMultiplier;

            SldJumpForce.Value = _config.JumpForce;
            ChkFlyMode.IsChecked = _config.FlyMode;
            SldFlySpeed.Value = _config.FlySpeed;

            ChkAutoAttach.IsChecked = _config.AutoAttach;
            ChkAlwaysOnTop.IsChecked = _config.AlwaysOnTop;
            ChkTrickTrail.IsChecked = _config.OverlayShowTrail;
            SldOverlayOpacity.Value = _config.OverlayOpacity;
            CmbControllerStyle.SelectedIndex = _config.ControllerStyle == "PlayStation" ? 1 : 0;

            RefreshHotkeyButtons();
            RefreshPinVisuals();
            UpdateSliderLabels();
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void SetLabel(TextBlock lbl, string text, string? pinKey = null)
    {
        bool pinned = pinKey != null && _config.IsPinned(pinKey);
        lbl.Text = pinned ? $"{text}  [PINNED]" : text;
        lbl.Foreground = pinned ? CyanBrush : LimeBrush;
    }

    private void UpdateSliderLabels()
    {
        SetLabel(LblSpeedMult, $"{_config.SpeedMultiplier:F2}x ({_config.SpeedMultiplier * 30.6f:F1} km/h)", "SpeedMultiplier");
        SetLabel(LblPushAccel, $"{_config.PushAccelMultiplier:F2}x", "PushAccelMultiplier");
        SetLabel(LblFriction, $"{_config.RollingFrictionMultiplier:F2}x", "RollingFrictionMultiplier");
        SetLabel(LblMomentum, $"{_config.MomentumRetention * 100f:F0}%", "MomentumRetention");
        SetLabel(LblSpeedLimit, $"{_config.MaxSpeedLimitKmh:F0} km/h");
        SetLabel(LblBoostKmh, $"{_config.InstantBoostKmh:F0} km/h");

        SetLabel(LblGravity, $"{_config.GravityMultiplier:F2}x ({-9.8f * _config.GravityMultiplier:F1} m/s²)", "GravityMultiplier");
        SetLabel(LblOllie, $"{_config.OllieHeightMultiplier:F2}x", "OllieHeightMultiplier");
        SetLabel(LblSpin, $"{_config.SpinSpeedMultiplier:F2}x", "SpinSpeedMultiplier");
        SetLabel(LblGrindFriction, $"{_config.GrindFrictionMultiplier:F2}x", "GrindFrictionMultiplier");
        SetLabel(LblPump, $"{_config.PumpStrengthMultiplier:F2}x", "PumpStrengthMultiplier");
        SetLabel(LblRunSpeed, $"{_config.RunSpeedMultiplier:F2}x", "RunSpeedMultiplier");

        SetLabel(LblRagdollLaunch, $"{_config.RagdollLaunchStrength:F1} m/s");
        SetLabel(LblRagdollGrav, $"{_config.RagdollGravityMultiplier:F2}x", "RagdollGravityMultiplier");
        SetLabel(LblRagdollCtrl, $"{_config.RagdollControlMultiplier:F2}x", "RagdollControlMultiplier");
        SetLabel(LblRagdollStiff, $"{_config.RagdollStiffnessMultiplier:F2}x", "RagdollStiffnessMultiplier");

        SetLabel(LblJumpForce, $"{_config.JumpForce:F1} m/s");
        SetLabel(LblFlySpeed, $"{_config.FlySpeed:F1} m/s");
        SetLabel(LblOverlayOpacity, $"{_config.OverlayOpacity * 100:F0}%");
    }

    private void PadTimer_Tick(object? sender, EventArgs e)
    {
        var t = _engine.Latest;
        var pad = _gamepad.Poll(_config.ControllerStyle);

        if (_overlay != null && _overlay.IsVisible)
        {
            _overlay.Opacity = _config.OverlayOpacity;
            _overlay.UpdateState(pad, _gamepad.RightStickTrail, _config.OverlayShowTrail, _config.ControllerStyle, t.TravelSpeedKmh);
        }

        if (Page6.Visibility == Visibility.Visible)
        {
            TxtPadDevice.Text = pad.Connected ? $"CONNECTED: {pad.DeviceLabel}" : "NO CONTROLLER DETECTED";
            TxtPadDevice.Foreground = pad.Connected ? LimeBrush : RedBrush;

            Canvas.SetLeft(PrevDotLS, 33 + pad.LeftX * 30);
            Canvas.SetTop(PrevDotLS, 33 - pad.LeftY * 30);
            Canvas.SetLeft(PrevDotRS, 33 + pad.RightX * 30);
            Canvas.SetTop(PrevDotRS, 33 - pad.RightY * 30);

            if (_config.OverlayShowTrail)
            {
                var pts = new PointCollection();
                foreach (var p in _gamepad.RightStickTrail)
                    pts.Add(new Point(40 + p.X * 30, 40 - p.Y * 30));
                PrevTrailRS.Points = pts;
            }
            else
            {
                PrevTrailRS.Points.Clear();
            }

            TxtPrevTriggers.Text = $"L2 / LT: {pad.LeftTrigger * 100:F0}%   •   R2 / RT: {pad.RightTrigger * 100:F0}%";
            var pressed = new List<string>();
            bool ps = _config.ControllerStyle == "PlayStation";
            if ((pad.Buttons & GamepadMonitor.A) != 0) pressed.Add(ps ? "Cross" : "A");
            if ((pad.Buttons & GamepadMonitor.B) != 0) pressed.Add(ps ? "Circle" : "B");
            if ((pad.Buttons & GamepadMonitor.X) != 0) pressed.Add(ps ? "Square" : "X");
            if ((pad.Buttons & GamepadMonitor.Y) != 0) pressed.Add(ps ? "Triangle" : "Y");
            if ((pad.Buttons & GamepadMonitor.LB) != 0) pressed.Add(ps ? "L1" : "LB");
            if ((pad.Buttons & GamepadMonitor.RB) != 0) pressed.Add(ps ? "R1" : "RB");
            if ((pad.Buttons & GamepadMonitor.DPAD_UP) != 0) pressed.Add("D-Up");
            if ((pad.Buttons & GamepadMonitor.DPAD_DOWN) != 0) pressed.Add("D-Down");
            if ((pad.Buttons & GamepadMonitor.DPAD_LEFT) != 0) pressed.Add("D-Left");
            if ((pad.Buttons & GamepadMonitor.DPAD_RIGHT) != 0) pressed.Add("D-Right");
            if ((pad.Buttons & GamepadMonitor.LTHUMB) != 0) pressed.Add("L3");
            if ((pad.Buttons & GamepadMonitor.RTHUMB) != 0) pressed.Add("R3");
            TxtPrevButtons.Text = pressed.Count > 0 ? $"Pressed: {string.Join(" + ", pressed)}" : "Pressed: None";
        }
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        var t = _engine.Latest;

        if (t.PhysicsReady)
        {
            DotConn.Fill = LimeBrush;
            TxtConnShort.Text = $"CONNECTED (PID {t.Pid})";
            TxtConnShort.Foreground = LimeBrush;
        }
        else if (t.Attached)
        {
            DotConn.Fill = AmberBrush;
            TxtConnShort.Text = $"ATTACHED (PID {t.Pid})";
            TxtConnShort.Foreground = AmberBrush;
        }
        else
        {
            DotConn.Fill = RedBrush;
            TxtConnShort.Text = "DISCONNECTED";
            TxtConnShort.Foreground = RedBrush;
        }

        TxtSpeedSidebar.Text = $"{t.TravelSpeedKmh:F1} km/h";
        TxtStateSidebar.Text = t.PhysicsReady ? t.StateName : t.StatusText;

        TxtDashSpeedKmh.Text = $"{t.TravelSpeedKmh:F1} km/h";
        TxtDashSpeedMps.Text = $"{t.TravelSpeedMps:F2} m/s  (body {t.BodySpeedMps:F2} m/s)";
        TxtDashPeakKmh.Text = $"{t.PeakSpeedKmh:F1} km/h";
        TxtDashState.Text = t.PhysicsReady ? $"{t.StateName} ({t.StateId})" : "Not in Gameplay";
        TxtDashPos.Text = $"X: {t.PosX,7:F1}   Y: {t.PosY,6:F1}   Z: {t.PosZ,7:F1}";
        TxtDashConnDetail.Text = t.StatusText;
        TxtDashModifiers.Text = t.ActiveModifiers.Count > 0
            ? string.Join("  •  ", t.ActiveModifiers)
            : "None (Vanilla Stock)";

        if (Page6.Visibility == Visibility.Visible)
        {
            LstInputHistory.ItemsSource = null;
            LstInputHistory.ItemsSource = _gamepad.InputHistory;
        }

        if (Page8.Visibility == Visibility.Visible)
        {
            if (t.Chain != null)
            {
                var c = t.Chain;
                TxtDiagChain.Text =
                    $"PID={t.Pid}  Writes={t.TotalWrites}  Pinned={_config.PinnedKeys.Count}\n" +
                    $"world=0x{c.World:X8}  mgr=0x{c.Manager:X8}  actor=0x{c.Actor:X8}  comp=0x{c.Component:X8}\n" +
                    $"bundle=0x{c.Bundle:X8}  holder=0x{c.Holder:X8}  body=0x{c.Body:X8}  solver=0x{c.Solver:X8}  state=0x{c.State:X8}\n" +
                    $"tmgr=0x{c.TuningManager:X8}  push_rec=0x{c.PushRec:X8}  mode_rec=0x{c.ModeRec:X8}  bin_base=0x{c.BinBase:X8}\n" +
                    $"cached_push=0x{c.CachedPushPtr:X8}  wipeout=0x{c.WipeoutRec:X8}  gravity_ptr=0x{c.GravityPtr:X8}";
            }
            else
            {
                TxtDiagChain.Text = t.StatusText;
            }
            TxtDiagLog.Text = string.Join(Environment.NewLine, _engine.GetLogsSnapshot());
            TxtDiagLog.ScrollToEnd();
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (Page0 == null) return;
        var pages = new[] { Page0, Page1, Page2, Page3, Page4, Page5, Page6, Page7, Page8 };
        if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int idx))
        {
            for (int i = 0; i < pages.Length; i++)
            {
                if (i == idx)
                {
                    var page = pages[i];
                    page.Visibility = Visibility.Visible;
                    AnimatePageIn(page);
                }
                else
                {
                    pages[i].Visibility = Visibility.Collapsed;
                }
            }
        }
    }

    private static void AnimatePageIn(UIElement page)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(185);

        var fade = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
        page.BeginAnimation(OpacityProperty, fade);

        var tt = new TranslateTransform(0, 14);
        page.RenderTransform = tt;
        var slide = new DoubleAnimation(14.0, 0.0, dur) { EasingFunction = ease };
        tt.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void TuningSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || _config == null) return;
        _config.SpeedMultiplier = (float)SldSpeedMult.Value;
        _config.PushAccelMultiplier = (float)SldPushAccel.Value;
        _config.RollingFrictionMultiplier = (float)SldFriction.Value;
        _config.MomentumRetention = (float)(SldMomentum.Value / 100.0);
        _config.MaxSpeedLimitKmh = (float)SldSpeedLimit.Value;
        _config.InstantBoostKmh = (float)SldBoostKmh.Value;

        _config.GravityMultiplier = (float)SldGravity.Value;
        _config.OllieHeightMultiplier = (float)SldOllie.Value;
        _config.SpinSpeedMultiplier = (float)SldSpin.Value;
        _config.GrindFrictionMultiplier = (float)SldGrindFriction.Value;
        _config.PumpStrengthMultiplier = (float)SldPump.Value;
        _config.RunSpeedMultiplier = (float)SldRunSpeed.Value;

        _config.RagdollLaunchStrength = (float)SldRagdollLaunch.Value;
        _config.RagdollGravityMultiplier = (float)SldRagdollGrav.Value;
        _config.RagdollControlMultiplier = (float)SldRagdollCtrl.Value;
        _config.RagdollStiffnessMultiplier = (float)SldRagdollStiff.Value;

        _config.JumpForce = (float)SldJumpForce.Value;
        _config.FlySpeed = (float)SldFlySpeed.Value;

        UpdateSliderLabels();
        _engine.MarkDirty();
    }

    private void TuningCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _config == null) return;
        _config.ContinuousAcceleration = ChkContinuousAccel.IsChecked == true;
        _config.MaxSpeedLimiterEnabled = ChkSpeedLimiter.IsChecked == true;
        _config.NoFallDamage = ChkNoFallDamage.IsChecked == true;
        _config.NoBail = ChkNoBail.IsChecked == true;
        _config.InfiniteAirTimer = ChkInfiniteAir.IsChecked == true;
        _config.LandingAssist = ChkLandingAssist.IsChecked == true;
        _config.InfiniteHomDuration = ChkInfiniteHom.IsChecked == true;
        _config.Skate2Ragdoll = ChkSkate2Ragdoll.IsChecked == true;
        _config.FlyMode = ChkFlyMode.IsChecked == true;
        _config.AutoAttach = ChkAutoAttach.IsChecked == true;
        _config.OverlayShowTrail = ChkTrickTrail.IsChecked == true;
        _engine.MarkDirty();
    }

    private void BtnAlwaysOnTop_Click(object sender, RoutedEventArgs e)
    {
        _config.AlwaysOnTop = !_config.AlwaysOnTop;
        ApplyAlwaysOnTopUi();
        try { _config.SaveTo(_defaultConfigPath); } catch { }
    }

    private void ChkAlwaysOnTop_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _config == null) return;
        _config.AlwaysOnTop = ChkAlwaysOnTop.IsChecked == true;
        ApplyAlwaysOnTopUi();
        try { _config.SaveTo(_defaultConfigPath); } catch { }
    }

    private void BtnSpeedPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && float.TryParse(b.Tag?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out float m))
            SldSpeedMult.Value = m;
    }

    private void BtnMegaOllie_Click(object sender, RoutedEventArgs e) => SldOllie.Value = 3.0;
    private void BtnBoost_Click(object sender, RoutedEventArgs e) => _engine.RequestInstantBoost();
    private void BtnStop_Click(object sender, RoutedEventArgs e) => _engine.RequestInstantStop();
    private void BtnJump_Click(object sender, RoutedEventArgs e) => _engine.RequestJumpImpulse();
    private void BtnTriggerHom_Click(object sender, RoutedEventArgs e) => _engine.RequestTriggerHom();
    private void BtnLaunchRagdoll_Click(object sender, RoutedEventArgs e) => _engine.RequestLaunchRagdoll();
    private void BtnResetPeak_Click(object sender, RoutedEventArgs e) => _engine.ResetPeakSpeed();

    private void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
    {
        _engine.RequestRestoreAll();
        _config.ResetModifiersToVanilla(respectPins: true);
        SyncUiFromConfig();
    }

    private void RefreshLocationsList()
    {
        LstLocations.Items.Clear();
        foreach (var loc in _config.SavedLocations)
            LstLocations.Items.Add($"{loc.Name}   ({loc.X:F1}, {loc.Y:F1}, {loc.Z:F1})");
    }

    private void BtnSaveLocation_Click(object sender, RoutedEventArgs e)
    {
        var t = _engine.Latest;
        if (!t.PhysicsReady) { MessageBox.Show("Enter offline Free Skate first.", "Skate 3 Trainer"); return; }
        string name = string.IsNullOrWhiteSpace(TxtMarkerName.Text) ? $"Spot {_config.SavedLocations.Count + 1}" : TxtMarkerName.Text.Trim();
        _config.SavedLocations.Add(new SavedLocation { Name = name, X = t.PosX, Y = t.PosY, Z = t.PosZ });
        TxtMarkerName.Text = $"Spot {_config.SavedLocations.Count + 1}";
        RefreshLocationsList();
        _config.SaveTo(_defaultConfigPath);
    }

    private void BtnTeleport_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstLocations.SelectedIndex;
        if (idx >= 0 && idx < _config.SavedLocations.Count)
            _engine.RequestTeleport(_config.SavedLocations[idx]);
    }

    private void BtnDeleteLocation_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstLocations.SelectedIndex;
        if (idx >= 0 && idx < _config.SavedLocations.Count)
        {
            _config.SavedLocations.RemoveAt(idx);
            RefreshLocationsList();
            _config.SaveTo(_defaultConfigPath);
        }
    }

    private void BtnToggleOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay == null)
        {
            _overlay = new ControllerOverlayWindow { Opacity = _config.OverlayOpacity };
            _overlay.Show();
            BtnToggleOverlay.Content = "HIDE DETACHABLE OVERLAY";
        }
        else if (_overlay.IsVisible)
        {
            _overlay.Hide();
            BtnToggleOverlay.Content = "SHOW DETACHABLE OVERLAY";
        }
        else
        {
            _overlay.Show();
            BtnToggleOverlay.Content = "HIDE DETACHABLE OVERLAY";
        }
    }

    private void CmbControllerStyle_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _config == null) return;
        _config.ControllerStyle = CmbControllerStyle.SelectedIndex == 1 ? "PlayStation" : "Xbox";
    }

    private void SldOverlayOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingUi || _config == null) return;
        _config.OverlayOpacity = SldOverlayOpacity.Value;
        LblOverlayOpacity.Text = $"{_config.OverlayOpacity * 100:F0}%";
    }

    private void BtnOverlayPos_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay == null) BtnToggleOverlay_Click(sender, e);
        if (_overlay == null) return;
        var wa = SystemParameters.WorkArea;
        string tag = (sender as Button)?.Tag?.ToString() ?? "TL";
        _overlay.Left = tag.EndsWith('R') ? wa.Right - _overlay.Width - 24 : wa.Left + 24;
        _overlay.Top = tag.StartsWith('B') ? wa.Bottom - _overlay.Height - 24 : wa.Top + 24;
    }

    // ---- Hotkey rebinding ----

    private string? _rebindAction;

    private static readonly string[] HotkeyActions = { "Boost", "Stop", "Jump", "Hom", "Restore" };

    private int GetHotkey(string action) => action switch
    {
        "Boost" => _config.HotkeyBoost,
        "Stop" => _config.HotkeyInstantStop,
        "Jump" => _config.HotkeyJumpImpulse,
        "Hom" => _config.HotkeyTriggerHom,
        _ => _config.HotkeyRestoreAll,
    };

    private void SetHotkey(string action, int vk)
    {
        switch (action)
        {
            case "Boost": _config.HotkeyBoost = vk; break;
            case "Stop": _config.HotkeyInstantStop = vk; break;
            case "Jump": _config.HotkeyJumpImpulse = vk; break;
            case "Hom": _config.HotkeyTriggerHom = vk; break;
            default: _config.HotkeyRestoreAll = vk; break;
        }
    }

    private Button HotkeyButton(string action) => action switch
    {
        "Boost" => TxtHkBoost,
        "Stop" => TxtHkStop,
        "Jump" => TxtHkJump,
        "Hom" => TxtHkHom,
        _ => TxtHkRestore,
    };

    private void RefreshHotkeyButtons()
    {
        foreach (var a in HotkeyActions)
        {
            var b = HotkeyButton(a);
            b.Content = a == _rebindAction ? "Press a key..." : TrainerConfig.KeyName(GetHotkey(a));
            b.Foreground = a == _rebindAction ? AmberBrush : LimeBrush;
        }
    }

    private void BtnRebind_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string action }) return;
        if (_rebindAction == action) { EndRebind("Cancelled."); return; }
        if (_rebindAction == null) PreviewKeyDown += Rebind_PreviewKeyDown;
        _rebindAction = action;
        TxtHkStatus.Text = "Waiting for a key (Esc to cancel)...";
        RefreshHotkeyButtons();
        // Keep keyboard focus inside this window (with no focused element WPF delivers no key
        // events at all). Rebind_PreviewKeyDown tunnels from the window first and marks every
        // key handled, so Space/Enter can't re-click the focused button.
        ((Button)sender).Focus();
        Activate();
    }

    private void Rebind_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_rebindAction == null) return;
        e.Handled = true;

        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key
        };

        if (key == Key.Escape) { EndRebind("Cancelled."); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            TxtHkStatus.Text = "Modifier keys can't be hotkeys - pick another key.";
            return;
        }

        int vk = key is Key.Back or Key.Delete ? 0 : KeyInterop.VirtualKeyFromKey(key);
        string action = _rebindAction;
        int old = GetHotkey(action);
        string msg = vk == 0 ? "Hotkey unbound." : $"Bound to {TrainerConfig.KeyName(vk)}.";

        // Swap with any other action that already uses this key
        if (vk != 0)
        {
            foreach (var other in HotkeyActions)
            {
                if (other != action && GetHotkey(other) == vk)
                {
                    SetHotkey(other, old);
                    msg += $" Swapped with another action (now {TrainerConfig.KeyName(old)}).";
                }
            }
            if (vk is 0x25 or 0x26 or 0x27 or 0x28 or 0x20)
                msg += " Note: arrows/Space also steer Fly Mode.";
        }

        SetHotkey(action, vk);
        EndRebind(msg);
        try { _config.SaveTo(_defaultConfigPath); } catch { }
    }

    private void EndRebind(string status)
    {
        if (_rebindAction != null) PreviewKeyDown -= Rebind_PreviewKeyDown;
        _rebindAction = null;
        TxtHkStatus.Text = status;
        RefreshHotkeyButtons();
    }

    private void BtnResetHotkeys_Click(object sender, RoutedEventArgs e)
    {
        _config.ResetHotkeysToDefaults();
        EndRebind("Hotkeys reset to F5-F9.");
        try { _config.SaveTo(_defaultConfigPath); } catch { }
    }

    private void BtnSavePreset_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Trainer Preset (*.json)|*.json", FileName = "skate3_preset.json" };
        if (dlg.ShowDialog() == true) _config.SaveTo(dlg.FileName);
    }

    private void BtnLoadPreset_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Trainer Preset (*.json)|*.json" };
        if (dlg.ShowDialog() == true)
        {
            var loaded = TrainerConfig.LoadFrom(dlg.FileName);
            // Copy into the shared config instead of handing the engine a separate object:
            // otherwise the engine kept reading the preset and later slider changes never reached it.
            _config.SpeedMultiplier = loaded.SpeedMultiplier;
            _config.PushAccelMultiplier = loaded.PushAccelMultiplier;
            _config.RollingFrictionMultiplier = loaded.RollingFrictionMultiplier;
            _config.MomentumRetention = loaded.MomentumRetention;
            _config.ContinuousAcceleration = loaded.ContinuousAcceleration;
            _config.MaxSpeedLimiterEnabled = loaded.MaxSpeedLimiterEnabled;
            _config.MaxSpeedLimitKmh = loaded.MaxSpeedLimitKmh;
            _config.InstantBoostKmh = loaded.InstantBoostKmh;
            _config.GravityMultiplier = loaded.GravityMultiplier;
            _config.OllieHeightMultiplier = loaded.OllieHeightMultiplier;
            _config.SpinSpeedMultiplier = loaded.SpinSpeedMultiplier;
            _config.GrindFrictionMultiplier = loaded.GrindFrictionMultiplier;
            _config.PumpStrengthMultiplier = loaded.PumpStrengthMultiplier;
            _config.RunSpeedMultiplier = loaded.RunSpeedMultiplier;
            _config.LandingAssist = loaded.LandingAssist;
            _config.NoFallDamage = loaded.NoFallDamage;
            _config.NoBail = loaded.NoBail;
            _config.InfiniteAirTimer = loaded.InfiniteAirTimer;
            _config.InfiniteHomDuration = loaded.InfiniteHomDuration;
            _config.RagdollGravityMultiplier = loaded.RagdollGravityMultiplier;
            _config.RagdollLaunchStrength = loaded.RagdollLaunchStrength;
            _config.RagdollControlMultiplier = loaded.RagdollControlMultiplier;
            _config.RagdollStiffnessMultiplier = loaded.RagdollStiffnessMultiplier;
            _config.Skate2Ragdoll = loaded.Skate2Ragdoll;
            _config.PinnedKeys = new HashSet<string>(loaded.PinnedKeys);
            SyncUiFromConfig();
            _engine.MarkDirty();
        }
    }

    private void BtnExportLog_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Text Log (*.txt)|*.txt", FileName = $"skate3_trainer_diag_{DateTime.Now:yyyyMMdd_HHmmss}.txt" };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, _engine.ExportDiagnosticsReport());
            MessageBox.Show($"Diagnostic report saved to:\n{dlg.FileName}", "Export Complete");
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _uiTimer.Stop();
        _padTimer.Stop();
        try { _config.SaveTo(_defaultConfigPath); } catch { }
        try { _overlay?.Close(); } catch { }
        _engine.Dispose();
    }
}
