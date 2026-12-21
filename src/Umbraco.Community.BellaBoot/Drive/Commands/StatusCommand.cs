using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class StatusCommand
{
    public static Command Build()
    {
        var command = new Command("status",
            "Check the connection: resolves the profile, fetches a token, then calls GET server/information, server/status and user/current. " +
            "Prints {profile, baseUrl, clientId, server, serverStatus, user, tokenOk, notes?}. " +
            "user is null (with a note) if the API user may not read user/current. " +
            "Use --profile <name> or --url/--client-id/--client-secret to check a specific site. Example: bellaboot drive status -p staging");

        command.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var s = client.Settings;
            var notes = new JsonArray();

            await client.GetAccessTokenAsync(ct); // throws CliException(Auth) on failure
            var server = await client.GetAsync("server/information", null, ct);

            JsonNode? serverStatus = null;
            var st = await client.SendAsync(HttpMethod.Get, "server/status", null, null, ct);
            if (st.IsSuccess) serverStatus = st.Json;
            else notes.Add($"server/status returned HTTP {st.StatusCode}");

            JsonNode? user = null;
            var u = await client.SendAsync(HttpMethod.Get, "user/current", null, null, ct);
            if (u.IsSuccess) user = u.Json;
            else if (u.StatusCode is 401 or 403 or 404)
                notes.Add($"user/current returned HTTP {u.StatusCode}: this API user may lack permission to read its own user record; token and server are fine");
            else
                notes.Add($"user/current returned HTTP {u.StatusCode}");

            var result = new JsonObject
            {
                ["profile"] = s.ProfileName,
                ["project"] = s.Project,
                ["baseUrl"] = s.BaseUrl,
                ["clientId"] = s.ClientId,
                ["server"] = server,
                ["serverStatus"] = serverStatus,
                ["user"] = user,
                ["tokenOk"] = true,
            };
            if (notes.Count > 0) result["notes"] = notes;
            Output.Json(result);
            return ExitCodes.Ok;
        });

        return command;
    }
}
