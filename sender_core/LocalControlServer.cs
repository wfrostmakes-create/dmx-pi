using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DmxSender.Core;

public sealed class LocalControlServer : IAsyncDisposable
{
    public const int DefaultPort = 47652;

    private readonly DmxEngine _engine;
    private readonly TcpListener _listener = new(IPAddress.Loopback, DefaultPort);
    private CancellationTokenSource? _cancellation;
    private Task? _serverTask;

    public LocalControlServer(DmxEngine engine)
    {
        _engine = engine;
    }

    public void Start()
    {
        if (_serverTask is { IsCompleted: false })
            return;

        _listener.Start();
        _cancellation = new CancellationTokenSource();
        _serverTask = ListenAsync(_cancellation.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (_serverTask is null)
            return;

        _cancellation?.Cancel();
        _listener.Stop();
        try
        {
            await _serverTask;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _serverTask = null;
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
            await HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var line = await reader.ReadLineAsync(cancellationToken);

        try
        {
            if (string.IsNullOrWhiteSpace(line))
                throw new ArgumentException("Expected one JSON update per connection.");

            var request = JsonSerializer.Deserialize<ControlRequest>(line, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? throw new ArgumentException("Request body must be a JSON object.");

            if (string.Equals(request.Action, "get", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Channel.HasValue || request.Value.HasValue || request.Channels is not null)
                    throw new ArgumentException("A get request cannot include channel updates.");
                var values = _engine.Snapshot().Select(value => (int)value).ToArray();
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = true, channels = values }));
                return;
            }

            if (request.Action is not null)
                throw new ArgumentException("Supported action is get.");

            if (request.Channels is not null)
            {
                if (request.Channel.HasValue || request.Value.HasValue)
                    throw new ArgumentException("Send either channel/value or channels, not both.");
                _engine.SetChannels(request.Channels);
            }
            else if (request.Channel.HasValue && request.Value.HasValue)
            {
                _engine.SetChannel(request.Channel.Value, request.Value.Value);
            }
            else
            {
                throw new ArgumentException("Expected channel and value, or a channels object.");
            }

            await writer.WriteLineAsync("{\"ok\":true}");
        }
        catch (JsonException exception)
        {
            await WriteErrorAsync(writer, exception.Message);
        }
        catch (ArgumentException exception)
        {
            await WriteErrorAsync(writer, exception.Message);
        }
    }

    private static Task WriteErrorAsync(StreamWriter writer, string message)
    {
        var response = JsonSerializer.Serialize(new { ok = false, error = message });
        return writer.WriteLineAsync(response);
    }

    private sealed record ControlRequest(int? Channel, int? Value, Dictionary<int, int>? Channels, string? Action);
}
