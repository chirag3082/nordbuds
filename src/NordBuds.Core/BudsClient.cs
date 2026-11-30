using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace NordBuds.Core;

public sealed class BudsException(string message) : Exception(message);

/// <summary>What the buds last reported. Nothing here is assumed from a write; every value was read back or pushed.</summary>
public sealed class BudsState
{
    public ConcurrentDictionary<Side, Battery> Battery { get; } = new();
    public ConcurrentDictionary<Side, byte> Wear { get; } = new();
    public ConcurrentDictionary<Feature, bool> Features { get; } = new();
    public AncMode Anc { get; set; }
    /// <summary>The level Smart chose, when the mode is Smart.</summary>
    public AncMode SmartLevel { get; set; }
    public Eq Eq { get; set; }
    public int BassMin { get; set; }
    public int BassMax { get; set; }
    public int BassLevel { get; set; }
    public IReadOnlyList<GestureEntry> Gestures { get; set; } = [];
    public string Firmware { get; set; } = "";

    public bool InEar(Side s) => Wear.TryGetValue(s, out var v) && (v & 2) != 0;

    public TapAction? GestureOf(Side side, TapGesture g) =>
        Gestures.FirstOrDefault(e => e.Device == (byte)side && e.Button == 1 && e.Act == (byte)g) is { } e ? (TapAction)e.Function : null;
}

/// <summary>One live control link to the buds. Requests are serialised; pushes update <see cref="State"/> as they arrive.</summary>
public sealed class BudsClient : IDisposable
{
    private static readonly byte[] GestureQuery = [0x02, 0x03, 0x01];
    private readonly RfcommSocket _socket;
    private readonly FrameParser _parser = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<(ushort, byte), TaskCompletionSource<byte[]>> _pending = new();
    private readonly object _sendLock = new();
    private byte _seq;

    public BudsState State { get; } = new();
    public string DeviceName { get; }
    public volatile bool Closed;
    public event Action? Changed;
    public event Action? Disconnected;
    /// <summary>Every frame, for debugging. True = sent by us.</summary>
    public event Action<bool, Frame>? Traffic;

    private BudsClient(RfcommSocket socket, string name) { _socket = socket; DeviceName = name; }

    public static async Task<BudsClient> ConnectAsync(PairedDevice device)
    {
        var socket = await Task.Run(() => RfcommSocket.Connect(device.Address));
        return new BudsClient(socket, device.Name);
    }

    /// <summary>Begins reading. Separate from connecting so event handlers can be attached first.</summary>
    public void Start() => new Thread(ReadLoop) { IsBackground = true, Name = "buds-rx" }.Start();

    // ---- reads -------------------------------------------------------------

    public async Task RefreshAllAsync()
    {
        await RequestAsync(0x0205, [0x02, 0x01, 0x02], required: false);
        await RefreshAncAsync();
        await QueryAsync(0x0106);
        await QueryAsync(0x0109);
        await RefreshFeaturesAsync();
        await QueryAsync(0x010F);
        await QueryAsync(0x0124);
        await QueryAsync(0x0108, GestureQuery);
        await QueryAsync(0x0105);
        Changed?.Invoke();
    }

    public async Task RefreshAncAsync()
    {
        await QueryAsync(0x010C, [0x01, 0x01], required: true);
        // In Smart the reply holds the level it picked; the push that follows names Smart itself.
        await Task.Delay(250);
        Changed?.Invoke();
    }

    public async Task RefreshBatteryAsync() { await QueryAsync(0x0106); Changed?.Invoke(); }

    private Task RefreshFeaturesAsync() => QueryAsync(0x010D, [0x04, 0x04, 0x06, 0x11, 0x1D]);

    /// <summary>Sends a read. <see cref="Handle"/> has already applied the reply to <see cref="State"/> when this returns.</summary>
    private Task QueryAsync(ushort command, byte[]? payload = null, bool required = false) => RequestAsync(command, payload ?? [], required);

    // ---- writes: each one is read back, because an ack only means "received" ----

    public async Task SetAncAsync(AncMode mode)
    {
        var ack = await RequestAsync(0x0404, [0x01, 0x01, (byte)mode]);
        if (ack is [0x0E, ..]) throw new BudsException("Put at least one earbud in your ear first.");
        Check(ack);
        await RefreshAncAsync();
        var ok = mode == AncMode.On ? State.Anc.IsNoiseCancelling() : State.Anc == mode;
        if (!ok) throw new BudsException($"The buds stayed on \"{State.Anc.Label()}\".");
    }

    public async Task SetEqAsync(Eq eq)
    {
        Check(await RequestAsync(0x0406, [(byte)eq]));
        await QueryAsync(0x010F, required: true);
        Changed?.Invoke();
        if (State.Eq != eq) throw new BudsException("The buds did not take that equalizer preset.");
    }

