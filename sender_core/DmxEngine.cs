using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DmxSender.Core;

public sealed class DmxEngine : IAsyncDisposable
{
    public const int SlotCount = 512;
    public const int FramesPerSecond = 30;

    private readonly object _frameLock = new();
    private readonly byte[] _slots = new byte[SlotCount];
    private readonly byte[] _sourceCid = Guid.NewGuid().ToByteArray();
    private CancellationTokenSource? _outputCancellation;
    private Task? _outputTask;

    public event Action<byte[]>? FrameUpdated;
    public event Action<Exception>? OutputFailed;

    public byte[] Snapshot()
    {
        lock (_frameLock)
            return (byte[])_slots.Clone();
    }

    public void SetChannel(int channel, int value)
    {
        SetChannels(new Dictionary<int, int> { [channel] = value });
    }

    public void SetChannels(IReadOnlyDictionary<int, int> channels)
    {
        if (channels.Count == 0)
            throw new ArgumentException("At least one channel update is required.", nameof(channels));

        lock (_frameLock)
        {
            foreach (var (channel, value) in channels)
            {
                if (channel is < 1 or > SlotCount)
                    throw new ArgumentOutOfRangeException(nameof(channels), "Channels must be between 1 and 512.");
                if (value is < 0 or > 255)
                    throw new ArgumentOutOfRangeException(nameof(channels), "Channel values must be between 0 and 255.");
            }

            foreach (var (channel, value) in channels)
                _slots[channel - 1] = (byte)value;
        }

        FrameUpdated?.Invoke(Snapshot());
    }

    public void Clear()
    {
        lock (_frameLock)
            Array.Clear(_slots);
        FrameUpdated?.Invoke(Snapshot());
    }

    public void StartOutput(string protocol, string? target, int universe)
    {
        if (_outputTask is { IsCompleted: false })
            throw new InvalidOperationException("DMX output is already running.");

        protocol = protocol.ToLowerInvariant();
        if (protocol is not ("artnet" or "sacn"))
            throw new ArgumentException("Protocol must be artnet or sacn.", nameof(protocol));
        if (protocol == "artnet" && universe is < 0 or > 32767)
            throw new ArgumentOutOfRangeException(nameof(universe), "Art-Net universe must be between 0 and 32767.");
        if (protocol == "sacn" && universe is < 1 or > 63999)
            throw new ArgumentOutOfRangeException(nameof(universe), "sACN universe must be between 1 and 63999.");

        IPAddress? targetAddress = null;
        if (target is not null &&
            (!IPAddress.TryParse(target, out targetAddress) || targetAddress.AddressFamily != AddressFamily.InterNetwork))
            throw new ArgumentException("Target must be an IPv4 address.", nameof(target));
        if (protocol == "artnet" && targetAddress is null)
            throw new ArgumentException("Art-Net requires a target IPv4 address.", nameof(target));

        var endpoint = protocol == "artnet"
            ? new IPEndPoint(targetAddress!, 6454)
            : targetAddress is null
                ? new IPEndPoint(IPAddress.Parse($"239.255.{universe >> 8}.{universe & 0xff}"), 5568)
                : new IPEndPoint(targetAddress, 5568);

        _outputCancellation?.Dispose();
        _outputCancellation = new CancellationTokenSource();
        _outputTask = SendLoopAsync(protocol, universe, endpoint, _outputCancellation.Token);
    }

    public async Task StopOutputAsync()
    {
        if (_outputTask is null)
            return;

        _outputCancellation?.Cancel();
        try
        {
            await _outputTask;
        }
        finally
        {
            _outputCancellation?.Dispose();
            _outputCancellation = null;
            _outputTask = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopOutputAsync();
    }

    private async Task SendLoopAsync(string protocol, int universe, IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            byte sequence = 0;
            var interval = TimeSpan.FromSeconds(1.0 / FramesPerSecond);

            while (true)
            {
                var frameStart = Stopwatch.GetTimestamp();
                var slots = Snapshot();
                var packet = protocol == "artnet"
                    ? BuildArtNet(slots, universe, sequence++)
                    : BuildSacn(slots, universe, sequence++, _sourceCid);
                await udp.SendAsync(packet, endpoint, cancellationToken);

                var elapsed = Stopwatch.GetElapsedTime(frameStart);
                var remaining = interval - elapsed;
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            OutputFailed?.Invoke(exception);
        }
    }

    private static byte[] BuildArtNet(byte[] slots, int universe, byte sequence)
    {
        var packet = new byte[18 + SlotCount];
        Encoding.ASCII.GetBytes("Art-Net\0").CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8, 2), 0x5000);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10, 2), 14);
        packet[12] = sequence == 0 ? (byte)1 : sequence;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(14, 2), (ushort)universe);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16, 2), SlotCount);
        slots.CopyTo(packet, 18);
        return packet;
    }

    private static byte[] BuildSacn(byte[] slots, int universe, byte sequence, byte[] sourceCid)
    {
        var packet = new byte[126 + SlotCount];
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
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(123, 2), SlotCount + 1);
        packet[125] = 0;
        slots.CopyTo(packet, 126);
        return packet;
    }

    private static void WriteFlagsAndLength(byte[] packet, int offset, int length)
    {
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(offset, 2), (ushort)(0x7000 | length));
    }
}
