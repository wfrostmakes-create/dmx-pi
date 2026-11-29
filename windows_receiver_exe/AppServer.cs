using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DmxPiReceiver;

internal sealed class AppServer : IAsyncDisposable
{
    private const int WebPort = 8080;
    private const int MaxBodyLength = 16384;
    private readonly TcpListener _listener = new(IPAddress.Any, WebPort);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly string _configPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DMX Pi Receiver", "web-config.json");
    private ReceiverConfig _config = new("COM3", "both", 0, 1, 30);
    private Task? _listenTask;

    public DmxReceiver Receiver { get; } = new();

    public Task StartAsync()
    {
        _config = LoadConfig();
        _listener.Start();
        _listenTask = ListenAsync(_cancellation.Token);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        _listener.Stop();
        if (_listenTask is not null)
        {
            try
            {
                await _listenTask;
            }
            catch (OperationCanceledException)
            {
            }
        }
        await Receiver.DisposeAsync();
        _cancellation.Dispose();
    }

    private async Task ListenAsync(CancellationToken token)
    {
        while (true)
        {
            var client = await _listener.AcceptTcpClientAsync(token);
            _ = Task.Run(() => HandleClientAsync(client, token), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(token);
                if (string.IsNullOrWhiteSpace(requestLine))
                    return;
                var requestParts = requestLine.Split(' ', 3);
                if (requestParts.Length < 2)
                    throw new BadRequestException("Invalid HTTP request line.");

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(token)))
                {
                    var separator = line.IndexOf(':');
                    if (separator > 0)
                        headers[line[..separator].Trim()] = line[(separator + 1)..].Trim();
                }

                if (requestParts[0] == "POST")
                    CheckOrigin(headers);

                object body;
                var status = 200;
                if (requestParts[0] == "GET" && requestParts[1] == "/")
                {
                    await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", SetupPage, token);
                    return;
                }
                if (requestParts[0] == "GET" && requestParts[1] == "/api/status")
                {
                    body = Status();
                }
                else if (requestParts[0] == "POST")
                {
                    var requestBody = await ReadBodyAsync(reader, headers, token);
                    switch (requestParts[1])
                    {
                        case "/api/config":
                            if (Receiver.IsRunning)
                                throw new InvalidOperationException("Stop the DMX receiver before changing saved settings.");
                            _config = ParseConfig(requestBody);
                            SaveConfig();
                            body = Status();
                            break;
                        case "/api/start":
                            _config = ParseConfig(requestBody);
                            SaveConfig();
                            await Receiver.StartAsync(_config);
                            body = Status();
                            break;
                        case "/api/stop":
                            await Receiver.StopAsync();
                            body = Status();
                            break;
                        default:
                            status = 404;
                            body = new { error = "Not found." };
                            break;
                    }
                }
                else
                {
                    status = 404;
                    body = new { error = "Not found." };
                }

                await WriteResponseAsync(
                    stream,
                    status,
                    "application/json; charset=utf-8",
                    JsonSerializer.Serialize(body),
                    token);
            }
            catch (BadRequestException exception)
            {
                await TryWriteErrorAsync(client, 400, exception.Message, token);
            }
            catch (ArgumentException exception)
            {
                await TryWriteErrorAsync(client, 400, exception.Message, token);
            }
            catch (JsonException exception)
            {
                await TryWriteErrorAsync(client, 400, $"Invalid JSON request: {exception.Message}", token);
            }
            catch (InvalidOperationException exception)
            {
                await TryWriteErrorAsync(client, 409, exception.Message, token);
            }
            catch (SocketException exception)
            {
                await TryWriteErrorAsync(client, 500, exception.Message, token);
            }
            catch (System.ComponentModel.Win32Exception exception)
            {
                await TryWriteErrorAsync(client, 500, exception.Message, token);
            }
            catch (IOException exception)
            {
                await TryWriteErrorAsync(client, 500, exception.Message, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }
    }

