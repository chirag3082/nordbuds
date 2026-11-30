using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace NordBuds.Core;

/// <summary>The text commands shared by the CLI and the tray app's pipe.</summary>
public static class Commands
{
    public const string Help = """
        nordbuds - control OnePlus Nord Buds 3 Pro from Windows

          nordbuds status                          battery, mode, EQ, settings
          nordbuds on | off | trans                noise cancelling (last level) / off / transparency
          nordbuds smart | max | moderate | mild   noise cancelling at a level
          nordbuds toggle                          switch between noise cancelling and transparency
          nordbuds eq balanced|vocals|bass
          nordbuds bass on|off|<level>             BassWave switch, or level (-10..10)
          nordbuds game on|off                     low-latency mode
          nordbuds dual on|off                     dual connection
          nordbuds wear on|off                     pause when an earbud is taken out
          nordbuds gestures                        show tap actions
          nordbuds gesture left|right single|double|triple|longhold <action>
                     actions: none play voice previous next game volumeup volumedown
          nordbuds find [stop] [--force]           ring the earbuds (refuses while worn)
          nordbuds read <hex-cmd> [hex-payload]    raw read-only query, e.g. read 0106
        """;

    public static async Task<string> RunAsync(BudsClient c, string[] a)
    {
        if (a.Length == 0) return Help;
        var arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
        switch (a[0].ToLowerInvariant())
        {
            case "status": return Status(c);
            case "on" or "anc": return await Anc(c, AncMode.On);
            case "off": return await Anc(c, AncMode.Off);
            case "trans" or "transparency": return await Anc(c, AncMode.Transparency);
            case "smart": return await Anc(c, AncMode.Smart);
            case "max": return await Anc(c, AncMode.Max);
            case "moderate" or "mid": return await Anc(c, AncMode.Moderate);
            case "mild" or "low": return await Anc(c, AncMode.Mild);
            case "toggle": return await Anc(c, c.State.Anc.IsNoiseCancelling() ? AncMode.Transparency : AncMode.On);
            case "eq":
                await c.SetEqAsync(arg switch
                {
                    "balanced" => Eq.Balanced,
                    "vocals" => Eq.ClearVocals,
                    "bass" => Eq.Bass,
                    _ => throw new BudsException("Use: eq balanced|vocals|bass"),
                });
                return $"Equalizer: {c.State.Eq}";
            case "bass":
                if (!int.TryParse(arg, out var level)) return await Switch(c, Feature.BassWave, arg);
                await c.SetBassLevelAsync(level);
                return $"BassWave level: {c.State.BassLevel}";
            case "game": return await Switch(c, Feature.GameMode, arg);
            case "dual": return await Switch(c, Feature.DualConnection, arg);
            case "wear": return await Switch(c, Feature.WearDetection, arg);
            case "gestures": return GestureTable(c.State);
            case "gesture" when a.Length == 4: return await SetGesture(c, a);
            case "find":
                var stop = a.Contains("stop");
                if (!stop && !a.Contains("--force") && (c.State.InEar(Side.Left) || c.State.InEar(Side.Right)))
                    throw new BudsException("An earbud is in your ear and the ring is loud. Take them out, or add --force.");
                await c.FindAsync(!stop);
                return stop ? "Stopped." : "Ringing. Run: nordbuds find stop";
            case "read" when a.Length >= 2:
                return Convert.ToHexString(await c.RawQueryAsync(Convert.ToUInt16(a[1], 16), a.Length > 2 ? Convert.FromHexString(a[2]) : []));
            default: throw new BudsException(Help);
        }
    }

    private static async Task<string> Anc(BudsClient c, AncMode m) { await c.SetAncAsync(m); return c.State.Anc.Label(); }

    private static async Task<string> Switch(BudsClient c, Feature f, string arg)
    {
        if (arg is not ("on" or "off")) throw new BudsException("Use on or off.");
        await c.SetFeatureAsync(f, arg == "on");
        return $"{f}: {arg}";
    }

    private static async Task<string> SetGesture(BudsClient c, string[] a)
    {
        if (!Enum.TryParse<Side>(a[1], true, out var side) || side == Side.Case || !Enum.TryParse<TapGesture>(a[2], true, out var g))
            throw new BudsException("Use: gesture left|right single|double|triple|longhold <action>");
        var action = a[3].ToLowerInvariant() switch
        {
            "none" => TapAction.None,
            "play" => TapAction.PlayPause,
            "voice" => TapAction.VoiceAssistant,
            "previous" => TapAction.Previous,
            "next" => TapAction.Next,
            "game" => TapAction.GameMode,
            "volumeup" => TapAction.VolumeUp,
            "volumedown" => TapAction.VolumeDown,
            _ => throw new BudsException("Unknown action."),
        };
        await c.SetGestureAsync(side, g, action);
        return $"{side} {g}: {action.Label()}";
    }

    public static string Status(BudsClient c)
    {
        var s = c.State;
        var b = new StringBuilder().AppendLine($"{c.DeviceName}  (firmware {s.Firmware})");
        foreach (var side in Enum.GetValues<Side>())
        {
            var level = s.Battery.TryGetValue(side, out var x) ? $"{x.Level}%{(x.Charging ? " charging" : "")}" : "not reporting";
            b.AppendLine($"  {side,-15} {level}{(side != Side.Case && s.InEar(side) ? ", in ear" : "")}");
        }
        b.AppendLine($"  {"Mode",-15} {s.Anc.Label()}");
        b.AppendLine($"  {"Equalizer",-15} {s.Eq}");
        foreach (var (f, on) in s.Features.OrderBy(f => f.Key)) b.AppendLine($"  {f,-15} {(on ? "on" : "off")}");
        if (s.BassMax > s.BassMin) b.AppendLine($"  {"BassWave level",-15} {s.BassLevel} (range {s.BassMin}..{s.BassMax})");
        return b.ToString().TrimEnd();
    }

    private static string GestureTable(BudsState s)
    {
        var b = new StringBuilder();
        foreach (var g in Enum.GetValues<TapGesture>())
            b.AppendLine($"{g,-9} left: {s.GestureOf(Side.Left, g)?.Label(),-16} right: {s.GestureOf(Side.Right, g)?.Label()}");
        return b.ToString().TrimEnd();
    }
}

/// <summary>Only one program at a time can hold the control channel, so the CLI goes through the tray app when that is running.</summary>
public static class Pipe
{
    private const string Name = "NordBudsControl";

    private sealed record Reply(bool Ok, string Text);

    public static async Task ServeAsync(Func<string[], Task<string>> run, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(stop).AsTask().WaitAsync(TimeSpan.FromSeconds(2), stop);
                Reply reply;
                try { reply = new(true, await run(JsonSerializer.Deserialize<string[]>(line ?? "[]") ?? [])); }
                catch (Exception e) { reply = new(false, e.Message); }
                await writer.WriteLineAsync(JsonSerializer.Serialize(reply));
                pipe.WaitForPipeDrain();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or TimeoutException) { await Task.Delay(200, CancellationToken.None); }
        }
    }

    /// <returns>null when no tray app is running.</returns>
    public static async Task<(bool Ok, string Text)?> TryCallAsync(string[] args)
    {
        await using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(250); }
        catch (Exception e) when (e is TimeoutException or IOException) { return null; }
        await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, leaveOpen: true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(args));
        var line = await reader.ReadLineAsync();
        var reply = line is null ? null : JsonSerializer.Deserialize<Reply>(line);
        return reply is null ? (false, "No reply from the tray app.") : (reply.Ok, reply.Text);
    }
}