    public async Task SetFeatureAsync(Feature f, bool on)
    {
        var ack = await RequestAsync(0x0403, [(byte)f, (byte)(on ? 1 : 0)]);
        if (ack is [0x01, ..]) throw new BudsException("These buds do not have that setting.");
        if (ack is [0x02, ..]) throw new BudsException("The buds refused that setting right now.");
        Check(ack);
        // Game mode lands about a second after its ack.
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(300);
            await RefreshFeaturesAsync();
            if (State.Features.TryGetValue(f, out var v) && v == on) { Changed?.Invoke(); return; }
        }
        Changed?.Invoke();
        throw new BudsException("The buds accepted that, but the setting did not change.");
    }

    public async Task SetBassLevelAsync(int level)
    {
        if (State.BassMax <= State.BassMin) throw new BudsException("The buds did not report a BassWave range.");
        level = Math.Clamp(level, State.BassMin, State.BassMax);
        Check(await RequestAsync(0x041B, [unchecked((byte)State.BassMin), (byte)State.BassMax, unchecked((byte)level)]));
        await QueryAsync(0x0124, required: true);
        Changed?.Invoke();
        if (State.BassLevel != level) throw new BudsException("The buds did not take that BassWave level.");
    }

    public async Task SetGestureAsync(Side side, TapGesture gesture, TapAction action)
    {
        if (!gesture.Options().Contains(action)) throw new BudsException("The buds do not offer that action for this gesture.");
        // A write carries the whole table, so start from a fresh read.
        await QueryAsync(0x0108, GestureQuery, required: true);
        var found = false;
        var table = State.Gestures.Select(e =>
        {
            if (e.Device != (byte)side || e.Button != 1 || e.Act != (byte)gesture) return e;
            found = true;
            return e with { Function = (byte)action };
        }).ToList();
        if (!found) throw new BudsException("The buds have no such gesture.");
        var payload = new List<byte> { (byte)table.Count };
        foreach (var e in table) payload.AddRange([e.Device, e.Button, e.Act, e.Function]);
        Check(await RequestAsync(0x0401, payload.ToArray()));
        await QueryAsync(0x0108, GestureQuery, required: true);
        Changed?.Invoke();
        if (State.GestureOf(side, gesture) != action) throw new BudsException("The buds did not take that gesture.");
    }

    /// <summary>Rings both buds. Loud: callers should warn when a bud is worn.</summary>
    public async Task FindAsync(bool ring) => Check(await RequestAsync(0x0400, [(byte)(ring ? 1 : 0)]));

    /// <summary>Debug read. Only the query group (0x01xx) is allowed, so it can never change or flash anything.</summary>
    public Task<byte[]> RawQueryAsync(ushort command, byte[] payload) => (command & 0xFF00) == 0x0100
        ? RequestAsync(command, payload)
        : throw new BudsException("Only 0x01xx read commands are allowed here.");

    // ---- plumbing ----------------------------------------------------------

    private static void Check(byte[] ack)
    {
        if (ack.Length == 0 || ack[0] != 0) throw new BudsException($"The buds refused (status {(ack.Length > 0 ? ack[0] : -1)}).");
    }

    private async Task<byte[]> RequestAsync(ushort command, byte[] payload, bool required = true)
    {
        await _gate.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (Closed) throw new BudsException("The link to the buds is closed.");
                _seq = (byte)(_seq % 0xBF + 1);
                var key = ((ushort)(command | 0x8000), _seq);
                var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[key] = tcs;
                try
                {
                    Send(new Frame(command, _seq, payload));
                    return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(required ? 1500 : 800));
                }
                catch (TimeoutException) when (!required) { return []; }
                catch (TimeoutException) { }
                finally { _pending.TryRemove(key, out _); }
            }
            throw new BudsException("The buds did not answer.");
        }
        finally { _gate.Release(); }
    }

    private void Send(Frame f)
    {
        Traffic?.Invoke(true, f);
        lock (_sendLock) _socket.Send(f.Encode());
    }

    private void ReadLoop()
    {
        var buffer = new byte[4096];
        try
        {
            int n;
            while ((n = _socket.Receive(buffer)) > 0)
                foreach (var f in _parser.Feed(buffer.AsSpan(0, n))) Handle(f);
        }
        catch (IOException) { }
        Closed = true;
        foreach (var p in _pending.Values) p.TrySetException(new BudsException("The buds disconnected."));
        Disconnected?.Invoke();
    }

    private void Handle(Frame f)
    {
        Traffic?.Invoke(false, f);
        if ((f.Command & 0x8000) != 0)
        {
            // Applied here, on the reader thread, so replies and the pushes right behind them keep their wire order.
            ApplyReply(State, f.Command, f.Payload);
            if (_pending.TryGetValue((f.Command, f.Seq), out var tcs)) tcs.TrySetResult(f.Payload);
            return;
        }
        if (AnswerTo(f, DateTimeOffset.UtcNow) is { } reply) Send(new Frame((ushort)(f.Command | 0x8000), f.Seq, reply));
        if (f.Command == 0x0204) ApplyPush(State, f.Payload);
        else if (f.Command == 0x0503) ApplyFeatures(State, f.Payload);
        else if (f.Command == 0x0504 && f.Payload.Length > 0) State.Eq = (Eq)f.Payload[0];
        else return;
        Changed?.Invoke();
    }

    /// <summary>The buds ask their host a few things. 0x0500 is "what time is it"; some firmwares drop the link if it goes unanswered.</summary>
    public static byte[]? AnswerTo(Frame f, DateTimeOffset now)
    {
        switch (f.Command)
        {
            case 0x0500:
                var t = new byte[5];
                BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(1), (uint)now.ToUnixTimeSeconds());
                return t;
            case 0x050C: return [0x00, 0x01, 0x00];
            case 0x051C: return [0x00, 0x00, 0x00];
            case 0x051D: return [0x01];
            case 0x0204 when f.Payload is [0xF2, ..]: return [0x00, 0xF2];
            default: return null;
        }
    }

    public static void ApplyReply(BudsState s, ushort reply, byte[] p)
    {
        if (p.Length < 2 || p[0] != 0) return;
        switch (reply)
        {
            case 0x8106: ReadBattery(s, p.AsSpan(1)); break;
            case 0x8109: ReadWear(s, p.AsSpan(1)); break;
            case 0x810C when p.Length >= 4 && p[1] == 1:
                // A level in a reply cannot tell Smart from a fixed level; keep Smart until a push says otherwise.
                var mode = Normalise(p[3]);
                if (s.Anc == AncMode.Smart && mode.IsNoiseCancelling()) s.SmartLevel = mode; else s.Anc = mode;
                break;
            case 0x810D: ApplyFeatures(s, p.AsSpan(1)); break;
            case 0x810F: s.Eq = (Eq)p[1]; break;
            case 0x8124 when p.Length >= 4:
                (s.BassMin, s.BassMax, s.BassLevel) = ((sbyte)p[1], (sbyte)p[2], (sbyte)p[3]);
                break;
            case 0x8108:
                var entries = new List<GestureEntry>();
                for (var i = 2; i + 3 < p.Length; i += 4) entries.Add(new(p[i], p[i + 1], p[i + 2], p[i + 3]));
                if (entries.Count > 0) s.Gestures = entries;
                break;
            case 0x8105: s.Firmware = ReadFirmware(Encoding.UTF8.GetString(p, 2, p.Length - 2)); break;
        }
    }

    public static void ApplyPush(BudsState s, byte[] p)
    {
        if (p.Length < 2) return;
        switch (p[0])
        {
            case 0x01: ReadBattery(s, p.AsSpan(1)); break;
            case 0x02: ReadWear(s, p.AsSpan(1)); break;
            case 0x03 when p.Length >= 4 && p[1] == 1 && p[2] == 1: s.Anc = Normalise(p[3]); break;
            case 0x03 when p.Length >= 4 && p[1] == 4 && p[2] == 1: s.SmartLevel = Normalise(p[3]); break;
            case 0x05: s.Features[Feature.GameMode] = p[1] == 1; break;
        }
    }

    /// <summary>Count, then id and value pairs: the 0x810D reply after its status, and the whole 0x0503 push.</summary>
    public static void ApplyFeatures(BudsState s, ReadOnlySpan<byte> p)
    {
        if (p.Length == 0) return;
        for (var i = 1; i + 1 < p.Length && i < 1 + p[0] * 2; i += 2)
            if (Enum.IsDefined((Feature)p[i])) s.Features[(Feature)p[i]] = p[i + 1] == 1;
    }

    private static AncMode Normalise(byte v) => v == 0x08 ? AncMode.Off : Enum.IsDefined((AncMode)v) ? (AncMode)v : AncMode.Unknown;

    private static void ReadBattery(BudsState s, ReadOnlySpan<byte> p)
    {
        for (var i = 0; i < p[0] && 2 + i * 2 < p.Length; i++)
        {
            var (part, raw) = ((Side)p[1 + i * 2], p[2 + i * 2]);
            // Level 0 means "not reporting", which is normal for the case with its lid closed.
            if (raw == 0xFF || (raw & 0x7F) == 0) s.Battery.TryRemove(part, out _);
            else s.Battery[part] = new Battery(Math.Min(raw & 0x7F, 100), (raw & 0x80) != 0);
        }
    }

    private static void ReadWear(BudsState s, ReadOnlySpan<byte> p)
    {
        for (var i = 0; i < p[0] && 2 + i * 2 < p.Length; i++) s.Wear[(Side)p[1 + i * 2]] = p[2 + i * 2];
    }

    private static string ReadFirmware(string triples)
    {
        var x = triples.TrimEnd('\0').Split(',');
        var versions = new List<string>();
        for (var i = 0; i + 2 < x.Length; i += 3) if (x[i + 1] == "2") versions.Add(x[i + 2]);
        return string.Join('.', versions);
    }

    public void Dispose() { Closed = true; _socket.Dispose(); }
}
