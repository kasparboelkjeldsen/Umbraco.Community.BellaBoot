# BellaBoot — Claude Instructions

## Memory

Always maintain the memory folder at `C:\Users\kaskje\.claude\projects\x--kasparboelkjeldsen-Umbraco-Community-BellaBoot\memory\`.
Use it to persist project context, decisions, and patterns across sessions.
Read relevant memory files at the start of each session before doing any work.
Write to memory whenever you learn something non-obvious about the project, the user's preferences, or design decisions made.

## Project Overview

BellaBoot is a .NET global CLI tool (`dotnet tool install -g Umbraco.Community.BellaBoot`) that replicates the functionality of the [Bellissima Bootstrapper](x:\kasparboelkjeldsen\Umbraco.Community.Bellissima.Bootstrapper) — a project scaffolding toolkit for building Umbraco Bellissima packages. It also scaffolds full site solutions (`new project`) and adapts Umbraco Cloud repos (`adapt`). Supported range: Umbraco 17.5–19.

The Bellissima Bootstrapper reference project lives at `x:\kasparboelkjeldsen\Umbraco.Community.Bellissima.Bootstrapper` — always keep that in context when building new features.

## Compatibility Policy

**Projects already scaffolded by older BellaBoot versions must keep working with newer BellaBoot commands.**

- Commands (`target`, `nuget`, `generate`, `publish`, `dist-usync`, `delete`) discover projects by convention (`*.Backend/`, `*.Extension/`, `Umbraco/<version>/`, `*.slnx`) — never require files that only new templates emit.
- Template changes must be additive or opt-in. If a new behavior needs template support (e.g. an MSBuild condition), gate it on an env var / property so old projects simply keep their current behavior.
- Prefer fixing behavior in the CLI (env vars on child processes, CLI flags) over editing scaffolded files.

## Tech Stack

- .NET 10 console app (`RollForward` Major) packaged as a global dotnet tool (`AssemblyName`/command: `bellaboot`)
- [System.CommandLine](https://github.com/dotnet/command-line-api) v3 preview — command/argument/option parsing
- [Spectre.Console](https://spectreconsole.net/) — rich terminal UI (prompts, tables, status spinners, markup)

## Project Structure

```
Umbraco.Community.BellaBoot.slnx
tests/Umbraco.Community.BellaBoot.Tests/  # xunit; covers drive (dotnet test)
src/
  Umbraco.Community.BellaBoot/
    Program.cs             # minimal — wires up the command tree only
    TemplateLoader.cs      # loads embedded resources from Templates/ by dotted name
    UmbracoReleases.cs     # version picker/resolver: releases.umbraco.com/api/releases/all (NuGet
                           #   fallback); Latest|LTS|major|minor|exact|prerelease; 17.5 floor
    Workspace.cs           # shared helpers: target dir, instance resolution/prompt, launchSettings
                           # URL, OpenAPI URL candidates/fetch, npm invocation, RunAsync (buffered + env)
    Commands/
      NewCommand.cs        # new package <name> — scaffold Backend + Extension + slnx + AGENTS/CLAUDE.md
      NewProjectCommand.cs # new project <name> [version] — full site solution (agency base):
                           #   <Name>.Umbraco (IDEDevelopment, SQLite, uSync, commandments
                           #   migration plan) + <Name>.Frontend (Vue custom elements) +
                           #   <Name>.BackofficeExtensions (backoffice entry point) + slnx + docs
      AdaptCommand.cs      # adapt [path]      — Umbraco Cloud repo → project base: rename
                           #   src/UmbracoProject → src/<Name>.Umbraco, Backoffice → IDEDevelopment,
                           #   reuses NewProjectCommand writers with ProjectFlavor.Cloud(commit|ci)
      TargetCommand.cs     # target [version]  — Umbraco test instance + uSync + backend ref;
                           #   also owns EnsureTemplatesAsync /
                           #   ExtractUmbracoVersion / AddProjectToSolution (shared internals)
      NuGetCommand.cs      # nuget [version]   — bump patch (reverted on pack fail), pack, install
                           #   into fresh or existing <version>-nuget instance
      DevCommand.cs        # dev (hidden)      — retired dev loop; prints the dotnet run / npm run
                           #   watch commands for the package (old AGENTS.md files call it)
      GenerateCommand.cs   # generate [version]— typed API client from running instance's swagger
      ListCommand.cs       # list|ls           — table of instances (version, type, uSync, size)
      DistUsyncCommand.cs  # dist-usync [src]  — copy a uSync/ folder to all other instances
      DeleteCommand.cs     # delete|del <ver>  — remove instance(s) from disk + slnx (confirms)
      DriveCommand.cs      # drive <command>   — root of the embedded BellaDrive CLI (code in Drive/)
      HelpCommand.cs       # help [--plain]    — reference GENERATED from the command tree (table or
                           #   plain text for agents); hidden ai-help = help --plain for old scaffolds
    Drive/                 # `bellaboot drive`: Core/ (contract, connection, HTTP, OpenAPI catalog,
                           #   ProjectConnection, McpPackage) + Commands/ (one class per command)
    Templates/             # embedded resources (no compile), see conventions below
      Backend/   Csproj.xml, Props.xml, Targets.xml, Schema.json, UmbracoPackage.json,
                 ServiceComposer.cs, SwaggerComposer.cs, ExampleController.cs,
                 IExampleService.cs, ExampleService.cs
      Extension/ PackageJson.json, ViteConfig.ts, OpenApiTsConfig.js, TsConfig.json,
                 Esproj.xml, Gitignore.txt, Index.ts, SectionView.ts
      Solution.slnx, AgentsMd.md, ClaudeMd.md
      Project/   Solution.slnx, AgentsMd.md, ClaudeMd.md, Esproj.xml, Gitignore.txt,
                 McpJson.json, GitleaksIgnore.txt, UmbracoRules.md, CloudZipIgnore.txt,
                 Umbraco/ (composer, migration plan + 4 steps, datatype service,
                           saved-handler, McpApiUserHandler),
                 Frontend/ (Vue: PackageJson, ViteConfig, TsConfig, MainTs, HelloWorldCe.vue, EnvDts),
                 Backoffice/ (PackageJson, ViteConfig, TsConfig, IndexTs, UmbracoPackage)
      Drive/     skill/SKILL.md, openapi/management.json
