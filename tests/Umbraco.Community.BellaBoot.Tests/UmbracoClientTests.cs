using System.Net;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

// Non-parallel collection: the client caches tokens on disk under BELLADRIVE_HOME, so each test gets a fresh temp home
// (plus a unique client id) to keep the cache from leaking between tests.
[Collection(GlobalStateCollection.Name)]
public class UmbracoClientTests : IDisposable
{
    private const string TokenPath = "/umbraco/management/api/v1/security/back-office/token";
    private readonly EnvScope _env = new();
    private readonly FakeHttpHandler _handler = new();
    private readonly UmbracoClient _client;

    public UmbracoClientTests()
    {
        var settings = new ConnectionSettings("https://site.test", "client-" + Guid.NewGuid().ToString("N"), "s3cret", false, null);
        _client = new UmbracoClient(settings, _handler);
    }

    public void Dispose()
    {
        _client.Dispose();
        _env.Dispose();
    }

    [Theory]
    [InlineData("https://evil.test/umbraco/management/api/v1/document")]
    [InlineData("http://site.test/umbraco/management/api/v1/document")]
    [InlineData("https://site.test:8443/x")]
    [InlineData("https://site.test@evil.test/x")]
    public async Task The_token_is_never_sent_to_another_origin(string url)
    {
        var e = await Assert.ThrowsAsync<CliException>(() => _client.GetAsync(url));
        Assert.Equal(ExitCodes.Usage, e.ExitCode);
        Assert.Empty(_handler.TokenRequests);
    }

    [Fact]
    public void An_absolute_url_for_the_same_site_is_allowed()
        => Assert.Equal("https://SITE.test/umbraco/x", _client.BuildUrl("https://SITE.test/umbraco/x", null));

    [Fact]
    public async Task Token_request_is_form_encoded_client_credentials()
    {
        await _client.GetAsync("document/abc");

        var token = Assert.Single(_handler.TokenRequests);
        Assert.Equal(HttpMethod.Post, token.Method);
        Assert.Equal(TokenPath, token.Uri.AbsolutePath);
        Assert.Equal("application/x-www-form-urlencoded", token.ContentType);
        Assert.Contains("grant_type=client_credentials", token.Body);
        Assert.Contains("client_id=client-", token.Body);
        Assert.Contains("client_secret=s3cret", token.Body);
    }

    [Fact]
    public async Task Bearer_header_is_set_and_token_is_reused()
    {
        await _client.GetAsync("document/abc");
        await _client.GetAsync("document/def");

        Assert.Single(_handler.TokenRequests);
        Assert.All(_handler.ApiRequests, r => Assert.Equal("Bearer tok-1", r.Authorization));
        Assert.Equal(2, _handler.ApiRequests.Count());
    }

    [Fact]
    public async Task Unauthorized_response_refreshes_token_once_and_retries()
    {
        _handler.Enqueue(HttpStatusCode.Unauthorized, null);
        _handler.Enqueue(HttpStatusCode.OK, """{"ok":true}""");

        var result = await _client.GetAsync("document/abc");

        Assert.True(result!["ok"]!.GetValue<bool>());
        Assert.Equal(2, _handler.TokenRequests.Count());
        var api = _handler.ApiRequests.ToList();
        Assert.Equal(2, api.Count);
        Assert.Equal("Bearer tok-1", api[0].Authorization);
        Assert.Equal("Bearer tok-2", api[1].Authorization);
    }

    [Fact]
    public async Task Failed_token_request_throws_with_auth_exit_code()
    {
        _handler.TokenStatus = HttpStatusCode.BadRequest;

        var ex = await Assert.ThrowsAnyAsync<CliException>(() => _client.GetAsync("document/abc"));

        Assert.Equal(ExitCodes.Auth, ex.ExitCode);
    }

    [Theory]
    [InlineData("document/abc")]
    [InlineData("/document/abc")]
    public async Task Relative_paths_get_the_management_api_prefix(string path)
    {
        await _client.GetAsync(path);

        Assert.Equal("/umbraco/management/api/v1/document/abc", _handler.ApiRequests.Single().Uri.AbsolutePath);
        Assert.Equal("site.test", _handler.ApiRequests.Single().Uri.Host);
    }

    [Fact]
    public async Task Umbraco_paths_are_used_unchanged()
    {
        await _client.GetAsync("/umbraco/openapi/management.json");

        Assert.Equal("/umbraco/openapi/management.json", _handler.ApiRequests.Single().Uri.AbsolutePath);
    }

