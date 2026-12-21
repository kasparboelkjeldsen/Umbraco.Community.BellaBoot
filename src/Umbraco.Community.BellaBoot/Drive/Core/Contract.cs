using System.CommandLine;
using System.Text.Json.Nodes;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>Process exit codes. stdout carries only JSON; errors go to stderr as JSON.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int ApiError = 1;   // non-2xx from Umbraco (other than below)
    public const int Usage = 2;      // bad arguments / missing connection settings
    public const int Auth = 3;       // token request failed / 401 / 403
    public const int NotFound = 4;   // 404 or a name/alias lookup found nothing
}

/// <summary>Thrown anywhere in a command; CommandRunner turns it into stderr JSON + exit code.</summary>
public class CliException(int exitCode, string message, JsonNode? details = null) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
    public JsonNode? Details { get; } = details;
}

/// <summary>Non-success HTTP response from Umbraco. Details = parsed ProblemDetails (or raw body string).</summary>
public sealed class ApiException(int statusCode, string message, JsonNode? details = null)
    : CliException(statusCode switch { 401 or 403 => ExitCodes.Auth, 404 => ExitCodes.NotFound, _ => ExitCodes.ApiError }, message, details)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>Resolved connection to one Umbraco site.</summary>
/// <param name="BaseUrl">Site root, no trailing slash, e.g. https://localhost:44370</param>
/// <param name="Insecure">Skip TLS certificate validation (defaults to true for localhost / *.local / 127.0.0.1).</param>
/// <param name="Project">Set when the connection came from the BellaBoot site project the command ran in (its Umbraco folder name).</param>
public sealed record ConnectionSettings(string BaseUrl, string ClientId, string ClientSecret, bool Insecure, string? ProfileName, string? Project = null);

/// <summary>A saved connection in ~/.belladrive/profiles.json.</summary>
public sealed record Profile(string Name, string BaseUrl, string ClientId, string ClientSecret, bool Insecure);

/// <summary>Result of UmbracoClient.SendAsync. Never throws for non-2xx: inspect IsSuccess.</summary>
public sealed class ApiResponse
{
    public required int StatusCode { get; init; }
    public bool IsSuccess => StatusCode is >= 200 and < 300;
    /// <summary>Parsed body when the response was JSON (incl. problem+json), else null.</summary>
    public JsonNode? Json { get; init; }
    /// <summary>Raw body text (null for empty bodies / binary).</summary>
    public string? RawBody { get; init; }
    public string? ContentType { get; init; }
    /// <summary>Response headers, case-insensitive keys, multiple values joined by ", ".</summary>
    public required IReadOnlyDictionary<string, string> Headers { get; init; }
    /// <summary>
    /// Umbraco returns 201 with a Location header and an "Umb-Generated-Resource" header
    /// holding the new id. This returns that id (header first, else last Location segment), or null.
    /// </summary>
    public string? CreatedId { get; init; }
}
