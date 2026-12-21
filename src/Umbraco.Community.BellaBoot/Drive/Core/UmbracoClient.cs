using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Management API client. Auth: OAuth2 client_credentials against
/// POST {BaseUrl}/umbraco/management/api/v1/security/back-office/token (form: grant_type, client_id, client_secret).
/// Token is cached in memory and on disk ({ConfigDir}/tokens/&lt;sha1(baseUrl|clientId)&gt;.json) until 30s before expiry;
/// on a 401 the token is refreshed once and the request retried.
///
/// Path rules for every method taking `path`:
///   "/umbraco/..."   → used as-is relative to BaseUrl
///   anything else    → prefixed with "/umbraco/management/api/v1/" (leading slash optional),
///                      e.g. "document-type/root" or "/document/{id}".
/// `body`: null | JsonNode | string (sent verbatim as JSON) | any object (System.Text.Json, camelCase, nulls omitted).
/// Query values that are null are skipped.
///
/// The disk token cache is skipped entirely when a custom HttpMessageHandler is injected (tests),
/// so tests never read or write ~/.belladrive/tokens.
/// </summary>
public sealed class UmbracoClient : IDisposable
{
    private const string ApiPrefix = "/umbraco/management/api/v1/";
    private const string TokenPath = "/umbraco/management/api/v1/security/back-office/token";
    private static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(30);

    private readonly ConnectionSettings _settings;
    private readonly HttpClient _http;
    private readonly bool _verbose;
    private readonly bool _useDiskCache;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenExpiresAt;

