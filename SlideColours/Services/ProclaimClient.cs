using System.Net;
using System.Net.Http;
using System.Text.Json;
using SlideColours.Models;

namespace SlideColours.Services;

/// <summary>
/// Watches Proclaim's local remote (Settings → Remote → Enable, port 52195) and raises the same
/// two events ProPresenter does: a slide image arrived, or nothing is showing.
///
/// Read-only on purpose. Changing a slide needs a control token; Follow slide must not take over
/// the service. Requests from this computer don't need the remote password.
///
/// Connected means Proclaim answered. Not On Air is a normal answer (session returns 204) and
/// clears the slide colour. Connection refused means Proclaim is closed, which is the disconnected
/// state the Follow slide button already treats as unavailable.
/// </summary>
public class ProclaimClient
{
    private readonly AppSettings _settings;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _poll = new() { Timeout = TimeSpan.FromSeconds(75) };
    private CancellationTokenSource? _connectionCts;

    private string? _sessionId;
    private string? _stateKey;
    private long? _localRevision;
    private int _step;

    public event Action<bool>? ConnectionChanged;
    public event Action<byte[]>? SlideImageReceived;
    public event Action? SlideCleared;

    /// <summary>Whether Proclaim's local remote is answering. Reflects the last <see cref="ConnectionChanged"/>.</summary>
    public bool Connected { get; private set; }

    public ProclaimClient(AppSettings settings) => _settings = settings;

    private void SetConnected(bool connected)
    {
        Connected = connected;
        ConnectionChanged?.Invoke(connected);
    }