test-output/               # scratch area for manually testing scaffold output — not shipped
```

## Template Conventions

- Templates are embedded via `<EmbeddedResource Include="Templates\**\*" />`; resource names use the **root namespace** (`Umbraco.Community.BellaBoot`), not the assembly name (`bellaboot`). `TemplateLoader` derives the prefix from `typeof(TemplateLoader).Namespace`.
- Variant sections: templates may contain `<!--#frontend-->…<!--/frontend-->` and `<!--#backend-only-->…<!--/backend-only-->` blocks (markers on their own lines). `NewCommand.T(name, frontend)` keeps one flavor and strips the other — used by Csproj.xml, Solution.slnx, AgentsMd.md, ClaudeMd.md for `new --backend-only`.
- Project variant sections (`NewProjectCommand.T(name, ProjectFlavor)`): `<!--#local-->`, `<!--#cloud-->`, `<!--#cloud-commit-->`, `<!--#cloud-ci-->`, `<!--#mcp-->`, `<!--#cli-->`. `ProjectFlavor.Local(agentTools)` keeps `local`; `ProjectFlavor.Cloud(commitAssets, agentTools)` keeps `cloud` + one of the two asset modes. The `{src}` token is the project-folder prefix (`""` locally, `src/` on Cloud).
- Loaded fluently: `T("Backend.Csproj.xml").With("{name}", name)`.
- Replacement tokens: `{name}` (package name as given), `{namelower}` (lowercased), `{author}`, `{mb}` (MSBuild-safe: letters/digits only — MSBuild property/target names cannot contain dots), `{ns}` (namespace-safe: non-alphanumerics except dots become `_`), `{el}` (custom-element-safe: lowercase letters/digits only — element names cannot contain dots).
- `@umbraco-cms/backoffice` in `Extension.PackageJson.json` is pinned to `17.5.3` (the floor of the supported range; 17.3.4 was broken) — do not bump without verifying against a real scaffold.
- `@hey-api/openapi-ts` is pinned to `^0.99.0` because `@umbraco-cms/backoffice` 17.7+ peer-depends on `>=0.99.0 <1.0.0` (17.5/17.6: `>=0.85.2 <1.0.0`, also satisfied) — npm install fails on any other major. Keep the pin in sync with the backoffice package's peer dep, and update `openapi-ts.config.js` (the config schema changes between majors) together with it.