    [Fact]
    public async Task Null_query_values_are_skipped()
    {
        var query = new Dictionary<string, string?> { ["skip"] = "2", ["take"] = null, ["culture"] = "da-DK" };

        await _client.GetAsync("document/root", query);

        var uri = _handler.ApiRequests.Single().Uri;
        Assert.Contains("skip=2", uri.Query);
        Assert.Contains("culture=da-DK", uri.Query);
        Assert.DoesNotContain("take", uri.Query);
    }

    [Fact]
    public async Task Anonymous_object_body_is_camel_cased_without_nulls()
    {
        await _client.SendAsync(HttpMethod.Post, "document", new { DisplayName = "Home", ParentId = (string?)null });

        var request = _handler.ApiRequests.Single();
        Assert.Equal("application/json", request.ContentType);
        var json = JsonNode.Parse(request.Body!)!.AsObject();
        Assert.Equal("Home", (string?)json["displayName"]);
        Assert.False(json.ContainsKey("parentId"));
    }

    [Fact]
    public async Task Json_string_body_is_sent_as_json()
    {
        await _client.SendAsync(HttpMethod.Put, "document/abc", """{"a":1}""");

        var request = _handler.ApiRequests.Single();
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal(1, (int)JsonNode.Parse(request.Body!)!["a"]!);
    }

    [Fact]
    public async Task JsonNode_body_is_serialized_as_json()
    {
        await _client.SendAsync(HttpMethod.Post, "document", new JsonObject { ["name"] = "æøå" });

        var request = _handler.ApiRequests.Single();
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal("æøå", (string?)JsonNode.Parse(request.Body!)!["name"]);
    }

    [Fact]
    public async Task CreatedId_prefers_the_generated_resource_header()
    {
        _handler.Enqueue(() =>
        {
            var r = FakeHttpHandler.Json(HttpStatusCode.Created, null);
            r.Headers.TryAddWithoutValidation("Umb-Generated-Resource", "11111111-1111-1111-1111-111111111111");
            r.Headers.Location = new Uri("https://site.test/umbraco/management/api/v1/document/22222222-2222-2222-2222-222222222222");
            return r;
        });

        var response = await _client.SendAsync(HttpMethod.Post, "document", new { });

        Assert.Equal("11111111-1111-1111-1111-111111111111", response.CreatedId);
    }

    [Fact]
    public async Task CreatedId_falls_back_to_last_location_segment()
    {
        _handler.Enqueue(() =>
        {
            var r = FakeHttpHandler.Json(HttpStatusCode.Created, null);
            r.Headers.Location = new Uri("https://site.test/umbraco/management/api/v1/document/22222222-2222-2222-2222-222222222222");
            return r;
        });

        var response = await _client.SendAsync(HttpMethod.Post, "document", new { });

        Assert.Equal("22222222-2222-2222-2222-222222222222", response.CreatedId);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ExitCodes.Auth)]
    [InlineData(HttpStatusCode.Forbidden, ExitCodes.Auth)]
    [InlineData(HttpStatusCode.NotFound, ExitCodes.NotFound)]
    [InlineData(HttpStatusCode.BadRequest, ExitCodes.ApiError)]
    [InlineData(HttpStatusCode.InternalServerError, ExitCodes.ApiError)]
    public async Task Convenience_methods_throw_ApiException_on_non_2xx(HttpStatusCode status, int exitCode)
    {
        // ASSUMPTION: for 401 the retry also gets 401 (two scripted responses), so the final error is still ApiException(401).
        _handler.Enqueue(status, """{"title":"nope"}""");
        _handler.Enqueue(status, """{"title":"nope"}""");

        var ex = await Assert.ThrowsAsync<ApiException>(() => _client.GetAsync("document/abc"));

        Assert.Equal((int)status, ex.StatusCode);
        Assert.Equal(exitCode, ex.ExitCode);
    }

    [Fact]
    public async Task Post_put_delete_also_throw_on_non_2xx()
    {
        _handler.Enqueue(HttpStatusCode.BadRequest);
        _handler.Enqueue(HttpStatusCode.BadRequest);
        _handler.Enqueue(HttpStatusCode.BadRequest);

        await Assert.ThrowsAsync<ApiException>(() => _client.PostAsync("document", new { }));
        await Assert.ThrowsAsync<ApiException>(() => _client.PutAsync("document/abc", new { }));
        await Assert.ThrowsAsync<ApiException>(() => _client.DeleteAsync("document/abc"));
    }

    [Fact]
    public async Task SendAsync_does_not_throw_on_4xx()
    {
        _handler.Enqueue(HttpStatusCode.NotFound, """{"title":"Not found"}""");

        var response = await _client.SendAsync(HttpMethod.Get, "document/abc");

        Assert.Equal(404, response.StatusCode);
        Assert.False(response.IsSuccess);
        Assert.Equal("Not found", (string?)response.Json!["title"]);
    }
}