    public UmbracoClient(ConnectionSettings settings, HttpMessageHandler? handler = null, bool verbose = false)
    {
        _settings = settings with { BaseUrl = settings.BaseUrl.TrimEnd('/') };
        _verbose = verbose;
        _useDiskCache = handler is null;

        if (handler is null)
        {
            var own = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
            if (settings.Insecure)
                own.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
            _http = new HttpClient(own, disposeHandler: true);
        }
        else
        {
            _http = new HttpClient(handler, disposeHandler: false);
        }
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"bellaboot-drive/{typeof(UmbracoClient).Assembly.GetName().Version?.ToString(3) ?? "0"}");
    }

    /// <summary>ConnectionResolver.Resolve + verbose flag from GlobalOptions.</summary>
    public static UmbracoClient FromParseResult(ParseResult parseResult)
    {
        var settings = ConnectionResolver.Resolve(parseResult);
        bool verbose;
        try { verbose = parseResult.GetValue(GlobalOptions.Verbose); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { verbose = false; }
        return new UmbracoClient(settings, null, verbose);
    }

    public ConnectionSettings Settings => _settings;

    // =====================================================================================
    // Token
    // =====================================================================================

    /// <summary>Throws CliException(ExitCodes.Auth) with the server's error_description on failure.</summary>
    public Task<string> GetAccessTokenAsync(CancellationToken ct = default) => GetTokenAsync(forceRefresh: false, ct);

    private async Task<string> GetTokenAsync(bool forceRefresh, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (forceRefresh)
            {
                _token = null;
                DeleteDiskToken();
            }

            if (_token is not null && DateTimeOffset.UtcNow < _tokenExpiresAt - ExpirySkew) return _token;

            if (!forceRefresh && TryReadDiskToken(out var cached, out var cachedExpiry))
            {
                _token = cached;
                _tokenExpiresAt = cachedExpiry;
                return cached;
            }

            var (token, expiresAt) = await RequestTokenAsync(ct);
            _token = token;
            _tokenExpiresAt = expiresAt;
            WriteDiskToken(token, expiresAt);
            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<(string Token, DateTimeOffset ExpiresAt)> RequestTokenAsync(CancellationToken ct)
    {
        var url = _settings.BaseUrl + TokenPath;
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _settings.ClientId,
                ["client_secret"] = _settings.ClientSecret,
            }),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await SendRawAsync(request, ct);
        var text = response.Content is null ? "" : await response.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try { json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text); }
        catch (JsonException) { }

        if (!response.IsSuccessStatusCode)
        {
            var desc = Str(json, "error_description") ?? Str(json, "detail") ?? Str(json, "title");
            var err = Str(json, "error");
            var message = $"Authentication failed: POST token → {(int)response.StatusCode} {response.ReasonPhrase}";
            if (err is not null) message += $": {err}";
            if (desc is not null) message += $": {desc}";
            message += AuthHint((int)response.StatusCode, err);
            JsonNode? details = json ?? (string.IsNullOrWhiteSpace(text) ? null : JsonValue.Create(Truncate(text, 2000)));
            throw new CliException(ExitCodes.Auth, message, details);
        }

        var token = Str(json, "access_token");
        if (string.IsNullOrEmpty(token))
            throw new CliException(ExitCodes.Auth,
                $"Token endpoint {url} answered {(int)response.StatusCode} but without an access_token. Is this an Umbraco v14+ site?",
                string.IsNullOrWhiteSpace(text) ? null : JsonValue.Create(Truncate(text, 2000)));

        var expiresIn = 300d;
        if (json?["expires_in"] is JsonValue ev)
        {
            if (ev.TryGetValue<double>(out var d)) expiresIn = d;
            else if (ev.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var ds)) expiresIn = ds;
        }
        return (token, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
    }

    private string AuthHint(int status, string? error)
    {
        var hints = new List<string>();
        if (!_settings.ClientId.StartsWith("umbraco-back-office-", StringComparison.Ordinal))
            hints.Add("API user client ids start with \"umbraco-back-office-\"");
        if (status == 404)
            hints.Add("token endpoint not found — is this an Umbraco v14+ site and is the base URL the site root?");
        else if (error is "invalid_client" || status is 400 or 401)
            hints.Add("check the client id/secret and that the API user has a client credential configured");
        return hints.Count == 0 ? "" : $" (hint: {string.Join("; ", hints)})";
    }

    // ---- disk cache ----------------------------------------------------------------------

    private string TokenFile
    {
        get
        {
            var hash = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes($"{_settings.BaseUrl}|{_settings.ClientId}")));
            return Path.Combine(ProfileStore.ConfigDir, "tokens", hash + ".json");
        }
    }

    private bool TryReadDiskToken(out string token, out DateTimeOffset expiresAt)
    {
        token = "";
        expiresAt = default;
        if (!_useDiskCache) return false;
        try
        {
            var path = TokenFile;
            if (!File.Exists(path)) return false;
            var node = JsonNode.Parse(File.ReadAllText(path));
            var t = Str(node, "accessToken");
            var e = Str(node, "expiresAt");
            if (string.IsNullOrEmpty(t) || !DateTimeOffset.TryParse(e, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var exp)) return false;
            if (DateTimeOffset.UtcNow >= exp - ExpirySkew) return false;
            token = t;
            expiresAt = exp;
            if (_verbose) Output.Info("· using cached access token");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void WriteDiskToken(string token, DateTimeOffset expiresAt)
    {
        if (!_useDiskCache) return;
        try
        {
            var path = TokenFile;
            PrivateFile.CreateDirectory(Path.GetDirectoryName(path)!);
            var node = new JsonObject { ["accessToken"] = token, ["expiresAt"] = expiresAt.UtcDateTime.ToString("O") };
            PrivateFile.WriteAllText(path, node.ToJsonString());
        }
        catch
        {
            // cache is best effort
        }
    }

    private void DeleteDiskToken()
    {
        if (!_useDiskCache) return;
        try { File.Delete(TokenFile); } catch { /* best effort */ }
    }

    // =====================================================================================
    // Requests
    // =====================================================================================

    /// <summary>Raw send; never throws for non-2xx (network failures → CliException(ApiError)).</summary>
    public async Task<ApiResponse> SendAsync(HttpMethod method, string path, object? body = null,
        IDictionary<string, string?>? query = null, CancellationToken ct = default)
    {
        var url = BuildUrl(path, query);
        using var response = await SendAuthorizedAsync(method, url, () => CreateJsonContent(body), ct);
        return await ToApiResponseAsync(response, ct);
    }

    // --- convenience: all throw ApiException on non-2xx ---------------------------------
    public async Task<JsonNode?> GetAsync(string path, IDictionary<string, string?>? query = null, CancellationToken ct = default)
        => EnsureSuccess(HttpMethod.Get, path, await SendAsync(HttpMethod.Get, path, null, query, ct)).Json;

    public async Task<ApiResponse> PostAsync(string path, object? body, IDictionary<string, string?>? query = null, CancellationToken ct = default)
        => EnsureSuccess(HttpMethod.Post, path, await SendAsync(HttpMethod.Post, path, body, query, ct));

    public async Task<ApiResponse> PutAsync(string path, object? body, IDictionary<string, string?>? query = null, CancellationToken ct = default)
        => EnsureSuccess(HttpMethod.Put, path, await SendAsync(HttpMethod.Put, path, body, query, ct));

    public async Task<ApiResponse> DeleteAsync(string path, IDictionary<string, string?>? query = null, CancellationToken ct = default)
        => EnsureSuccess(HttpMethod.Delete, path, await SendAsync(HttpMethod.Delete, path, null, query, ct));

    /// <summary>
    /// Multipart/form-data POST (used for temporary-file uploads: path "temporary-file",
    /// fields { "Id": guid }, file part named "File"). Throws ApiException on non-2xx.
    /// </summary>
    public async Task<ApiResponse> PostMultipartAsync(string path, IDictionary<string, string> fields,
        string fileFieldName, string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
            throw new CliException(ExitCodes.Usage, $"File not found: {Path.GetFullPath(filePath)}");

        HttpContent Build()
        {
            var form = new MultipartFormDataContent();
            foreach (var (key, value) in fields) form.Add(new StringContent(value ?? ""), key);
            var file = new StreamContent(File.OpenRead(filePath));
            file.Headers.ContentType = new MediaTypeHeaderValue(GuessContentType(filePath));
            form.Add(file, fileFieldName, Path.GetFileName(filePath));
            return form;
        }

        var url = BuildUrl(path, null);
        using var response = await SendAuthorizedAsync(HttpMethod.Post, url, Build, ct);
        return EnsureSuccess(HttpMethod.Post, path, await ToApiResponseAsync(response, ct));
    }

    /// <summary>GET returning raw bytes (e.g. media file download / openapi spec). Throws ApiException on non-2xx.</summary>
    public async Task<byte[]> GetBytesAsync(string path, CancellationToken ct = default)
    {
        var url = BuildUrl(path, null);
        using var response = await SendAuthorizedAsync(HttpMethod.Get, url, () => null, ct);
        if (!response.IsSuccessStatusCode)
            EnsureSuccess(HttpMethod.Get, path, await ToApiResponseAsync(response, ct));
        return response.Content is null ? [] : await response.Content.ReadAsByteArrayAsync(ct);
    }

    public void Dispose()
    {
        _http.Dispose();
        _tokenLock.Dispose();
    }

    // =====================================================================================
    // Internals
    // =====================================================================================

    /// <summary>Sends with a bearer token; on 401 refreshes the token once and retries.</summary>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(HttpMethod method, string url, Func<HttpContent?> content, CancellationToken ct)
    {
        var token = await GetTokenAsync(forceRefresh: false, ct);
        var response = await SendRawAsync(CreateRequest(method, url, token, content()), ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

        response.Dispose();
        if (_verbose) Output.Info("· 401 — refreshing access token and retrying once");
        token = await GetTokenAsync(forceRefresh: true, ct);
        return await SendRawAsync(CreateRequest(method, url, token, content()), ct);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string token, HttpContent? content)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));
        return request;
    }

    /// <summary>Single HTTP exchange with verbose logging and network-error mapping. Disposes the request.</summary>
    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var display = request.RequestUri?.ToString() ?? "";
        if (_verbose) Output.Info($"→ {request.Method.Method} {display}");
        var sw = Stopwatch.StartNew();
        try
        {
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (_verbose) Output.Info($"← {(int)response.StatusCode} {response.ReasonPhrase} ({sw.ElapsedMilliseconds} ms)");
            return response;
        }
        catch (HttpRequestException e)
        {
            if (_verbose) Output.Info($"← failed ({sw.ElapsedMilliseconds} ms): {e.Message}");
            var tls = IsTlsFailure(e);
            var hint = tls && !_settings.Insecure ? " (TLS certificate problem — pass --insecure / -k for self-signed dev certificates)" : "";
            var inner = e.InnerException is null ? "" : $" ({e.InnerException.Message})";
            throw new CliException(ExitCodes.ApiError,
                $"Could not reach {request.Method.Method} {display}: {e.Message}{inner}{hint}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CliException(ExitCodes.ApiError,
                $"Timed out after {_http.Timeout.TotalSeconds:0}s waiting for {request.Method.Method} {display}");
        }
        finally
        {
            request.Dispose();
        }
    }

    private static bool IsTlsFailure(Exception e)
    {
        for (var x = e.InnerException; x is not null; x = x.InnerException)
            if (x is AuthenticationException) return true;
        return e.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase);
    }

    private static HttpContent? CreateJsonContent(object? body)
    {
        string? json = body switch
        {
            null => null,
            JsonNode node => node.ToJsonString(JsonDefaults.Options),
            string s => s,
            _ => JsonSerializer.Serialize(body, body.GetType(), JsonDefaults.Options),
        };
        return json is null ? null : new StringContent(json, new UTF8Encoding(false), "application/json");
    }

    private static async Task<ApiResponse> ToApiResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in response.Headers) headers[h.Key] = string.Join(", ", h.Value);
        if (response.Content is not null)
            foreach (var h in response.Content.Headers) headers[h.Key] = string.Join(", ", h.Value);

        var contentType = response.Content?.Headers.ContentType?.MediaType;
        string? raw = null;
        JsonNode? json = null;

        if (response.Content is not null)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 0 && IsTextual(contentType, bytes))
            {
                var charset = response.Content.Headers.ContentType?.CharSet;
                Encoding enc;
                try { enc = string.IsNullOrEmpty(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"')); }
                catch (ArgumentException) { enc = Encoding.UTF8; }
                raw = enc.GetString(bytes);
                if (raw.Length > 0 && raw[0] == '﻿') raw = raw[1..];

                var looksJson = contentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true
                    || (contentType is null && raw.TrimStart() is ['{' or '[', ..]);
                if (looksJson && !string.IsNullOrWhiteSpace(raw))
                {
                    try { json = JsonNode.Parse(raw); }
                    catch (JsonException) { }
                }
            }
        }

        string? createdId = null;
        if (headers.TryGetValue("Umb-Generated-Resource", out var generated) && !string.IsNullOrWhiteSpace(generated))
            createdId = generated.Trim();
        else if (response.Headers.Location is { } location)
        {
            var locPath = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?', '#')[0];
            var last = locPath.TrimEnd('/').Split('/').LastOrDefault();
            if (!string.IsNullOrWhiteSpace(last)) createdId = Uri.UnescapeDataString(last);
        }

        return new ApiResponse
        {
            StatusCode = (int)response.StatusCode,
            Json = json,
            RawBody = raw,
            ContentType = contentType,
            Headers = headers,
            CreatedId = createdId,
        };
    }

    private static bool IsTextual(string? contentType, byte[] bytes)
    {
        if (contentType is null) return !bytes.AsSpan(0, Math.Min(bytes.Length, 512)).Contains((byte)0);
        var ct = contentType.ToLowerInvariant();
        return ct.StartsWith("text/") || ct.Contains("json") || ct.Contains("xml") || ct.Contains("javascript")
            || ct.Contains("yaml") || ct == "application/x-www-form-urlencoded";
    }

    /// <summary>Throws ApiException for non-2xx: "POST document → 400 Bad Request: title: detail".</summary>
    private static ApiResponse EnsureSuccess(HttpMethod method, string path, ApiResponse response)
    {
        if (response.IsSuccess) return response;

        var reason = Enum.IsDefined(typeof(HttpStatusCode), response.StatusCode)
            ? ReasonPhrase((HttpStatusCode)response.StatusCode)
            : "";
        var sb = new StringBuilder($"{method.Method} {DisplayPath(path)} → {response.StatusCode}");
        if (reason.Length > 0) sb.Append(' ').Append(reason);

        var title = Str(response.Json, "title");
        var detail = Str(response.Json, "detail");
        var op = Str(response.Json, "operationStatus");
        if (!string.IsNullOrWhiteSpace(title)) sb.Append(": ").Append(title);
        if (!string.IsNullOrWhiteSpace(detail) && detail != title) sb.Append(": ").Append(detail);
        if (!string.IsNullOrWhiteSpace(op) && op != title) sb.Append($" [operationStatus: {op}]");

        if (response.Json?["errors"] is JsonObject errors && errors.Count > 0)
        {
            var parts = errors.Take(5).Select(kv =>
            {
                var msgs = kv.Value is JsonArray arr ? string.Join(" ", arr.Select(x => x?.ToString())) : kv.Value?.ToString();
                return $"{kv.Key}: {msgs}";
            });
            sb.Append(" — ").Append(string.Join("; ", parts));
            if (errors.Count > 5) sb.Append($"; (+{errors.Count - 5} more)");
        }
        else if (response.Json is null && !string.IsNullOrWhiteSpace(response.RawBody) && title is null)
        {
            var snippet = Truncate(response.RawBody.Trim().ReplaceLineEndings(" "), 200);
            if (!snippet.StartsWith('<')) sb.Append(": ").Append(snippet);
        }

        JsonNode? details = response.Json ?? (string.IsNullOrWhiteSpace(response.RawBody) ? null : JsonValue.Create(Truncate(response.RawBody, 4000)));
        throw new ApiException(response.StatusCode, sb.ToString(), details);
    }

    private static string ReasonPhrase(HttpStatusCode code)
    {
        // "BadRequest" → "Bad Request"
        var name = code.ToString();
        var sb = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }

    private static string DisplayPath(string path)
    {
        var p = path.Split('?')[0];
        if (p.StartsWith(ApiPrefix, StringComparison.OrdinalIgnoreCase)) return p[ApiPrefix.Length..];
        if (p.StartsWith('/') && !p.StartsWith("/umbraco/", StringComparison.OrdinalIgnoreCase)) return p.TrimStart('/');
        return p;
    }

    internal string BuildUrl(string path, IDictionary<string, string?>? query)
    {
        path = (path ?? "").Trim();
        string url;
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            // The bearer token belongs to this site only: never attach it to a request for another host.
            if (!Uri.TryCreate(path, UriKind.Absolute, out var absolute)
                || Uri.Compare(absolute, new Uri(_settings.BaseUrl), UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
                throw new CliException(ExitCodes.Usage,
                    $"Refusing to call {path}: the access token for {_settings.BaseUrl} is only sent to that site. Use a path such as /umbraco/management/api/v1/...");
            url = path;
        }
        else if (path.StartsWith("/umbraco/", StringComparison.OrdinalIgnoreCase) || path.Equals("/umbraco", StringComparison.OrdinalIgnoreCase))
            url = _settings.BaseUrl + path;
        else if (path.StartsWith("umbraco/", StringComparison.OrdinalIgnoreCase))
            url = _settings.BaseUrl + "/" + path;
        else
            url = _settings.BaseUrl + ApiPrefix + path.TrimStart('/');

        if (query is not null)
        {
            var parts = query
                .Where(kv => kv.Value is not null)
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value!)}")
                .ToList();
            if (parts.Count > 0)
                url += (url.Contains('?') ? "&" : "?") + string.Join("&", parts);
        }
        return url;
    }

    private static string GuessContentType(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".avif" => "image/avif",
        ".ico" => "image/x-icon",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        ".pdf" => "application/pdf",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".zip" => "application/zip",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    private static string? Str(JsonNode? node, string property)
    {
        if (node is not JsonObject obj || !obj.TryGetPropertyValue(property, out var value) || value is null) return null;
        return value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