## Key Behaviors to Preserve

- No dev loop in BellaBoot (removed 1.2.0, user decision): agents run `dotnet run` and `npm run watch` themselves, following the "Running it" section of the package AGENTS.md. The contract they rely on: scaffolded `vite.config.ts` reads `OUT_DIR` (→ `Umbraco/<version>/wwwroot/App_Plugins/<namelower>.frontend`), and `BELLABOOT_DEV=true` skips the backend's `BuildExtension` target (old scaffolds ignore it, harmless). The Extension's watch script is `watch` (pre-1.2: `dev`). `bellaboot dev` survives only as a hidden stub that prints those commands — never bring back process orchestration.
- The OpenAPI document name convention is `<PackageId>-api-v1`. Umbraco 19 dropped Swashbuckle: the scaffolded `SwaggerComposer` uses `#if NET11_0_OR_GREATER` → `builder.AddBackOfficeOpenApiDocument(...)` (served at `/umbraco/openapi/<PackageId>-api-v1.json`), else the Swashbuckle `ConfigureSwaggerGenOptions` (`/umbraco/swagger/<PackageId>-api-v1/swagger.json`). `Workspace.FetchSwaggerAsync` tries both URLs. `generate` derives the base URL from the instance's `Properties/launchSettings.json` and pass it to the extension's `generate` npm script via `SWAGGER_URL` (+ `NODE_TLS_REJECT_UNAUTHORIZED=0`).
- Version input goes through `UmbracoReleases.ChooseAsync` (used by `target`, `nuget`, `new project`): majors/channels/releases from `https://releases.umbraco.com/api/releases/all`, NuGet flat container as fallback; anything below 17.5 is rejected, majors above `NewestVerifiedMajor` are allowed with a note. `target`/`nuget` install `Umbraco.Templates::<version> --force` so explicit versions actually pin the CMS version (the umbraco template scaffolds whatever its own package version dictates); fall back to detecting the version from the generated csproj / `Directory.Packages.props` (CPM).
- uSync installs are pinned to the Umbraco major: `Workspace.InstallUsyncAsync` resolves the newest uSync of that major from the NuGet flat container (`usync/index.json`), preferring stable over prerelease; falls back to unpinned `dotnet add package uSync` when the major can't be parsed or NuGet is unreachable.
- `new project` (site solutions, distinct from package workflow): name normalized to a namespace (`my-project` → `My.Project`; digit-leading segments rejected). Umbraco scaffolded with `-dm IDEDevelopment` (appsettings.json = Production/Nothing/UseHttps per commandment 5) + SQLite + unattended install; `appsettings.Development.json` patched via JsonNode with ModelsDirectory `~/Models/ModelsBuilder` + ModelsNamespace `<Name>.Umbraco.Models`. `@umbraco-cms/backoffice` in BackofficeExtensions is `^<umbracoMajor>.0.0` — the npm major must track the CMS major. `target`/`nuget`/`generate` do not apply to project scaffolds.
- Project scaffold gotchas: ALL scaffold writes (packages and projects) are BOM-less (`UTF8Encoding(false)`) because vite 8's PostCSS config lookup `JSON.parse`s package.json and rejects a BOM; the Vue example template is named `HelloWorldCe.vue` (emitted as `HelloWorld.ce.vue`) because MSBuild treats `.ce` as a culture suffix and moves the resource into a satellite assembly; services injected into migrations must be registered transient (root-provider resolution); package-migration-time saves do NOT dispatch Saved notifications (verified) — the DataTypeSaved handler only fires on runtime saves, which is why the migration also organizes datatypes explicitly; never remove a shipped step from a PackageMigrationPlan (a DB at a removed state fails boot with "does not support migrating from state").
- MCP in project scaffolds: `.mcp.json` runs `@umbraco-cms/mcp-dev@<umbracoMajor>` (npm versions track CMS majors) against the client id `umbraco-back-office-mcp-local-only` and the FIXED committed secret `mcp-local-dev-secret-b3ll4b00t-not-a-real-secret` (never change it — .mcp.json, McpApiUserHandler, .gitleaksignore and `Drive/Core/ProjectConnection.cs` must stay in sync). `McpApiUserHandler` (UmbracoApplicationStarted) creates the MCPUSER admin API user only in Development/Local AND not hosted (`WEBSITE_INSTANCE_ID`/`WEBSITE_SITE_NAME`/`CONTAINER_APP_NAME`/`KUBERNETES_SERVICE_HOST` — Umbraco Cloud's dev environment runs as Development) and removes it everywhere else, revoking the client credentials BEFORE deleting the user (the reverse throws "No user found"); provisioning is wrapped so it can never fail a boot; usernames must be emails (`UserNameIsNotEmail` otherwise); verified end-to-end incl. a client_credentials token grant.
- `--agent-tools mcp|cli|both` (default both) on `new project`/`adapt`: mcp writes `.mcp.json`, cli writes `.claude/skills/bellaboot-drive/SKILL.md`; McpApiUserHandler ships in every mode because `drive` uses the same API user.
- `drive` contract: stdout is JSON only (via `Output`, the exception to the Spectre rule; help is the only non-JSON output), work commands use `SetRunner`, failures throw `CliException`/`ApiException`, exit codes 0/1/2/3/4 are stable. Connection precedence: flags > explicit `--profile` > env/`.env` > `BELLADRIVE_PROFILE` > the BellaBoot site project > active profile. Stored credentials stay with their own site: the project's are never sent to a non-local URL, and a profile's are only combined with another URL when `--profile` is explicit (a hostile `.env` must not be able to redirect a secret). The same goes for the rest of `./.env`: it cannot aim an environment secret at its own URL or turn off TLS for credentials it did not bring, `drive tool` starts the MCP package with `--env <empty file>` so the package does not load it either, and `UmbracoClient.BuildUrl` refuses absolute URLs on another origin (the bearer token stays with its site). Files holding secrets or tokens go through `PrivateFile` (0600/0700 on Unix). Profiles stay in `~/.belladrive` and the `BELLADRIVE_*` env names stay, for existing BellaDrive users.
- `drive tool` runs Umbraco's `@umbraco-cms/mcp-dev@<site major>` through its own CLI flags (`--list-tools`, `--describe-tool`, `--call`), installed into `~/.bellaboot/mcp/<version>/` and refreshed weekly. Never vendor or reimplement their tools. Node 25 on Windows aborts on exit after complete output, so `McpPackage.Interpret` trusts exit codes 0/1 and only reads the outcome from the output after that specific abort.
- Deterministic keys (project scaffolds and adapt): every entity the commandments migration creates has a fixed GUID constant or a key derived as SHA256(`<ns>:<path>`) → v5-style GUID (`DataTypeOrganizationService.DeriveFolderKey`); creation steps reuse by key, then by name, so separate DBs (multi-dev uSync, Cloud environments with Deploy) converge on identical keys. Never create a schema entity in code without a stable key.
- `adapt` (Umbraco Cloud repos): reads `.umbraco` for the project path, CPM `Directory.Packages.props` for the version; renames `src/UmbracoProject` → `src/<Name>.Umbraco` (+ `.umbraco`, namespaces, launch profile); converts `DevelopmentMode.Backoffice` → IDEDevelopment (production runtime mode needs `UmbracoApplicationUrl` — set via `--live-url`/`--staging-url`); then reuses the `NewProjectCommand` writers with `ProjectFlavor.Cloud`, skipping files that exist. `--assets ci` adds a `.gitignore` block + `cloud.zipignore`. Idempotent: exits early if `Composers/ProjectComposer.cs` exists. Cloud repos need a populated `umbraco-cloud.json` (Identity.ClientId) to boot locally — the very first Cloud commit has `{}`.
- Umbraco instances live in `Umbraco/<version>/` (project-ref variant) and `Umbraco/<version>-nuget/` (local-NuGet variant); both are registered in the `.slnx` under the `/Umbraco/` solution folder. `nuget` reuses an existing `<version>-nuget` instance by just installing the newly packed version.
- Scaffolded Backend csproj multi-targets net10.0 (`Umbraco.Cms [17.5.0,19.0.0)`) and net11.0 (`[19.0.0,20.0.0)`) — anything below 17.5 is out of scope; building needs the .NET 11 SDK. It runs `npm run build` in the Extension after every build (`BuildExtension` target) unless `BELLABOOT_DEV=true`. `Microsoft.OpenApi` 2.x namespaces (`using Microsoft.OpenApi;`, not `.Models`) can be assumed.
- For every target version (not just prereleases), `target`/`nuget` fetch `umbraco.cms/<version>/umbraco.cms.nuspec` from the NuGet flat container, read the dependency group's `targetFramework`, and add that TFM (if missing) + a `[floor,nextMajor)` Umbraco.Cms reference (floor = the prerelease itself, else `<major>.0.0`) to the backend csproj (`Workspace.EnsureBackendFrameworkAsync`). When a new .NET/Umbraco major goes stable, update the template's baseline instead (deliberate maintenance point).
- `generate` degrades gracefully on pre-0.3 scaffolds: no `generate` npm script → explain how to add it.
- Backend-only packages (`new --backend-only`): no `*.Extension` folder. Discovery-based commands must treat the Extension as optional — `target` warns only on a missing `*.Backend`. Backend-only scaffolds keep `buildTransitive/<name>.props` (appsettings schema registration) but have no `.targets`, `ui/`, or `BuildExtension` hook.

## Coding Conventions

- No unnecessary comments — code should be self-documenting
- No premature abstractions — build for what is needed now
- Prefer Spectre.Console for all user-facing output; never use raw `Console.Write` (`drive` prints JSON through `Output`)
- Commands go in `src/Umbraco.Community.BellaBoot/Commands/`, one static class per command with a `Build()` method
- Keep `Program.cs` minimal — just wiring up the command tree
- Shared process helpers live on `TargetCommand.RunAsync` (buffered) — reuse rather than duplicate

### System.CommandLine v3 preview quirks

- Invoke: `root.Parse(args, config).Invoke()` (not `InvokeAsync`); response files are disabled because `@file` is drive's own convention
- Add via collections: `cmd.Subcommands.Add(...)`, `cmd.Arguments.Add(...)`, `cmd.Options.Add(...)`
- Descriptions via object initializer: `new Argument<T>("name") { Description = "..." }`
- Aliases as positional ctor params: `new Option<bool>("--frontend-only", "-f")`
- Async actions: `SetAction(async (parseResult, ct) => { ...; return exitCode; })`

## Testing Locally

```
dotnet run --project src/Umbraco.Community.BellaBoot -- new package MyPackage -o test-output
```

`test-output/` is the scratch area for verifying scaffolds; safe to delete.

## Releasing

Bump `<Version>` in `src/Umbraco.Community.BellaBoot/Umbraco.Community.BellaBoot.csproj` and commit (`Bump version to x.y.z`). `bellaboot help` is generated from the command definitions, so keep command/argument/option `Description`s accurate; update README (and the package/project AGENTS.md templates) when commands change.

## End Goal

`dotnet tool install -g Umbraco.Community.BellaBoot`
`bellaboot new package MyPackage`
→ scaffolds a complete Umbraco Bellissima package project
