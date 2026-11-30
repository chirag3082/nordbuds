using NordBuds.Core;

if (args.Length == 0 || args[0] is "help" or "-h" or "--help") { Console.WriteLine(Commands.Help); return 0; }
try
{
    if (await Pipe.TryCallAsync(args) is { } reply)
    {
        (reply.Ok ? Console.Out : Console.Error).WriteLine(reply.Text);
        return reply.Ok ? 0 : 1;
    }

    var device = BluetoothDevices.FindBuds() ?? throw new BudsException("No paired \"Nord Buds 3 Pro\" found.");
    if (!device.Connected) throw new BudsException($"{device.Name} is paired but not connected to this PC.");
    using var client = await BudsClient.ConnectAsync(device);
    if (Environment.GetEnvironmentVariable("NORDBUDS_TRACE") == "1")
        client.Traffic += (tx, f) => { if (f.Command != 0x0204 || f.Payload is not [0x06, ..]) Console.Error.WriteLine($"{(tx ? "TX" : "RX")} {f}"); };
    client.Start();
    await client.RefreshAllAsync();
    Console.WriteLine(await Commands.RunAsync(client, args));
    return 0;
}
catch (Exception e) when (e is BudsException or IOException or FormatException or OverflowException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
