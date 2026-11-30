using System.IO;
using NordBuds.Core;

namespace NordBuds.Tray;

/// <summary>Keeps one link open while Windows has the buds connected, and reconnects after they come back.</summary>
public sealed class BudsHost : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private volatile BudsClient? _client;

    public BudsClient? Client => _client;
    public string Status { get; private set; } = "Looking for your earbuds...";
    /// <summary>Raised on a background thread.</summary>
    public event Action? Changed;

    public void Start() => Task.Run(LoopAsync);

    public Task<string> RunAsync(string[] args) => _client is { } c
        ? Commands.RunAsync(c, args)
        : throw new BudsException(Status);

    private async Task LoopAsync()
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var device = BluetoothDevices.FindBuds();
                if (device is null) Report("No paired Nord Buds 3 Pro found.");
                else if (!device.Connected) Report("Earbuds are not connected to this PC.");
                else
                {
                    await HoldLinkAsync(device);
                    delay = TimeSpan.FromSeconds(2);
                    continue;
                }
            }
            catch (Exception e) when (e is IOException or BudsException)
            {
                Report(e.Message);
                // Do not hammer the radio while another program holds the channel.
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
            }
            try { await Task.Delay(delay, _stop.Token); } catch (OperationCanceledException) { return; }
            if (_client is null && delay.TotalSeconds < 4) delay = TimeSpan.FromSeconds(3);
        }
    }

    private async Task HoldLinkAsync(PairedDevice device)
    {
        Report("Connecting...");
        using var client = await BudsClient.ConnectAsync(device);
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += () => gone.TrySetResult();
        if (Environment.GetEnvironmentVariable("NORDBUDS_TRACE") == "1") client.Traffic += Trace;
        client.Start();
        await client.RefreshAllAsync();
        client.Changed += () => Changed?.Invoke();
        _client = client;
        Report("");
        try
        {
            // Pushes keep the state current; this slow poll covers the ones these buds do not send.
            while (!gone.Task.IsCompleted && !_stop.IsCancellationRequested)
            {
                await Task.WhenAny(gone.Task, Task.Delay(TimeSpan.FromSeconds(30), _stop.Token));
                if (gone.Task.IsCompleted || _stop.IsCancellationRequested) break;
                await client.RefreshAncAsync();
                await client.RefreshBatteryAsync();
            }
        }
        finally
        {
            _client = null;
            Report("Earbuds disconnected.");
        }
        await Task.Delay(1500);
    }

    /// <summary>Debug log. Push 06 is left out: it carries the names and addresses of every device the buds know.</summary>
    private static void Trace(bool sent, Frame f)
    {
        if (f.Command == 0x0204 && f.Payload is [0x06, ..]) return;
        lock (TraceLock)
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "nordbuds-trace.log"), $"{DateTime.Now:HH:mm:ss.fff} {(sent ? "TX" : "RX")} {f}{Environment.NewLine}");
    }

    private static readonly object TraceLock = new();

    private void Report(string status) { Status = status; Changed?.Invoke(); }

    public void Dispose()
    {
        _stop.Cancel();
        _client?.Dispose();
    }
}
