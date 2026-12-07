using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Skate3LiveTrainer.Core;

namespace Skate3LiveTrainer.UI;

public partial class ControllerOverlayWindow : Window
{
    private static readonly SolidColorBrush ActiveBrush = new(Color.FromRgb(0xA3, 0xFF, 0x12));
    private static readonly SolidColorBrush IdleBrush = new(Color.FromRgb(0x23, 0x28, 0x32));
    private static readonly SolidColorBrush DarkText = new(Color.FromRgb(0x10, 0x12, 0x16));
    private static readonly SolidColorBrush LightText = new(Color.FromRgb(0xF0, 0xF3, 0xF8));

    public ControllerOverlayWindow()
    {
        InitializeComponent();
        Left = 36;
        Top = 36;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    public void UpdateState(GamepadSnapshot snap, IEnumerable<(float X, float Y)> trail, bool showTrail, string style, float speedKmh)
    {
        bool ps = style == "PlayStation";
        LblA.Text = ps ? "✕" : "A";
        LblB.Text = ps ? "○" : "B";
        LblX.Text = ps ? "□" : "X";
        LblY.Text = ps ? "△" : "Y";
        LblLB.Text = ps ? "L1" : "LB";
        LblRB.Text = ps ? "R1" : "RB";

        TxtHeader.Text = snap.Connected ? snap.DeviceLabel : "NO CONTROLLER";
        TxtSpeedMini.Text = $"{speedKmh:F1} km/h";

        Canvas.SetLeft(DotLS, 31 + snap.LeftX * 29);
        Canvas.SetTop(DotLS, 31 - snap.LeftY * 29);
        Canvas.SetLeft(DotRS, 31 + snap.RightX * 29);
        Canvas.SetTop(DotRS, 31 - snap.RightY * 29);

        BarLT.Width = Math.Clamp(snap.LeftTrigger * 42, 0, 42);
        BarRT.Width = Math.Clamp(snap.RightTrigger * 42, 0, 42);

        SetBtn(BtnA, LblA, (snap.Buttons & GamepadMonitor.A) != 0);
        SetBtn(BtnB, LblB, (snap.Buttons & GamepadMonitor.B) != 0);
        SetBtn(BtnX, LblX, (snap.Buttons & GamepadMonitor.X) != 0);
        SetBtn(BtnY, LblY, (snap.Buttons & GamepadMonitor.Y) != 0);
        SetBtn(BtnLB, LblLB, (snap.Buttons & GamepadMonitor.LB) != 0);
        SetBtn(BtnRB, LblRB, (snap.Buttons & GamepadMonitor.RB) != 0);

        if (showTrail)
        {
            var pts = new PointCollection();
            foreach (var p in trail)
                pts.Add(new Point(38 + p.X * 29, 38 - p.Y * 29));
            TrailRS.Points = pts;
        }
        else
        {
            TrailRS.Points.Clear();
        }
    }

    private static void SetBtn(Border b, TextBlock lbl, bool active)
    {
        b.Background = active ? ActiveBrush : IdleBrush;
        lbl.Foreground = active ? DarkText : LightText;
    }
}