    private async Task<string> ReadBodyAsync(StreamReader reader, Dictionary<string, string> headers, CancellationToken token)
    {
        if (!headers.TryGetValue("Content-Length", out var lengthText) ||
            !int.TryParse(lengthText, out var length) ||
            length <= 0 ||
            length > MaxBodyLength)
            throw new BadRequestException("A valid JSON request body is required.");

        var buffer = new char[length];
        var offset = 0;
        while (offset < buffer.Length)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), token);
            if (count == 0)
                throw new BadRequestException("Request body ended unexpectedly.");
            offset += count;
        }

        return new string(buffer);
    }

    private static void CheckOrigin(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Origin", out var origin))
            return;
        if (!headers.TryGetValue("Host", out var host) || !string.Equals(origin, $"http://{host}", StringComparison.OrdinalIgnoreCase))
            throw new BadRequestException("Cross-origin setup requests are not allowed.");
    }

    private async Task TryWriteErrorAsync(TcpClient client, int status, string message, CancellationToken token)
    {
        if (!client.Connected)
            return;
        try
        {
            await WriteResponseAsync(client.GetStream(), status, "application/json; charset=utf-8",
                JsonSerializer.Serialize(new { error = message }), token);
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
    }

    private static async Task WriteResponseAsync(Stream stream, int status, string contentType, string content, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 404 => "Not Found", 409 => "Conflict", _ => "Internal Server Error" };
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {bytes.Length}\r\n" +
            "Connection: close\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "X-Frame-Options: DENY\r\n" +
            "Cache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(bytes, token);
    }

    private object Status()
    {
        return new
        {
            running = Receiver.IsRunning,
            config = new
            {
                port = _config.Port,
                protocol = _config.Protocol,
                artnet_universe = _config.ArtNetUniverse,
                sacn_universe = _config.SacnUniverse,
                fps = _config.Fps
            },
            available_ports = DmxReceiver.GetSerialPorts(),
            error = Receiver.State.StartsWith("Receiver error:", StringComparison.Ordinal) ||
                Receiver.State.StartsWith("Receiver stopped with error:", StringComparison.Ordinal)
                ? Receiver.State
                : ""
        };
    }

    private ReceiverConfig LoadConfig()
    {
        if (!File.Exists(_configPath))
            return _config;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_configPath));
            return NormalizeConfig(document.RootElement);
        }
        catch (Exception exception) when (exception is IOException or JsonException or ArgumentException)
        {
            throw new InvalidOperationException($"Could not load saved setup at {_configPath}: {exception.Message}", exception);
        }
    }

    private void SaveConfig()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
        var tempPath = _configPath + ".tmp";
        var json = JsonSerializer.Serialize(new
        {
            port = _config.Port,
            protocol = _config.Protocol,
            artnet_universe = _config.ArtNetUniverse,
            sacn_universe = _config.SacnUniverse,
            fps = _config.Fps
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _configPath, true);
    }

    private static ReceiverConfig NormalizeConfig(JsonElement json)
    {
        var port = json.TryGetProperty("port", out var portValue) ? portValue.GetString() : null;
        var protocol = json.TryGetProperty("protocol", out var protocolValue) ? protocolValue.GetString() : null;
        var artnet = json.TryGetProperty("artnet_universe", out var artnetValue) ? artnetValue.GetInt32() : 0;
        var sacn = json.TryGetProperty("sacn_universe", out var sacnValue) ? sacnValue.GetInt32() : 1;
        var fps = json.TryGetProperty("fps", out var fpsValue) ? fpsValue.GetInt32() : 30;
        var config = new ReceiverConfig(port ?? "", protocol ?? "", artnet, sacn, fps);
        DmxReceiver.ValidateConfig(config);
        return config;
    }

    private static ReceiverConfig ParseConfig(string json)
    {
        using var document = JsonDocument.Parse(json);
        return NormalizeConfig(document.RootElement);
    }

    private sealed class BadRequestException : Exception
    {
        public BadRequestException(string message) : base(message)
        {
        }
    }

    private static readonly string SetupPage = """
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>DMX Receiver Setup</title><style>
:root{font:16px system-ui,sans-serif;color-scheme:light dark}body{max-width:720px;margin:2rem auto;padding:0 1rem}
h1{margin-bottom:.3rem}.note,#status{padding:.8rem 1rem;border-radius:.5rem;background:#8882}
.note{border-left:4px solid #d99000}form{display:grid;grid-template-columns:1fr 1fr;gap:1rem;margin:1.5rem 0}
label{display:grid;gap:.35rem}input,select,button{font:inherit;padding:.55rem}.actions{display:flex;gap:.75rem;margin-bottom:1rem}
#error{color:#d33;white-space:pre-wrap}@media(max-width:560px){form{grid-template-columns:1fr}}
</style></head><body>
<h1>Windows DMX Receiver</h1><p>Configure this PC's USB-DMX adapter and network input.</p>
<p class="note"><strong>Trusted network only:</strong> there is no password. Anyone who can reach this page can change settings and control DMX. Do not expose port 8080 to the internet.</p>
<form id="settings">
<label>USB serial device<select id="port" required></select></label>
<label>Network protocol<select id="protocol"><option value="both">Art-Net and sACN</option><option value="artnet">Art-Net only</option><option value="sacn">sACN only</option></select></label>
<label>Art-Net universe / Port-Address (0-32767)<input id="artnet_universe" type="number" min="0" max="32767" required></label>
<label>sACN universe (1-63999)<input id="sacn_universe" type="number" min="1" max="63999" required></label>
<label>DMX refresh rate (1-44 fps)<input id="fps" type="number" min="1" max="44" required></label></form>
<div class="actions"><button id="save" type="button">Save settings</button><button id="start" type="button">Save and start</button><button id="stop" type="button">Stop receiver</button></div>
<p id="status" role="status">Loading status…</p><p id="error" role="alert"></p>
<script>
const form=document.getElementById("settings"),statusBox=document.getElementById("status"),errorBox=document.getElementById("error");
const fields=["port","protocol","artnet_universe","sacn_universe","fps"];
function settings(){return {port:document.getElementById("port").value,protocol:document.getElementById("protocol").value,
artnet_universe:Number(document.getElementById("artnet_universe").value),sacn_universe:Number(document.getElementById("sacn_universe").value),
fps:Number(document.getElementById("fps").value)}}
function apply(data){for(const name of fields){const el=document.getElementById(name);if(document.activeElement!==el&&data.config[name]!==undefined)el.value=data.config[name]}
const port=document.getElementById("port"),previous=port.value;port.replaceChildren(...data.available_ports.map(p=>new Option(p,p)));
if(previous&&!data.available_ports.includes(previous))port.add(new Option(previous,previous));if(previous)port.value=previous;
statusBox.textContent=data.running?`Receiver running: ${data.config.protocol}, ${data.config.port}, ${data.config.fps} fps`:"Receiver stopped";
errorBox.textContent=data.error||"";document.getElementById("start").disabled=data.running;document.getElementById("stop").disabled=!data.running}
async function request(path,body){errorBox.textContent="";const response=await fetch(path,{method:body===undefined?"GET":"POST",
headers:body===undefined?{}:{"Content-Type":"application/json"},body:body===undefined?undefined:JSON.stringify(body)});
const data=await response.json();if(!response.ok)throw new Error(data.error||`Request failed (${response.status})`);apply(data)}
document.getElementById("save").onclick=async()=>{if(!form.reportValidity())return;try{await request("/api/config",settings())}catch(e){errorBox.textContent=e.message}};
document.getElementById("start").onclick=async()=>{if(!form.reportValidity())return;try{await request("/api/start",settings())}catch(e){errorBox.textContent=e.message}};
document.getElementById("stop").onclick=async()=>{try{await request("/api/stop",{})}catch(e){errorBox.textContent=e.message}};
request("/api/status").catch(e=>errorBox.textContent=e.message);setInterval(()=>request("/api/status").catch(e=>errorBox.textContent=e.message),2000);
</script></body></html>
""";
}
