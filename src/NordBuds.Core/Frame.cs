using System.Buffers.Binary;

namespace NordBuds.Core;

/// <summary>One protocol message: command id, sequence number, payload.</summary>
public sealed record Frame(ushort Command, byte Seq, byte[] Payload)
{
    /// <summary>AA, LEB128 length, 00 00, command LE16, seq, payload length LE16, payload. No checksum.</summary>
    public byte[] Encode()
    {
        var body = new byte[7 + Payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), Command);
        body[4] = Seq;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5), (ushort)Payload.Length);
        Payload.CopyTo(body, 7);

        var wire = new List<byte>(body.Length + 4) { 0xAA };
        var n = (uint)body.Length;
        do
        {
            var b = (byte)(n & 0x7F);
            n >>= 7;
            wire.Add(n != 0 ? (byte)(b | 0x80) : b);
        } while (n != 0);
        wire.AddRange(body);
        return wire.ToArray();
    }

    public override string ToString() => $"{Command:X4} seq={Seq:X2} [{Convert.ToHexString(Payload)}]";
}

/// <summary>Turns the RFCOMM byte stream back into frames. Tolerates noise, partial reads and sliced messages.</summary>
public sealed class FrameParser
{
    private const int MaxFrame = 4096;
    private readonly List<byte> _buffer = [];
    private List<byte>? _slices;

    public List<Frame> Feed(ReadOnlySpan<byte> data)
    {
        foreach (var b in data) _buffer.Add(b);
        var frames = new List<Frame>();
        while (TryTake(out var frame))
            if (frame is not null) frames.Add(frame);
        return frames;
    }

    /// <returns>false when more bytes are needed; true with a null frame when bytes were consumed without completing one.</returns>
    private bool TryTake(out Frame? frame)
    {
        frame = null;
        var start = _buffer.IndexOf(0xAA);
        if (start < 0) { _buffer.Clear(); return false; }
        if (start > 0) _buffer.RemoveRange(0, start);

        int length = 0, pos = 1;
        for (var shift = 0; ; shift += 7, pos++)
        {
            if (pos >= _buffer.Count) return false;
            length |= (_buffer[pos] & 0x7F) << shift;
            if ((_buffer[pos] & 0x80) == 0) { pos++; break; }
            if (shift >= 14) { _buffer.RemoveAt(0); return true; }
        }
        if (length is < 4 or > MaxFrame) { _buffer.RemoveAt(0); return true; }
        if (_buffer.Count < pos + length) return false;

        var body = _buffer.GetRange(pos, length).ToArray();
        if (body[1] != 0 || body[0] > 3) { _buffer.RemoveAt(0); return true; }
        _buffer.RemoveRange(0, pos + length);

        switch (body[0])
        {
            case 0: frame = Decode(body.AsSpan(2)); break;
            case 1: _slices = [.. body[3..]]; break;
            case 2: _slices?.AddRange(body[3..]); break;
            case 3 when _slices is not null:
                _slices.AddRange(body[3..]);
                frame = Decode(_slices.ToArray());
                _slices = null;
                break;
        }
        return true;
    }

    private static Frame? Decode(ReadOnlySpan<byte> m)
    {
        if (m.Length < 5) return null;
        var declared = BinaryPrimitives.ReadUInt16LittleEndian(m[3..]);
        var payload = m[5..];
        return new Frame(BinaryPrimitives.ReadUInt16LittleEndian(m), m[2],
            payload[..Math.Min(declared, payload.Length)].ToArray());
    }
}
