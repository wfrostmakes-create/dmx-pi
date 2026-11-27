using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

const int DmxSlots = 512;
const int SendRate = 30;
const string SacnGroupPrefix = "239.255.";

var options = Options.Parse(args);
using var udp = new UdpClient();
var destination = options.Protocol == "sacn"
    ? options.Target is null
        ? new IPEndPoint(IPAddress.Parse($"{SacnGroupPrefix}{options.Universe >> 8}.{options.Universe & 0xff}"), 5568)
        : new IPEndPoint(IPAddress.Parse(options.Target), 5568)
    : new IPEndPoint(IPAddress.Parse(options.Target!), 6454);

var slots = new byte[DmxSlots];
var sourceCid = Guid.NewGuid().ToByteArray();
var frameLock = new object();
using var stop = new CancellationTokenSource();
var sendTask = Task.Run(async () =>
{
    byte sequence = 0;
    while (!stop.IsCancellationRequested)
    {
        byte[] frame;
        lock (frameLock)
            frame = (byte[])slots.Clone();

        var packet = options.Protocol == "artnet"
            ? BuildArtNet(frame, options.Universe, sequence++)
            : BuildSacn(frame, options.Universe, sequence++, sourceCid);
        await udp.SendAsync(packet, destination, stop.Token);
        await Task.Delay(TimeSpan.FromSeconds(1.0 / SendRate), stop.Token);
    }
}, stop.Token);

Console.WriteLine($"Sending {options.Protocol} universe {options.Universe} to {destination} at {SendRate} fps.");
Console.WriteLine("Commands: set <channel 1-512> <value 0-255>, fill <value>, clear, show, quit");
try
{
    while (true)
    {
        Console.Write("> ");
        var line = Console.ReadLine();
        if (line is null || line.Equals("quit", StringComparison.OrdinalIgnoreCase))
            break;
        try
        {
            ProcessCommand(line, slots, frameLock);
        }
        catch (FormatException exception)
        {
            Console.WriteLine(exception.Message);
        }
    }
}
finally
{
    stop.Cancel();
    try
    {
        await sendTask;
    }
    catch (OperationCanceledException)
    {
    }
}

static void ProcessCommand(string line, byte[] slots, object frameLock)
{
    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length == 0)
        return;

    lock (frameLock)
    {
        switch (parts[0].ToLowerInvariant())
        {
            case "set" when parts.Length == 3:
                var channel = ParseRange(parts[1], 1, DmxSlots, "Channel") - 1;
                slots[channel] = (byte)ParseRange(parts[2], 0, 255, "Value");
                break;
            case "fill" when parts.Length == 2:
                Array.Fill(slots, (byte)ParseRange(parts[1], 0, 255, "Value"));
                break;
            case "clear" when parts.Length == 1:
                Array.Clear(slots);
                break;
            case "show" when parts.Length == 1:
                Console.WriteLine(string.Join(", ", slots.Select((value, index) => (value, index))
                    .Where(item => item.value != 0)
                    .Select(item => $"{item.index + 1}={item.value}")));
                break;
            default:
                throw new FormatException("Use: set <channel> <value>, fill <value>, clear, show, or quit.");
        }
    }
}

static int ParseRange(string text, int min, int max, string label)
{
    if (!int.TryParse(text, out var value) || value < min || value > max)
        throw new FormatException($"{label} must be between {min} and {max}.");
    return value;
}

static byte[] BuildArtNet(byte[] slots, int universe, byte sequence)
{
    var packet = new byte[18 + DmxSlots];
    Encoding.ASCII.GetBytes("Art-Net\0").CopyTo(packet, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8, 2), 0x5000);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10, 2), 14);
    packet[12] = sequence == 0 ? (byte)1 : sequence;
    BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(14, 2), (ushort)universe);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16, 2), DmxSlots);
    slots.CopyTo(packet, 18);
    return packet;
}

static byte[] BuildSacn(byte[] slots, int universe, byte sequence, byte[] sourceCid)
{
    var packet = new byte[126 + DmxSlots];
    packet[0] = 0x00;
    packet[1] = 0x10;
    Encoding.ASCII.GetBytes("ASC-E1.17\0\0\0").CopyTo(packet, 4);
    WriteFlagsAndLength(packet, 16, packet.Length - 16);
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(18, 4), 0x00000004);
    sourceCid.CopyTo(packet, 22);
    WriteFlagsAndLength(packet, 38, packet.Length - 38);
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(40, 4), 0x00000002);
    Encoding.ASCII.GetBytes("DMX sender").CopyTo(packet, 44);
    packet[108] = 100;
    packet[111] = sequence;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(113, 2), (ushort)universe);
    WriteFlagsAndLength(packet, 115, packet.Length - 115);
    packet[117] = 0x02;
    packet[118] = 0xA1;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(121, 2), 1);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(123, 2), DmxSlots + 1);
    packet[125] = 0;
    slots.CopyTo(packet, 126);
    return packet;
}

static void WriteFlagsAndLength(byte[] packet, int offset, int length)
{
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(offset, 2), (ushort)(0x7000 | length));
}

record Options(string Protocol, string? Target, int Universe)
{
    public static Options Parse(string[] args)
    {
        string? protocol = null;
        string? target = null;
        int? universe = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length)
                throw new ArgumentException($"Missing value for {args[i]}.");
            var value = args[++i];
            switch (args[i - 1])
            {
                case "--protocol":
                    protocol = value.ToLowerInvariant();
                    break;
                case "--target":
                    target = value;
                    break;
                case "--universe":
                    if (!int.TryParse(value, out var parsed))
                        throw new ArgumentException("Universe must be a number.");
                    universe = parsed;
                    break;
                default:
                    throw new ArgumentException($"Unknown option: {args[i - 1]}");
            }
        }

        if (protocol is not ("artnet" or "sacn"))
            throw new ArgumentException("Choose --protocol artnet or --protocol sacn.");
        if (protocol == "artnet" && target is null)
            throw new ArgumentException("Art-Net requires --target <Pi IP address>.");
        var selectedUniverse = universe ?? (protocol == "artnet" ? 0 : 1);
        if (protocol == "artnet" && selectedUniverse is < 0 or > 32767)
            throw new ArgumentException("Art-Net universe must be between 0 and 32767.");
        if (protocol == "sacn" && selectedUniverse is < 1 or > 63999)
            throw new ArgumentException("sACN universe must be between 1 and 63999.");
        if (target is not null &&
            (!IPAddress.TryParse(target, out var address) || address.AddressFamily != AddressFamily.InterNetwork))
            throw new ArgumentException("--target must be an IPv4 address.");

        return new Options(protocol, target, selectedUniverse);
    }
}
