using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using NordBuds.Core;

namespace NordBuds.Tray;

public partial class FlyoutWindow : Window
{
    private readonly BudsHost _host;
    private readonly List<(ComboBox Box, Side Side, TapGesture Gesture)> _taps = [];
    private bool _updating, _busy, _ringing;
    private DateTime _hiddenAt;

    public FlyoutWindow(BudsHost host)
    {
        _host = host;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        BuildTapRows();
        ApplyTheme();
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle())!;
        source.AddHook(OnMessage);
        RegisterHotkeys(source.Handle);
        _host.Changed += () => Dispatcher.BeginInvoke(Render);
        Deactivated += (_, _) => { Hide(); _hiddenAt = DateTime.UtcNow; };
        SizeChanged += (_, _) => Place();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        BassSlider.PreviewKeyUp += (_, _) => CommitBass();
        Render();
    }

    // ---- showing -----------------------------------------------------------

    public void Toggle()
    {
        // Clicking the tray icon deactivates the flyout first; do not reopen it on the same click.
        if (IsVisible || DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(250)) Hide();
        else ShowNearTray();
    }

    public void ShowNearTray()
    {
        ApplyTheme();
        Message.Visibility = Visibility.Collapsed;
        Render();
        Show();
        Place();
        Activate();
    }

    private void Place()
    {
        Left = SystemParameters.WorkArea.Right - ActualWidth - 2;
        Top = Math.Max(SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Bottom - ActualHeight - 2);
    }

    private void ApplyTheme()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var light = k?.GetValue("AppsUseLightTheme") is 1;
        void Set(string key, string dark, string lightColor) =>
            Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? lightColor : dark));
        Set("Window", "#1F2124", "#FAFAFA");
        Set("Card", "#2B2E33", "#ECEDEF");
        Set("Hover", "#3A3E44", "#DDDFE3");
        Set("Track", "#42464D", "#CDD0D5");
        Set("Text", "#F2F3F5", "#1B1D20");
        Set("Muted", "#A6ABB3", "#5C626B");
        Set("Accent", "#2F6FDE", "#2F6FDE");
        Set("Warn", "#FF9B8A", "#B3261E");
    }

    // ---- rendering what the buds report -------------------------------------

    private void Render()
    {
        var client = _host.Client;
        Body.Visibility = client is null ? Visibility.Collapsed : Visibility.Visible;
        Offline.Visibility = client is null ? Visibility.Visible : Visibility.Collapsed;
        Offline.Text = _host.Status;
        if (client is null) { Firmware.Text = ""; return; }
        if (_busy) return;

        var s = client.State;
        _updating = true;
        Title_.Text = client.DeviceName;
        Firmware.Text = s.Firmware.Length > 0 ? $"Firmware {s.Firmware}" : "";
        ShowBattery(s, Side.Left, LeftLevel, LeftWear);
        ShowBattery(s, Side.Right, RightLevel, RightWear);
        ShowBattery(s, Side.Case, CaseLevel, CaseNote);

        var nc = s.Anc.IsNoiseCancelling();
        Select(ModeRow, nc ? "On" : s.Anc.ToString());
        Select(LevelRow, nc ? s.Anc.ToString() : "");
        LevelBox.Visibility = nc ? Visibility.Visible : Visibility.Collapsed;
        AncHeading.Text = s.Anc == AncMode.Smart && (s.SmartLevel is AncMode.Max or AncMode.Moderate or AncMode.Mild)
            ? $"Noise control (Smart is using {s.SmartLevel.ToString().ToLowerInvariant()})" : "Noise control";
        Select(EqRow, s.Eq.ToString());

        Switch(GameSwitch, s, Feature.GameMode);
        Switch(DualSwitch, s, Feature.DualConnection);
        Switch(WearSwitch, s, Feature.WearDetection);
        Switch(BassSwitch, s, Feature.BassWave);
        BassBox.Visibility = BassSwitch.IsChecked == true && s.BassMax > s.BassMin ? Visibility.Visible : Visibility.Collapsed;
        if (!BassSlider.IsMouseCaptureWithin)
        {
            (BassSlider.Minimum, BassSlider.Maximum, BassSlider.Value) = (s.BassMin, s.BassMax, s.BassLevel);
            BassValue.Text = Signed(s.BassLevel);
        }
        foreach (var (box, side, gesture) in _taps)
            if (!box.IsDropDownOpen) box.SelectedValue = s.GestureOf(side, gesture);
        _updating = false;
    }

    private static string Signed(int v) => v > 0 ? $"+{v}" : $"{v}";

    private static void ShowBattery(BudsState s, Side side, TextBlock level, TextBlock note)
    {
        var known = s.Battery.TryGetValue(side, out var b);
        level.Text = known ? $"{b!.Level}%" : "-";
        note.Text = known && b!.Charging ? "Charging"
            : side == Side.Case ? (known ? "" : "Lid closed")
            : s.InEar(side) ? "In ear" : "Out of ear";
    }

    private static void Select(UniformGrid row, string tag)
    {
        foreach (RadioButton r in row.Children) r.IsChecked = (string)r.Tag == tag;
    }

    private static void Switch(CheckBox box, BudsState s, Feature f)
    {
        box.Visibility = s.Features.TryGetValue(f, out var on) ? Visibility.Visible : Visibility.Collapsed;
        box.IsChecked = on;
    }

    private sealed record Choice(TapAction Action) { public override string ToString() => Action.Label(); }

    private void BuildTapRows()
    {
        TapGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(new TextBlock { Text = "Left" }, 0, 1);
        Cell(new TextBlock { Text = "Right" }, 0, 3);
        foreach (var (gesture, label) in new[] { (TapGesture.Single, "Single"), (TapGesture.Double, "Double"), (TapGesture.Triple, "Triple"), (TapGesture.LongHold, "Long hold") })
        {
            var row = TapGrid.RowDefinitions.Count;
            TapGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            Cell(new TextBlock { Text = label }, row, 0);
            foreach (var (side, column) in new[] { (Side.Left, 1), (Side.Right, 3) })
            {
                var box = new ComboBox
                {
                    Style = (Style)FindResource("Pick"), SelectedValuePath = nameof(Choice.Action),
                    ItemsSource = gesture.Options().Select(a => new Choice(a)).ToList(),
                };
                box.SelectionChanged += (_, _) =>
                {
                    if (!_updating && box.SelectedValue is TapAction a) Do(c => c.SetGestureAsync(side, gesture, a));
                };
                _taps.Add((box, side, gesture));
                Cell(box, row, column);
            }
        }

        void Cell(FrameworkElement e, int row, int column)
        {
            if (e is TextBlock t) { t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); t.VerticalAlignment = VerticalAlignment.Center; }
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            TapGrid.Children.Add(e);
        }
    }

    // ---- actions -------------------------------------------------------------

    /// <summary>Runs one change, then redraws from what the buds report, so a refused change snaps back.</summary>
    public async void Do(Func<BudsClient, Task> action)
    {
        if (_host.Client is not { } client || _busy) { Render(); return; }
        _busy = true;
        Message.Visibility = Visibility.Collapsed;
        try { await action(client); }
        catch (Exception e) when (e is BudsException or IOException)
        {
            Message.Text = e.Message;
            Message.Visibility = Visibility.Visible;
        }
        finally { _busy = false; Render(); }
    }

    // These follow the checked state, not clicks, so keyboard and screen-reader use works too.
    // Render sets the same state, which is what the _updating guard is for.
    private void OnMode(object sender, RoutedEventArgs e)
    {
        var mode = Enum.Parse<AncMode>((string)((FrameworkElement)sender).Tag);
        if (!_updating) Do(c => c.SetAncAsync(mode));
    }

    private void OnEq(object sender, RoutedEventArgs e)
    {
        var eq = Enum.Parse<Eq>((string)((FrameworkElement)sender).Tag);
        if (!_updating) Do(c => c.SetEqAsync(eq));
    }

    private void OnFeature(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        var box = (CheckBox)sender;
        var (feature, on) = (Enum.Parse<Feature>((string)box.Tag), box.IsChecked == true);
        Do(c => c.SetFeatureAsync(feature, on));
    }

    private void OnBassMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        BassValue.Text = Signed((int)e.NewValue);
        // Track clicks and the mouse wheel change the value without a drag.
        if (!_updating && Mouse.LeftButton == MouseButtonState.Released && !BassSlider.IsKeyboardFocusWithin) CommitBass();
    }

    private void OnBassDropped(object sender, DragCompletedEventArgs e) => CommitBass();

    private void CommitBass()
    {
        var level = (int)BassSlider.Value;
        if (!_updating && _host.Client is { } c && c.State.BassLevel != level) Do(x => x.SetBassLevelAsync(level));
    }

    private void OnTapToggle(object sender, RoutedEventArgs e) =>
        TapGrid.Visibility = TapToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnFind(object sender, RoutedEventArgs e) => Do(async c =>
    {
        if (!_ringing && (c.State.InEar(Side.Left) || c.State.InEar(Side.Right)))
            throw new BudsException("Take the earbuds out first. The ring is loud.");
        await c.FindAsync(!_ringing);
        _ringing = !_ringing;
        FindButton.Content = _ringing ? "Stop ringing" : "Ring earbuds";
    });

    // ---- global hotkeys --------------------------------------------------------

    private static readonly (int Id, uint Key, string Name, AncMode Mode)[] Keys =
    [
        (1, 0x31, "1 cancelling", AncMode.On), (2, 0x32, "2 off", AncMode.Off), (3, 0x33, "3 transparency", AncMode.Transparency),
    ];

    private void RegisterHotkeys(IntPtr handle)
    {
        const uint altCtrlNoRepeat = 0x1 | 0x2 | 0x4000;
        var ok = Keys.Where(k => RegisterHotKey(handle, k.Id, altCtrlNoRepeat, k.Key)).Select(k => k.Name).ToList();
        Hotkeys.Text = ok.Count > 0 ? $"Ctrl+Alt+ {string.Join("  |  ", ok)}" : "";
        Hotkeys.Visibility = ok.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && Keys.FirstOrDefault(k => k.Id == (int)wParam) is { Id: > 0 } key)
        {
            Do(c => c.SetAncAsync(key.Mode));
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
}
