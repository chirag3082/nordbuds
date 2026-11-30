using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NordBuds.Core;

public sealed record PairedDevice(string Name, ulong Address, bool Connected);

/// <summary>Paired-device lookup through the Windows Bluetooth API.</summary>
public static class BluetoothDevices
{
    public const string DefaultName = "Nord Buds 3 Pro";

    /// <summary>The paired Nord Buds 3 Pro, preferring one that is connected. Set NORDBUDS_NAME to target another name.</summary>
    public static PairedDevice? FindBuds()
    {
        var wanted = Environment.GetEnvironmentVariable("NORDBUDS_NAME") is { Length: > 0 } n ? n : DefaultName;
        return List().Where(d => d.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.Connected).FirstOrDefault();
    }

    public static IReadOnlyList<PairedDevice> List()
    {
        var found = new List<PairedDevice>();
        var query = new SearchParams
        {
            Size = Marshal.SizeOf<SearchParams>(), ReturnAuthenticated = 1, ReturnRemembered = 1, ReturnConnected = 1,
        };
        var info = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>(), Name = "" };
        var handle = BluetoothFindFirstDevice(ref query, ref info);
        if (handle == IntPtr.Zero) return found;
        try
        {
            do found.Add(new PairedDevice(info.Name, info.Address, info.Connected != 0));
            while (BluetoothFindNextDevice(handle, ref info));
        }
        finally { BluetoothFindDeviceClose(handle); }
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SearchParams
    {
        public int Size, ReturnAuthenticated, ReturnRemembered, ReturnUnknown, ReturnConnected, IssueInquiry;
        public byte TimeoutMultiplier;
        public IntPtr Radio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DeviceInfo
    {
        public int Size;
        public ulong Address;
        public uint ClassOfDevice;
        public int Connected, Remembered, Authenticated;
        public long LastSeen1, LastSeen2, LastUsed1, LastUsed2;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }

    [DllImport("bluetoothapis.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref SearchParams query, ref DeviceInfo info);
    [DllImport("bluetoothapis.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool BluetoothFindNextDevice(IntPtr handle, ref DeviceInfo info);
    [DllImport("bluetoothapis.dll")]
    private static extern bool BluetoothFindDeviceClose(IntPtr handle);
}

/// <summary>
/// RFCOMM socket opened by service UUID, so Windows resolves the channel through SDP.
/// Uses Winsock directly; .NET has no Bluetooth socket type.
/// </summary>
public sealed class RfcommSocket : IDisposable
{
    public static readonly Guid ControlService = new("0000079A-D102-11E1-9B23-00025B00A5A5");
    private const int AfBth = 32, SockStream = 1, BtProtoRfcomm = 3;
    private static readonly nuint Invalid = nuint.MaxValue;
    private readonly nuint _socket;
    private int _disposed;

    static RfcommSocket() => WSAStartup(0x0202, new byte[512]);

    private RfcommSocket(nuint socket) => _socket = socket;

    public static RfcommSocket Connect(ulong address)
    {
        var s = socket(AfBth, SockStream, BtProtoRfcomm);
        if (s == Invalid) throw Error("Could not create a Bluetooth socket");

        // SOCKADDR_BTH, packed: family u16, address u64, service GUID, port u32 (0 = look up by GUID).
        var sa = new byte[30];
        BitConverter.TryWriteBytes(sa.AsSpan(0), (ushort)AfBth);
        BitConverter.TryWriteBytes(sa.AsSpan(2), address);
        ControlService.TryWriteBytes(sa.AsSpan(10));
        if (connect(s, sa, sa.Length) != 0)
        {
            var e = Error("Could not open the control channel (is another earbud app running on this PC?)");
            closesocket(s);
            throw e;
        }
        return new RfcommSocket(s);
    }

    /// <returns>Bytes read; 0 or less when the link is closed.</returns>
    public int Receive(byte[] buffer) => recv(_socket, buffer, buffer.Length, 0);

    public void Send(byte[] data)
    {
        if (send(_socket, data, data.Length, 0) != data.Length) throw Error("Send failed");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        shutdown(_socket, 2);
        closesocket(_socket);
    }

    private static IOException Error(string what)
    {
        var code = Marshal.GetLastWin32Error();
        return new IOException($"{what}: {new Win32Exception(code).Message} ({code})");
    }

    [DllImport("ws2_32.dll")] private static extern int WSAStartup(ushort version, byte[] data);
    [DllImport("ws2_32.dll", SetLastError = true)] private static extern nuint socket(int af, int type, int protocol);
    [DllImport("ws2_32.dll", SetLastError = true)] private static extern int connect(nuint s, byte[] addr, int len);
    [DllImport("ws2_32.dll", SetLastError = true)] private static extern int send(nuint s, byte[] buf, int len, int flags);
    [DllImport("ws2_32.dll", SetLastError = true)] private static extern int recv(nuint s, byte[] buf, int len, int flags);
    [DllImport("ws2_32.dll")] private static extern int shutdown(nuint s, int how);
    [DllImport("ws2_32.dll")] private static extern int closesocket(nuint s);
}
