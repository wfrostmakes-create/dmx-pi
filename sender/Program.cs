using System.Net;
using System.Net.Sockets;
using DmxSender.Core;

const int DmxSlots = 512;

var options = Options.Parse(args);
await using var engine = new DmxEngine();
await using var control = new LocalControlServer(engine);
engine.OutputFailed += exception => Console.Error.WriteLine($"DMX output stopped: {exception.Message}");
control.Start();
engine.StartOutput(options.Protocol, options.Target, options.Universe);
Console.WriteLine($"Sending {options.Protocol} universe {options.Universe} at {DmxEngine.FramesPerSecond} fps.");
Console.WriteLine($"Python control listening on 127.0.0.1:{LocalControlServer.DefaultPort}.");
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
            ProcessCommand(line, engine);
        }
        catch (FormatException exception)
        {
            Console.WriteLine(exception.Message);
        }
    }
}
finally
{
    await engine.StopOutputAsync();
}

static void ProcessCommand(string line, DmxEngine engine)
{
    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length == 0)
        return;

    switch (parts[0].ToLowerInvariant())
    {
        case "set" when parts.Length == 3:
            var channel = ParseRange(parts[1], 1, DmxSlots, "Channel");
            engine.SetChannel(channel, ParseRange(parts[2], 0, 255, "Value"));
            break;
        case "fill" when parts.Length == 2:
            var value = ParseRange(parts[1], 0, 255, "Value");
            engine.SetChannels(Enumerable.Range(1, DmxSlots).ToDictionary(channel => channel, _ => value));
            break;
        case "clear" when parts.Length == 1:
            engine.Clear();
            break;
        case "show" when parts.Length == 1:
            Console.WriteLine(string.Join(", ", engine.Snapshot().Select((value, index) => (value, index))
                .Where(item => item.value != 0)
                .Select(item => $"{item.index + 1}={item.value}")));
            break;
        default:
            throw new FormatException("Use: set <channel> <value>, fill <value>, clear, show, or quit.");
    }
}

static int ParseRange(string text, int min, int max, string label)
{
    if (!int.TryParse(text, out var value) || value < min || value > max)
        throw new FormatException($"{label} must be between {min} and {max}.");
    return value;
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
