using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace DmxPiReceiver;

internal sealed record ReceiverConfig(string Port, string Protocol, int ArtNetUniverse, int SacnUniverse, int Fps);

internal sealed class DmxReceiver : IAsyncDisposable
{
    private readonly object _frameLock = new();
    private readonly byte[] _frame = new byte[512];
    private readonly object _stateLock = new();
    private CancellationTokenSource? _cancellation;
    private Task? _runTask;
    private string _state = "Receiver stopped";

    public event Action<string>? StateChanged;

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
                return _cancellation is not null && _runTask is { IsCompleted: false };
        }
    }

    public string State
    {
        get
        {
            lock (_stateLock)
                return _state;
        }
    }

    public async Task StartAsync(ReceiverConfig config)
    {
        ValidateConfig(config);
        lock (_stateLock)
        {
            if (_cancellation is not null && _runTask is { IsCompleted: false })
                throw new InvalidOperationException("The DMX receiver is already running.");
        }

        var artNet = config.Protocol is "artnet" or "both" ? CreateArtNetSocket() : null;
        UdpClient? sacn = null;
        DmxSerialPort? serial = null;
        try
        {
            if (config.Protocol is "sacn" or "both")
                sacn = CreateSacnSocket(config.SacnUniverse);
            serial = new DmxSerialPort(config.Port);
            var cancellation = new CancellationTokenSource();

            lock (_stateLock)
            {
                _cancellation = cancellation;
                _state = $"Receiver running: {config.Protocol}, {config.Port}, {config.Fps} fps";
                _runTask = Task.Run(() => RunAsync(config, artNet, sacn, serial, cancellation));
            }
            StateChanged?.Invoke(State);
            artNet = null;
            sacn = null;
            serial = null;
        }
        catch
        {
            artNet?.Dispose();
            sacn?.Dispose();
            serial?.Dispose();
            throw;
        }

        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cancellation;
        Task? runTask;
        lock (_stateLock)
        {
            cancellation = _cancellation;
            runTask = _runTask;
        }
        if (cancellation is null || runTask is null)
            return;

        cancellation.Cancel();
        try
        {
            await runTask;
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_cancellation, cancellation))
                {
                    _cancellation = null;
                    _runTask = null;
                }
            }
            cancellation.Dispose();
        }

        SetState("Receiver stopped");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    public static IReadOnlyList<string> GetSerialPorts()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        return key?.GetValueNames()
            .Select(name => key.GetValue(name) as string)
            .Where(value => value is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? Array.Empty<string>();
    }

    private async Task RunAsync(
        ReceiverConfig config,
        UdpClient? artNet,
        UdpClient? sacn,
        DmxSerialPort serial,
        CancellationTokenSource cancellation)
    {
        using (artNet)
        using (sacn)
        using (serial)
        {
            var token = cancellation.Token;
            var tasks = new List<Task>();
            if (artNet is not null)
                tasks.Add(ListenArtNetAsync(artNet, config.ArtNetUniverse, token));
            if (sacn is not null)
                tasks.Add(ListenSacnAsync(sacn, config.SacnUniverse, token));
            tasks.Add(OutputAsync(serial, config.Fps, token));

            try
            {
                var completed = await Task.WhenAny(tasks);
                if (!token.IsCancellationRequested)
                {
                    await completed;
                    throw new InvalidOperationException("A DMX receiver task stopped unexpectedly.");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                SetState($"Receiver error: {exception.Message}");
            }
            finally
            {
                cancellation.Cancel();
                try
                {
                    await Task.WhenAll(tasks);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception exception)
                {
                    if (token.IsCancellationRequested)
                        SetState($"Receiver stopped with error: {exception.Message}");
                }

                if (token.IsCancellationRequested && State.StartsWith("Receiver running:", StringComparison.Ordinal))
                    SetState("Receiver stopped");
            }
        }
    }

    private async Task ListenArtNetAsync(UdpClient socket, int universe, CancellationToken token)
    {
        while (true)
        {
            var result = await socket.ReceiveAsync(token);
            var slots = ParseArtNet(result.Buffer, universe);
            if (slots is not null)
                UpdateFrame(slots);
        }
    }

    private async Task ListenSacnAsync(UdpClient socket, int universe, CancellationToken token)
    {
        while (true)
        {
            var result = await socket.ReceiveAsync(token);
            var slots = ParseSacn(result.Buffer, universe);
            if (slots is not null)
                UpdateFrame(slots);
        }
    }

    private async Task OutputAsync(DmxSerialPort serial, int fps, CancellationToken token)
    {
        var interval = TimeSpan.FromSeconds(1.0 / fps);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var started = Stopwatch.GetTimestamp();
            serial.WriteFrame(Snapshot());
            var remaining = interval - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, token);
        }
    }

    private void UpdateFrame(byte[] slots)
    {
        lock (_frameLock)
        {
            Array.Clear(_frame);
            Array.Copy(slots, _frame, Math.Min(slots.Length, _frame.Length));
        }
    }

    private byte[] Snapshot()
    {
        lock (_frameLock)
            return (byte[])_frame.Clone();
    }

    private void SetState(string state)
    {
        lock (_stateLock)
            _state = state;
        StateChanged?.Invoke(state);
    }

    private static UdpClient CreateArtNetSocket()
    {
        var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Client.Bind(new IPEndPoint(IPAddress.Any, 6454));
        return socket;
    }

    private static UdpClient CreateSacnSocket(int universe)
    {
        var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Client.Bind(new IPEndPoint(IPAddress.Any, 5568));
        var multicast = IPAddress.Parse($"239.255.{universe >> 8}.{universe & 0xff}");
        socket.JoinMulticastGroup(multicast);
        return socket;
    }

    private static byte[]? ParseArtNet(byte[] packet, int universe)
    {
        if (packet.Length < 18 || !packet.AsSpan(0, 8).SequenceEqual("Art-Net\0"u8))
            return null;
        if (BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8, 2)) != 0x5000)
            return null;
        if (BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(10, 2)) < 14)
            return null;
        if (BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(14, 2)) != universe)
            return null;
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(16, 2));
        if (length is < 2 or > 512 || packet.Length < 18 + length)
            return null;
        return packet.AsSpan(18, length).ToArray();
    }

    private static byte[]? ParseSacn(byte[] packet, int universe)
    {
        ReadOnlySpan<byte> identifier = "ASC-E1.17\0\0\0"u8;
        if (packet.Length < 126 || !packet.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 16, 0, 0 }))
            return null;
        if (!packet.AsSpan(4, 12).SequenceEqual(identifier))
            return null;
        if (BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(18, 4)) != 4 ||
            BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(40, 4)) != 2)
            return null;
        if (packet[117] != 0x02 || packet[118] != 0xA1)
            return null;
        if (BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(113, 2)) != universe)
            return null;
        var propertyCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(123, 2));
        if (propertyCount is < 1 or > 513 || packet.Length < 125 + propertyCount || packet[125] != 0)
            return null;
        return packet.AsSpan(126, propertyCount - 1).ToArray();
    }

    public static void ValidateConfig(ReceiverConfig config)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(config.Port, @"^COM[1-9][0-9]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException("Choose a valid Windows COM port.");
        if (config.Protocol is not ("artnet" or "sacn" or "both"))
            throw new ArgumentException("Choose Art-Net, sACN, or both.");
        if (config.ArtNetUniverse is < 0 or > 32767)
            throw new ArgumentOutOfRangeException(nameof(config.ArtNetUniverse), "Art-Net universe must be 0-32767.");
        if (config.SacnUniverse is < 1 or > 63999)
            throw new ArgumentOutOfRangeException(nameof(config.SacnUniverse), "sACN universe must be 1-63999.");
        if (config.Fps is < 1 or > 44)
            throw new ArgumentOutOfRangeException(nameof(config.Fps), "DMX refresh rate must be 1-44 fps.");
    }
}
