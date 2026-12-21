---
name: bellaboot-drive
description: Use when the user asks to change, inspect, seed, migrate or integrate with an Umbraco site, backoffice, content, document types, data types, templates, media, dictionary or languages through the Umbraco Management API. Drives the running site with the `bellaboot drive` CLI; no MCP server needed.
---

# bellaboot drive - drive an Umbraco site from the CLI

`bellaboot drive` is part of the BellaBoot .NET global tool (`dotnet tool install -g Umbraco.Community.BellaBoot`) and
talks to the Umbraco Management API. stdout is JSON only; errors go to stderr as `{"error","status","details"}`.
Run `bellaboot drive help --plain` for the full reference.

## Workflow

1. Run `bellaboot drive status` first. Inside a BellaBoot site project (`bellaboot new project` / `bellaboot adapt`) there is
   nothing to configure: the URL and local-only credentials are found automatically. The site must be running
   (`dotnet run` in the `*.Umbraco` folder).
2. If it fails inside such a project, check that the site is running and has finished booting. For any other site
   (exit 2 = no connection settings, exit 3 = auth), ask the user for the site url, API user client id and client secret, then run
   `bellaboot drive login --url <url> --client-id <id> --client-secret <secret> --name <profile>`.
   Never echo the secret back or commit it. Env vars `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`,
   `UMBRACO_CLIENT_SECRET` (also read from `./.env`) work too.
3. To understand an unfamiliar site: `bellaboot drive schema export --out ./umbraco-schema`, then read the files.
4. Prefer the curated commands below.
5. If none fits, use one of Umbraco's official MCP tools (needs Node; the first use downloads them):
   `bellaboot drive tool list --search <text>` -> `bellaboot drive tool describe <name>` ->
   `bellaboot drive tool call <name> --args <json|@file.json|->`.
6. Last resort, the raw API: `bellaboot drive ops list --search <text>` -> `bellaboot drive ops show <operationId>` ->
   `bellaboot drive call <operationId> --param id=<guid> --body @file.json`, or
   `bellaboot drive api <METHOD> <path> --body <json|@file|->`.
7. Follow the conventions in the repository's AGENTS.md (folders, allowed roots, aliases) when creating anything.
8. Verify afterwards with a `get`/`list` command and report what changed.

Connection precedence: flags (`--url --client-id --client-secret -k`) > explicit `--profile` > env / `.env` >
`BELLADRIVE_PROFILE` > the BellaBoot project you are in > active profile.
TLS validation is skipped for localhost. Profiles live in `~/.belladrive/profiles.json`.

## Curated commands

`<ref>` = GUID or name path like `"WWW/About us"`.

- `doctype list|get|create|update|add-property|allow-child|delete|folders`
- `datatype list|get|create|delete|editors`
- `template list|get|create|update`
- `content root|children|get|search|create|update|publish|unpublish|delete|move`
- `media root|children|get|upload|create-folder|delete`
- `dictionary list|get|set|delete`, `language list|get|create|delete`
- `file <partial-view|stylesheet|script> list|get|put|delete`
- `webhook list|get|events|create|delete`
- `schema export`, `ops list|show|tags`, `call`, `api`, `status`, `profile`, `login`

Examples:

```
bellaboot drive doctype create --alias heroBlock --name "Hero Block" --element
bellaboot drive doctype add-property heroBlock --alias headline --name Headline --datatype "Textstring"
bellaboot drive doctype create --alias landingPage --name "Landing Page" --allow-at-root
bellaboot drive content create --doctype landingPage --name Home --values '{"headline":"Hi"}' --publish
bellaboot drive content publish "Home/About" --descendants
```

## Values format

`--values` takes a friendly map `{"propertyAlias": value}` (editor alias, culture and segment are filled in)
or the raw API array `[{"alias":"title","value":"Hi","culture":null,"segment":null}]`.
`--body` / `--values` / `--args` accept inline JSON, `@file.json`, or `-` (stdin). Prefer `@file.json` for anything beyond
a trivial value: shells differ in how they quote JSON, and PowerShell needs the `@` quoted (`'@file.json'`).

## Exit codes

0 ok, 1 api error, 2 usage/config, 3 auth (token/401/403), 4 not found.

## Gotchas

- Umbraco GUIDs are not RFC 4122 compliant: treat them as opaque strings.
- Write `file` paths without a leading slash (`blocks/hero.cshtml`): Git Bash on Windows rewrites `/blocks/...` into `C:/Program Files/Git/blocks/...`. If you need one, prefix the command with `MSYS_NO_PATHCONV=1`.
- `content create/update` only saves; pass `--publish` or run `content publish` (use `--culture` for variants).
- Blocks (Block List/Grid) need element types (`doctype create --element`); create datatypes before the properties that use them.
- Create all doctypes first, then `doctype allow-child` once both sides exist.
- API user permissions come from its user group(s). A 403 means fix the group in the backoffice, not the command.
- Name paths are ambiguous when siblings share a name; use GUIDs then.
- Use `--verbose` to log HTTP traffic to stderr; use `--compact` for single-line JSON.
- Ask before destructive operations (`delete --permanent`, deleting doctypes with content).
