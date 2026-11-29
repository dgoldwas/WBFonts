using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Core.Bridge;

/// <summary>
/// A local connection Adobe plug-ins (and other tools) use to find and activate the fonts a document needs.
///
/// It is a WebSocket on 127.0.0.1 (and [::1]) only, while WBFonts runs. The port and a random key are written to bridge.json in the
/// data folder; a client's first message must carry the key. Upgrades from web pages (an http or https Origin) are
/// refused, so a website cannot reach it. Messages are JSON objects with an "id" the reply repeats:
///
///   → { "id": 1, "op": "hello", "token": "…", "client": "photoshop" }
///   ← { "id": 1, "ok": true, "app": "WBFonts", "version": "…", "protocol": 1 }
///   → { "id": 2, "op": "resolve", "fonts": [ { "ps": "Helvetica-Bold", "family": "Helvetica", "style": "Bold" } ] }
///   ← { "id": 2, "ok": true, "results": [ { "ps": "Helvetica-Bold", "status": "found", "name": "Helvetica Bold", "type1": false } ] }
///   → { "id": 3, "op": "activate", "document": "poster.indd", "fonts": [ … ] }
///   ← { "id": 3, "ok": true, "activated": 2, "results": [ … ] }
///
/// Statuses: found (in a library, not active), available (active, in Windows, or synced by Adobe), activated,
/// turnedOffInWindows, fileMissing, notFound. "resolve" never changes anything; "activate" activates (Permanent)
/// what was found.
/// </summary>
public sealed class FontBridge : IDisposable
{
    public const int DefaultPort = 48620;
    public const int Protocol = 1;
    public const string FileName = "bridge.json";

    private readonly FontFinder _finder;
    private readonly string _dataFolder;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _work = new(1, 1); // one request at a time touches the catalogue
    private TcpListener? _listener;
    private TcpListener? _listener6; // [::1] on the same port: Adobe plug-ins connect to "localhost", which may resolve to IPv6

    public int Port { get; private set; }
    public string Token { get; }
    /// <summary>
    /// Raised (on a worker thread) after a client asked to activate fonts and WBFonts activated at least one: the
    /// document name the client gave, the client ("photoshop", "indesign"), and the names of the fonts activated.
    /// </summary>
    public event Action<BridgeActivation>? Activated;

    public FontBridge(FontFinder finder, string dataFolder, string? token = null)
    {
        _finder = finder;
        _dataFolder = dataFolder;
        Token = token ?? ExistingToken(dataFolder) ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    }

