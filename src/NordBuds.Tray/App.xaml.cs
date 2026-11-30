using System.Windows;
using Microsoft.Win32;
using NordBuds.Core;
using Forms = System.Windows.Forms;
using Gdi = System.Drawing;

namespace NordBuds.Tray;

public partial class App : Application
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly CancellationTokenSource _stop = new();
    private readonly BudsHost _host = new();
    private Mutex? _single;
    private Forms.NotifyIcon? _icon;
    private FlyoutWindow? _flyout;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "NordBudsTray", out var first);
        if (!first)
        {
            try { await Pipe.TryCallAsync(["show"]); } catch (Exception) { /* the other copy is closing */ }
            Shutdown();
            return;
        }

        _flyout = new FlyoutWindow(_host);
        _icon = new Forms.NotifyIcon { Visible = true, Text = "Nord Buds", ContextMenuStrip = BuildMenu() };
        _icon.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) _flyout.Toggle(); };
        _host.Changed += () => Dispatcher.BeginInvoke(UpdateIcon);
        UpdateIcon();
        _host.Start();
        _ = Pipe.ServeAsync(OnPipeAsync, _stop.Token);
        if (e.Args.Contains("--show")) _flyout.ShowNearTray();
    }

    private Task<string> OnPipeAsync(string[] args)
    {
        if (args is not ["show", ..]) return _host.RunAsync(args);
        Dispatcher.BeginInvoke(() => _flyout?.ShowNearTray());
        return Task.FromResult("");
    }

    private Forms.ContextMenuStrip BuildMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        void Mode(string text, AncMode m) => menu.Items.Add(text, null, (_, _) => _flyout?.Do(c => c.SetAncAsync(m)));
        menu.Items.Add("Open", null, (_, _) => _flyout?.ShowNearTray());
        menu.Items.Add(new Forms.ToolStripSeparator());
        Mode("Noise cancelling", AncMode.On);
        Mode("Off", AncMode.Off);
        Mode("Transparency", AncMode.Transparency);
        menu.Items.Add(new Forms.ToolStripSeparator());
        var startup = new Forms.ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = StartsWithWindows() };
        startup.CheckedChanged += (_, _) => SetStartup(startup.Checked);
        menu.Items.Add(startup);
        menu.Items.Add("Quit", null, (_, _) => Shutdown());
        return menu;
    }

    private static bool StartsWithWindows()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("NordBudsTray") is not null;
    }

    private static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("NordBudsTray", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("NordBudsTray", false);
    }

    private void UpdateIcon()
    {
        if (_icon is null) return;
        var s = _host.Client?.State;
        var buds = s is null ? [] : new[] { Side.Left, Side.Right }.Where(s.Battery.ContainsKey).Select(x => s.Battery[x].Level).ToArray();
        var text = s is null ? _host.Status : $"{s.Anc.Label()}\n{(buds.Length > 0 ? $"Battery {buds.Min()}%" : "Battery unknown")}";
        _icon.Text = text.Length > 63 ? text[..63] : text;
        var old = _icon.Icon;
        _icon.Icon = DrawIcon(s?.Anc ?? AncMode.Unknown, buds.Length > 0 ? buds.Min() : null);
        if (old is not null) { DestroyIcon(old.Handle); old.Dispose(); }
    }

    /// <summary>A ring filled to the lower battery level: solid centre = noise cancelling, hollow dot = transparency, empty = off.</summary>
    private static Gdi.Icon DrawIcon(AncMode mode, int? level)
    {
        using var bmp = new Gdi.Bitmap(32, 32);
        using var g = Gdi.Graphics.FromImage(bmp);
        g.SmoothingMode = Gdi.Drawing2D.SmoothingMode.AntiAlias;
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var fore = k?.GetValue("SystemUsesLightTheme") is 1 ? Gdi.Color.FromArgb(32, 32, 32) : Gdi.Color.White;
        var ring = level is < 20 ? Gdi.Color.FromArgb(232, 80, 70) : fore;
        using var faint = new Gdi.Pen(Gdi.Color.FromArgb(80, fore), 4);
        using var strong = new Gdi.Pen(ring, 4);
        var box = new Gdi.Rectangle(3, 3, 26, 26);
        g.DrawEllipse(faint, box);
        if (level is { } l) g.DrawArc(strong, box, -90, 3.6f * l);
        using var fill = new Gdi.SolidBrush(fore);
        using var thin = new Gdi.Pen(fore, 2.5f);
        if (mode.IsNoiseCancelling()) g.FillEllipse(fill, 10, 10, 12, 12);
        else if (mode == AncMode.Transparency) g.DrawEllipse(thin, 11, 11, 10, 10);
        return Gdi.Icon.FromHandle(bmp.GetHicon());
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        _host.Dispose();
        if (_icon is not null) { _icon.Visible = false; _icon.Dispose(); }
        base.OnExit(e);
    }
}
