using System.Net;
using System.Text;

namespace Umbraco.Community.BellaBoot.Tests;

public sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string? ContentType, string? Body)
{
    public bool IsTokenRequest => Uri.AbsolutePath.EndsWith("/umbraco/management/api/v1/security/back-office/token");
}

/// <summary>
/// Fake transport: records every request and returns scripted responses.
/// Token endpoint requests are answered automatically (access_token "tok-1", "tok-2", ... or a failure when TokenStatus != 200);
/// every other request takes the next entry from ApiResponses, falling back to 200 {}.
/// </summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private int _tokenCounter;

    public List<RecordedRequest> Requests { get; } = [];
    public Queue<Func<HttpResponseMessage>> ApiResponses { get; } = new();
    public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

    public IEnumerable<RecordedRequest> TokenRequests => Requests.Where(r => r.IsTokenRequest);
    public IEnumerable<RecordedRequest> ApiRequests => Requests.Where(r => !r.IsTokenRequest);

    public void Enqueue(HttpStatusCode status, string? json = "{}") => ApiResponses.Enqueue(() => Json(status, json));
    public void Enqueue(Func<HttpResponseMessage> response) => ApiResponses.Enqueue(response);

    public static HttpResponseMessage Json(HttpStatusCode status, string? json)
    {
        var response = new HttpResponseMessage(status);
        if (json is not null) response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.MediaType, body);
        Requests.Add(recorded);

        if (recorded.IsTokenRequest)
        {
            if (TokenStatus != HttpStatusCode.OK)
                return Json(TokenStatus, """{"error":"invalid_client","error_description":"Bad credentials"}""");
            var token = $$"""{"access_token":"tok-{{++_tokenCounter}}","token_type":"Bearer","expires_in":3600}""";
            return Json(HttpStatusCode.OK, token);
        }

        return ApiResponses.Count > 0 ? ApiResponses.Dequeue()() : Json(HttpStatusCode.OK, "{}");
    }
}