    private static string? ExistingToken(string folder)
    {
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, FileName)));
            return json?["token"]?.GetValue<string>() is { Length: >= 32 } t ? t : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>Starts listening on the first free port from <paramref name="port"/> (0 picks any) and writes bridge.json.</summary>
    public void Start(int port = DefaultPort)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, port == 0 ? 0 : port + attempt);
                _listener.Start();
                break;
            }
            catch (SocketException) when (port != 0 && attempt < 9) { }
        }
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        try
        {
            _listener6 = new TcpListener(IPAddress.IPv6Loopback, Port);
            _listener6.Start();
        }
        catch (SocketException) { _listener6 = null; } // no IPv6, or the port is taken there; IPv4 still works
        Directory.CreateDirectory(_dataFolder);
        File.WriteAllText(Path.Combine(_dataFolder, FileName), JsonSerializer.Serialize(new { port = Port, token = Token, protocol = Protocol }));
        _ = AcceptLoop(_listener);
        if (_listener6 is not null) _ = AcceptLoop(_listener6);
    }

    private async Task AcceptLoop(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = Serve(client);
        }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var headers = await ReadHeaders(stream);
                if (headers is null) return;
                if (!headers.TryGetValue("sec-websocket-key", out string? key)
                    || !(headers.GetValueOrDefault("upgrade") ?? "").Equals("websocket", StringComparison.OrdinalIgnoreCase))
                {
                    await Reply(stream, "400 Bad Request", "WBFonts font bridge: connect with a WebSocket.");
                    return;
                }
                // Web pages send their own http(s) origin; refuse them so no website can drive WBFonts.
                if (headers.TryGetValue("origin", out string? origin) && (origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                                                          || origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    await Reply(stream, "403 Forbidden", "Web pages cannot use the WBFonts font bridge.");
                    return;
                }
                string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                                                          $"Sec-WebSocket-Accept: {accept}\r\n\r\n");
                await stream.WriteAsync(response, _stop.Token);
                using var socket = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));
                await Talk(socket);
            }
            catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException or SocketException) { }
        }
    }

    private static async Task<Dictionary<string, string>?> ReadHeaders(NetworkStream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (buffer.Count < 16384)
        {
            if (await stream.ReadAsync(one) == 0) return null;
            buffer.Add(one[0]);
            int n = buffer.Count;
            if (n >= 4 && buffer[n - 4] == '\r' && buffer[n - 3] == '\n' && buffer[n - 2] == '\r' && buffer[n - 1] == '\n') break;
        }
        var lines = Encoding.ASCII.GetString(buffer.ToArray()).Split("\r\n");
        if (!lines[0].StartsWith("GET ", StringComparison.Ordinal)) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return headers;
    }

    private static Task Reply(NetworkStream stream, string status, string body) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}")).AsTask();

    private async Task Talk(WebSocket socket)
    {
        bool greeted = false;
        string client = "";
        var buffer = new byte[64 * 1024];
        while (socket.State == WebSocketState.Open && !_stop.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(buffer, _stop.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                    return;
                }
                message.Write(buffer, 0, received.Count);
                if (message.Length > 4 * 1024 * 1024) { await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "", CancellationToken.None); return; }
            } while (!received.EndOfMessage);

            JsonObject reply;
            JsonNode? id = null;
            try
            {
                var request = JsonNode.Parse(message.ToArray()) as JsonObject ?? throw new JsonException("A request is a JSON object.");
                id = request["id"]?.DeepClone();
                string op = request["op"]?.GetValue<string>() ?? "";
                if (!greeted)
                {
                    if (op != "hello" || request["token"]?.GetValue<string>() != Token)
                    {
                        await Send(socket, new JsonObject { ["id"] = id, ["ok"] = false, ["error"] = "The first message must be hello with the key from bridge.json." });
                        await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "unauthorised", CancellationToken.None);
                        return;
                    }
                    greeted = true;
                    client = Text(request, "client") ?? "";
                }
                reply = await Handle(op, request, client);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                reply = new JsonObject { ["ok"] = false, ["error"] = ex.Message };
            }
            reply["id"] = id;
            await Send(socket, reply);
        }
    }

    private static Task Send(WebSocket socket, JsonObject message) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);

    private async Task<JsonObject> Handle(string op, JsonObject request, string client)
    {
        switch (op)
        {
            case "hello":
                return new JsonObject { ["ok"] = true, ["app"] = "WBFonts", ["version"] = typeof(FontBridge).Assembly.GetName().Version?.ToString(), ["protocol"] = Protocol };
            case "resolve":
            case "activate":
            {
                var fonts = (request["fonts"] as JsonArray ?? throw new JsonException("\"fonts\" is a list of { ps, family, style }."))
                    .OfType<JsonObject>()
                    .Select(f => new DocumentFont(Text(f, "ps"), Text(f, "family"), Text(f, "style")))
                    .Where(f => f.PostScriptName is not null || f.Family is not null).ToList();
                await _work.WaitAsync(_stop.Token);
                try
                {
                    if (op == "resolve") return Results(_finder.Find(fonts), activated: null);
                    var result = WBFonts.Core.Activation.ActivationService.ForPlugin(() => _finder.ActivateFor(fonts));
                    WBFonts.Core.Activation.SessionFonts.Forget(); // what Windows has loaded just changed
                    var reply = Results(result.Matches, result.Activated);
                    if (result.Problems.Count > 0) reply["problems"] = new JsonArray(result.Problems.Select(p => (JsonNode?)p).ToArray());
                    if (result.AddedFromFontFolder is { } added) reply["addedToSet"] = added.SetName; // found in the font folder, in no library
                    var activated = result.Matches.Where(m => m.Status == FindStatus.Found && m.Face is not null).ToList();
                    var names = activated.Select(m => m.Face!.FullName).Distinct().ToList();
                    var addedNames = activated.Where(result.WasAdded).Select(m => m.Face!.FullName).Distinct().ToList();
                    if (names.Count > 0) Activated?.Invoke(new BridgeActivation(Text(request, "document") ?? "", client, names)
                        { AddedToSet = result.AddedFromFontFolder?.SetName, Added = addedNames });
                    return reply;
                }
                finally { _work.Release(); }
            }
            default:
                return new JsonObject { ["ok"] = false, ["error"] = $"Unknown op \"{op}\"; use hello, resolve or activate." };
        }
    }

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static JsonObject Results(IReadOnlyList<FontMatch> matches, int? activated)
    {
        var list = new JsonArray();
        foreach (var m in matches)
        {
            string status = m.Status switch
            {
                FindStatus.Found => activated is null ? "found" : "activated",
                FindStatus.Available => "available",
                FindStatus.TurnedOffInWindows => "turnedOffInWindows",
                FindStatus.FileMissing => "fileMissing",
                _ => "notFound",
            };
            var item = new JsonObject { ["ps"] = m.Wanted.PostScriptName, ["family"] = m.Wanted.Family, ["style"] = m.Wanted.Style, ["status"] = status };
            if (m.Face is not null)
            {
                item["name"] = m.Face.FullName;
                item["type1"] = m.IsType1;
                // The face WBFonts chose may have a different PostScript name (matched ignoring spacing and case, or by
                // family and style). Adobe apps look fonts up by exact name, so the plug-ins need to know.
                item["matchPs"] = m.Face.PostScriptName;
                item["matchFamily"] = m.Face.Family;
                item["matchStyle"] = m.Face.Style;
                item["how"] = m.How;
                // Photoshop loads OpenType PS (CFF) fonts only when it starts, so the plug-in needs the format too.
                item["cff"] = m.Face.Format == FontFormat.OpenTypePS;
                // Another program (or another copy) may have a different file loaded under the same names, which apps
                // would then use instead: Monotype Connect's FMCore.exe did that with old Type 1 copies.
                if (m.Status is FindStatus.Found or FindStatus.Available && WBFonts.Core.Activation.SessionFonts.Find(m.Face) is { } conflict)
                    item["conflict"] = new JsonObject
                    {
                        ["text"] = conflict.Describe(m.Face.PostScriptName.Length > 0 ? m.Face.PostScriptName : m.Face.FullName),
                        ["type1"] = conflict.Type1,
                        ["loader"] = conflict.LikelyLoader,
                    };
            }
            list.Add(item);
        }
        var reply = new JsonObject { ["ok"] = true, ["results"] = list };
        if (activated is not null) reply["activated"] = activated;
        return reply;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        try { _listener6?.Stop(); } catch (SocketException) { }
    }
}

/// <summary>Fonts a plug-in had WBFonts activate for a document.</summary>
public sealed record BridgeActivation(string Document, string Client, IReadOnlyList<string> Fonts)
{
    /// <summary>The "Auto Added" set fonts found in the font folder (and in no library) were added to, if any were.</summary>
    public string? AddedToSet { get; init; }
    /// <summary>Which of <see cref="Fonts"/> were added from the font folder.</summary>
    public IReadOnlyList<string> Added { get; init; } = Array.Empty<string>();
}