    /// <summary>
    /// Drops the current poll so the next attempt uses the saved host and port. The source being
    /// cancelled is disposed by the retry loop, so a call that races that swap simply finds nothing
    /// connected to drop.
    /// </summary>
    public void Reconnect()
    {
        try { _connectionCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public async Task RunAsync(CancellationToken appToken)
    {
        while (!appToken.IsCancellationRequested)
        {
            var connection = CancellationTokenSource.CreateLinkedTokenSource(appToken);
            _connectionCts = connection;
            var ct = connection.Token;

            try
            {
                await WatchAsync(ct);
            }
            catch (OperationCanceledException) when (appToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // Reconnect() — fall through and try the new address.
            }
            catch
            {
                // Connection refused, timed out, or a response we can't use.
            }
            finally
            {
                _connectionCts = null;
                connection.Dispose();
            }

            SetConnected(false);
            _sessionId = null;
            _stateKey = null;
            _localRevision = null;
            try { await Task.Delay(3000, appToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string? session = await GetSessionAsync(ct);
            SetConnected(true);

            if (session == null)
            {
                _sessionId = null;
                _localRevision = null;
                PublishClear("off");
                await Task.Delay(1000, ct);
                continue;
            }

            if (session != _sessionId)
            {
                _sessionId = session;
                _stateKey = null;
                _localRevision = null;
            }

            long started = Environment.TickCount64;
            try
            {
                await FollowAsync(session, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The long-poll is supposed to return within about a minute. A timeout means
                // "ask again", not "Proclaim has gone".
                continue;
            }

            _sessionId = null;
            _localRevision = null;
            PublishClear("off");
            // A session id that the status route immediately rejects must not spin.
            if (Environment.TickCount64 - started < 250)
                await Task.Delay(1000, ct);
        }
    }

    /// <summary>The current session id, or null when Proclaim is up and nothing is On Air.</summary>
    private async Task<string?> GetSessionAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync($"{BaseUrl()}/onair/session", ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
            return null;
        if ((int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new HttpRequestException($"Proclaim session returned {(int)response.StatusCode}.");
        response.EnsureSuccessStatusCode();

        string body = (await response.Content.ReadAsStringAsync(ct)).Trim().TrimStart('\uFEFF');
        if (body.Length == 0)
            return null;
        if (body[0] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(body); }
            catch { return body.Trim('"'); }
        }
        if (body[0] == '{')
        {
            using var json = JsonDocument.Parse(body);
            string id = Text(json.RootElement, "sessionId");
            return id.Length > 0 ? id : null;
        }
        return body;
    }

    /// <summary>
    /// Long-polls until this On Air session ends. A slide image is fetched for each new index.
    /// A quick screen (blank, logo, and the other real kinds) clears instead: the image route
    /// would still return the song or sermon sitting underneath, which is not what the audience
    /// is seeing. Kind "None" is a normal slide, not a quick screen.
    /// </summary>
    private async Task FollowAsync(string sessionId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            long started = Environment.TickCount64;
            if (!await PollOnceAsync(sessionId, ct))
                return;
            // A wrong revision comes straight back. Wait, or this loop would spin.
            if (Environment.TickCount64 - started < 250)
                await Task.Delay(1000, ct);
        }
    }

    /// <returns>False when the presentation is no longer On Air.</returns>
    private async Task<bool> PollOnceAsync(string sessionId, CancellationToken ct)
    {
        string url = $"{BaseUrl()}/onair/statusChanged";
        if (_localRevision is { } revision)
            url += $"?localRevision={revision}&step={_step}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("OnAirSessionId", sessionId);
        using var response = await _poll.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return false;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Proclaim status returned {(int)response.StatusCode}.");

        string body = await response.Content.ReadAsStringAsync(ct);
        using var json = JsonDocument.Parse(body);
        JsonElement root = json.RootElement;
        JsonElement status = Child(root, "status");

        long localRevision = Integer(root, "presentationLocalRevision");
        int step = (int)Integer(status, "revision");

        bool settled = await ApplyStatusAsync(sessionId, root, status, ct);
        if (settled)
        {
            _localRevision = localRevision;
            _step = step;
        }
        return true;
    }

    /// <summary>True once this status has been acted on, so the next poll can wait for a change.</summary>
    private async Task<bool> ApplyStatusAsync(string sessionId, JsonElement root, JsonElement status, CancellationToken ct)
    {
        string quick = QuickScreen(status);
        if (quick.Length > 0)
        {
            PublishClear("quick:" + quick);
            return true;
        }

        string itemId = Text(status, "itemId");
        if (itemId.Length == 0 || !TryInteger(status, "slideIndex", out long slideIndex))
        {
            PublishClear("noslide");
            return true;
        }

        string key = $"{Text(root, "presentationId")}:{itemId}:{slideIndex}";
        if (key == _stateKey)
            return true;

        byte[]? png = await FetchSlideAsync(sessionId, itemId, (int)slideIndex, ct);
        if (png == null)
            return false;

        PublishSlide(key, png);
        return true;
    }

    private async Task<byte[]?> FetchSlideAsync(string sessionId, string itemId, int slideIndex, CancellationToken ct)
    {
        string url =
            $"{BaseUrl()}/presentations/onair/items/{Uri.EscapeDataString(itemId)}/slides/{slideIndex}/image" +
            "?width=200&localRevision=0&longPolling=true";

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("OnAirSessionId", sessionId);
            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                int waitMs = 400;
                try
                {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    long estimate = Integer(json.RootElement, "completionEstimateMs");
                    if (estimate > 0)
                        waitMs = (int)Math.Clamp(estimate, 50, 2000);
                }
                catch
                {
                    // The estimate is optional. A short wait and one retry is enough.
                }
                await Task.Delay(waitMs, ct);
                continue;
            }

            if (response.StatusCode != HttpStatusCode.OK)
                return null;

            byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (IsImage(response, bytes))
                return bytes;
            return null;
        }
        return null;
    }

    private static bool IsImage(HttpResponseMessage response, byte[] bytes)
    {
        string? media = response.Content.Headers.ContentType?.MediaType;
        if (media != null && media.Contains("image", StringComparison.OrdinalIgnoreCase))
            return bytes.Length > 8;
        // PNG or JPEG, in case the server omits the content type.
        return bytes.Length > 8 && (
            (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) ||
            (bytes[0] == 0xFF && bytes[1] == 0xD8));
    }

    private void PublishSlide(string key, byte[] png)
    {
        if (key == _stateKey)
            return;
        _stateKey = key;
        SlideImageReceived?.Invoke(png);
    }

    private void PublishClear(string key)
    {
        if (key == _stateKey)
            return;
        _stateKey = key;
        SlideCleared?.Invoke();
    }

    private string BaseUrl()
    {
        string host = _settings.ProclaimHost?.Trim() ?? "";
        if (host.Length == 0)
            host = "127.0.0.1";
        int port = _settings.ProclaimPort is >= 1 and <= 65535 ? _settings.ProclaimPort : 52195;
        return $"http://{host}:{port}";
    }

    /// <summary>
    /// The quick screen the audience is seeing, or empty when this is an ordinary slide.
    /// Proclaim's kind enum starts at None, and that value is sent on every normal slide.
    /// </summary>
    private static string QuickScreen(JsonElement status)
    {
        string quick = Text(status, "quickScreenKind");
        if (quick.Length == 0)
            quick = Text(status, "quickScreen");
        if (quick.Equals("None", StringComparison.OrdinalIgnoreCase))
            return "";
        return quick;
    }

    /// <summary>Finds a property by name, ignoring case. The spec is PascalCase; the live service is camelCase.</summary>
    private static JsonElement Child(JsonElement obj, string name)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
        }
        return default;
    }

    private static string Text(JsonElement obj, string name)
    {
        JsonElement value = Child(obj, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }

    private static long Integer(JsonElement obj, string name)
    {
        TryInteger(obj, name, out long number);
        return number;
    }

    private static bool TryInteger(JsonElement obj, string name, out long number)
    {
        JsonElement value = Child(obj, name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number))
            return true;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number))
            return true;
        number = 0;
        return false;
    }
}
