# BellaBoot — Claude Instructions

## Memory

Always maintain the memory folder at `C:\Users\kaskje\.claude\projects\x--kasparboelkjeldsen-Umbraco-Community-BellaBoot\memory\`.
Use it to persist project context, decisions, and patterns across sessions.
Read relevant memory files at the start of each session before doing any work.
Write to memory whenever you learn something non-obvious about the project, the user's preferences, or design decisions made.

## Project Overview

BellaBoot is a .NET global CLI tool (`dotnet tool install -g Umbraco.Community.BellaBoot`) that replicates the functionality of the [Bellissima Bootstrapper](x:\kasparboelkjeldsen\Umbraco.Community.Bellissima.Bootstrapper) — a project scaffolding toolkit for building Umbraco Bellissima (v14+) packages.

The Bellissima Bootstrapper reference project lives at `x:\kasparboelkjeldsen\Umbraco.Community.Bellissima.Bootstrapper` — always keep that in context when building new features.

## Compatibility Policy

**Projects already scaffolded by older BellaBoot versions must keep working with newer BellaBoot commands.**

- Commands (`target`, `nuget`, `dev`, `dist-usync`, `delete`) discover projects by convention (`*.Backend/`, `*.Extension/`, `Umbraco/<version>/`, `*.slnx`) — never require files that only new templates emit.
- Template changes must be additive or opt-in. If a new behavior needs template support (e.g. an MSBuild condition), gate it on an env var / property so old projects simply keep their current behavior.
- Prefer fixing behavior in the CLI (env vars on child processes, CLI flags) over editing scaffolded files.

## Tech Stack

- .NET 9 console app packaged as a global dotnet tool (`AssemblyName`/command: `bellaboot`)
- [System.CommandLine](https://github.com/dotnet/command-line-api) v3 preview — command/argument/option parsing
- [Spectre.Console](https://spectreconsole.net/) — rich terminal UI (prompts, tables, status spinners, markup)

## Project Structure

```
Umbraco.Community.BellaBoot.sln
src/
  Umbraco.Community.BellaBoot/
    Program.cs             # minimal — wires up the command tree only
    TemplateLoader.cs      # loads embedded resources from Templates/ by dotted name
    Workspace.cs           # shared helpers: target dir, instance resolution/prompt, launchSettings
                           # URL, swagger URL/fetch/hash, npm invocation, RunAsync (buffered + env)
    Commands/
      NewCommand.cs        # new package <name> — scaffold Backend + Extension + slnx + AGENTS/CLAUDE.md
      NewProjectCommand.cs # new project <name> [version] — full site solution (agency base):
                           #   <Name>.Umbraco (IDEDevelopment, SQLite, uSync, commandments
                           #   migration plan) + <Name>.Frontend (Vue custom elements) +
                           #   <Name>.BackofficeExtensions (backoffice entry point) + slnx + docs
      TargetCommand.cs     # target [version]  — Umbraco test instance + uSync + backend ref;
                           #   also owns EnsureTemplatesAsync / FetchLatestVersionAsync /
                           #   ExtractUmbracoVersion / AddProjectToSolution (shared internals)
      NuGetCommand.cs      # nuget [version]   — bump patch (reverted on pack fail), pack, install
                           #   into fresh or existing <version>-nuget instance
      DevCommand.cs        # dev [version]     — dotnet watch + vite watch; filtered event log,
                           #   raw logs to .bellaboot/logs/, swagger-hash auto-generate
      GenerateCommand.cs   # generate [version]— typed API client from running instance's swagger
      ListCommand.cs       # list|ls           — table of instances (version, type, uSync, size)
      DistUsyncCommand.cs  # dist-usync [src]  — copy a uSync/ folder to all other instances
      DeleteCommand.cs     # delete|del <ver>  — remove instance(s) from disk + slnx (confirms)
      HelpCommand.cs       # help              — human command reference table
      AiHelpCommand.cs     # ai-help           — plain-text summary for AI agents
    Templates/             # embedded resources (no compile), see conventions below
      Backend/   Csproj.xml, Props.xml, Targets.xml, Schema.json, UmbracoPackage.json,
                 ServiceComposer.cs, SwaggerComposer.cs, ExampleController.cs,
                 IExampleService.cs, ExampleService.cs
      Extension/ PackageJson.json, ViteConfig.ts, OpenApiTsConfig.js, TsConfig.json,
                 Esproj.xml, Gitignore.txt, Index.ts, SectionView.ts
      Solution.slnx, AgentsMd.md, ClaudeMd.md
      Project/   Solution.slnx, AgentsMd.md, ClaudeMd.md, Esproj.xml, Gitignore.txt,
                 McpJson.json, GitleaksIgnore.txt, UmbracoRules.md,
                 Umbraco/ (composer, migration plan + 4 steps, datatype service,
                           saved-handler, McpApiUserHandler),
                 Frontend/ (Vue: PackageJson, ViteConfig, TsConfig, MainTs, HelloWorldCe.vue, EnvDts),
                 Backoffice/ (PackageJson, ViteConfig, TsConfig, IndexTs, UmbracoPackage)
test-output/               # scratch area for manually testing scaffold output — not shipped
```

## Template Conventions

- Templates are embedded via `<EmbeddedResource Include="Templates\**\*" />`; resource names use the **root namespace** (`Umbraco.Community.BellaBoot`), not the assembly name (`bellaboot`). `TemplateLoader` derives the prefix from `typeof(TemplateLoader).Namespace`.
- Variant sections: templates may contain `<!--#frontend-->…<!--/frontend-->` and `<!--#backend-only-->…<!--/backend-only-->` blocks (markers on their own lines). `NewCommand.T(name, frontend)` keeps one flavor and strips the other — used by Csproj.xml, Solution.slnx, AgentsMd.md, ClaudeMd.md for `new --backend-only`.
- Loaded fluently: `T("Backend.Csproj.xml").With("{name}", name)`.
- Replacement tokens: `{name}` (package name as given), `{namelower}` (lowercased), `{author}`, `{mb}` (MSBuild-safe: letters/digits only — MSBuild property/target names cannot contain dots), `{ns}` (namespace-safe: non-alphanumerics except dots become `_`), `{el}` (custom-element-safe: lowercase letters/digits only — element names cannot contain dots).
- `@umbraco-cms/backoffice` in `Extension.PackageJson.json` is pinned (17.3.4 was broken) — do not bump without verifying against a real scaffold.
- `@hey-api/openapi-ts` is pinned to `^0.85.0` because `@umbraco-cms/backoffice@17.2.0` declares it as a peer dependency at that range — npm install fails on any other major. Keep the pin in sync with the backoffice package's peer dep, and update `openapi-ts.config.js` (the config schema changes between majors) together with it.

## Key Behaviors to Preserve

- `dev` redirects vite output via the `OUT_DIR` env var (read by scaffolded `vite.config.ts`) into `Umbraco/<version>/wwwroot/App_Plugins/<namelower>.frontend`.
- `dev` sets `BELLABOOT_DEV=true` on dotnet watch — new scaffolds skip the `BuildExtension` target on that property (old scaffolds ignore it, which is harmless).
- `dev` quiets the Umbraco child via env vars only (`Serilog__MinimumLevel__Default=Warning` + `Override__Microsoft.Hosting.Lifetime=Information`, `DOTNET_WATCH_SUPPRESS_EMOJIS=1`, `DOTNET_CLI_UI_LANGUAGE=en`) — never by editing instance appsettings. `--verbose` must remain the raw pre-0.3 behavior.
- The OpenAPI document name convention is `<PackageId>-api-v1`; swagger JSON at `/umbraco/swagger/<PackageId>-api-v1/swagger.json`. `generate`/`dev` derive the URL from the instance's `Properties/launchSettings.json` and pass it to the extension's `generate` npm script via `SWAGGER_URL` (+ `NODE_TLS_REJECT_UNAUTHORIZED=0`). The last generated spec hash lives in `.bellaboot/swagger.hash`.
- `target`/`nuget` resolve "Latest" from `https://releases.umbraco.com/all-releases` (regex on release hrefs) and install `Umbraco.Templates::<version> --force` so explicit versions actually pin the CMS version (the umbraco template scaffolds whatever its own package version dictates); fall back to detecting the version from the generated csproj / `Directory.Packages.props` (CPM).
- uSync installs are pinned to the Umbraco major: `Workspace.InstallUsyncAsync` resolves the newest uSync of that major from the NuGet flat container (`usync/index.json`), preferring stable over prerelease; falls back to unpinned `dotnet add package uSync` when the major can't be parsed or NuGet is unreachable.
- `new project` (site solutions, distinct from package workflow): name normalized to a namespace (`my-project` → `My.Project`; digit-leading segments rejected). Umbraco scaffolded with `-dm IDEDevelopment` (appsettings.json = Production/Nothing/UseHttps per commandment 5) + SQLite + unattended install; `appsettings.Development.json` patched via JsonNode with ModelsDirectory `~/Models/ModelsBuilder` + ModelsNamespace `<Name>.Umbraco.Models`. `@umbraco-cms/backoffice` in BackofficeExtensions is `^<umbracoMajor>.0.0` — the npm major must track the CMS major. `target`/`nuget`/`dev`/`generate` do not apply to project scaffolds.
- Project scaffold gotchas: ALL scaffold writes (packages and projects) are BOM-less (`UTF8Encoding(false)`) because vite 8's PostCSS config lookup `JSON.parse`s package.json and rejects a BOM; the Vue example template is named `HelloWorldCe.vue` (emitted as `HelloWorld.ce.vue`) because MSBuild treats `.ce` as a culture suffix and moves the resource into a satellite assembly; services injected into migrations must be registered transient (root-provider resolution); package-migration-time saves do NOT dispatch Saved notifications (verified) — the DataTypeSaved handler only fires on runtime saves, which is why the migration also organizes datatypes explicitly; never remove a shipped step from a PackageMigrationPlan (a DB at a removed state fails boot with "does not support migrating from state").
- MCP in project scaffolds: `.mcp.json` runs `@umbraco-cms/mcp-dev@<umbracoMajor>` (npm versions track CMS majors) against the client id `umbraco-back-office-mcp-local-only` and the FIXED committed secret `mcp-local-dev-secret-b3ll4b00t-not-a-real-secret` (never change it — .mcp.json, McpApiUserHandler and .gitleaksignore must stay in sync). `McpApiUserHandler` (UmbracoApplicationStarted) creates the MCPUSER admin API user only in Development/Local and deletes it on every other environment; usernames must be emails (`UserNameIsNotEmail` otherwise); verified end-to-end incl. a client_credentials token grant.
- Umbraco instances live in `Umbraco/<version>/` (project-ref variant) and `Umbraco/<version>-nuget/` (local-NuGet variant); both are registered in the `.slnx` under the `/Umbraco/` solution folder. `nuget` reuses an existing `<version>-nuget` instance by just installing the newly packed version.
- Scaffolded Backend csproj targets net10.0 only (Umbraco 17/18 — anything older is out of scope; upgrade, don't build new packages for it) and runs `npm run build` in the Extension after every build (`BuildExtension` target) outside dev. `Microsoft.OpenApi` 2.x namespaces (`using Microsoft.OpenApi;`, not `.Models`) can be assumed.
- Prerelease Umbraco targets (version contains `-`): `target`/`nuget` fetch `umbraco.cms/<version>/umbraco.cms.nuspec` from the NuGet flat container, read the dependency group's `targetFramework`, and add that TFM + a `[version,nextMajor)` Umbraco.Cms reference to the backend csproj (`Workspace.EnsureBackendFrameworkAsync`). When a new .NET/Umbraco major goes stable, update the template's baseline instead (deliberate maintenance point).
- Commands that fan out (`dev`, `generate`) degrade gracefully on pre-0.3 scaffolds: no `generate` npm script → skip auto-generate / explain how to add it.
- Backend-only packages (`new --backend-only`): no `*.Extension` folder. Discovery-based commands must treat the Extension as optional — `dev` falls back to dotnet-watch-only mode, `target` warns only on a missing `*.Backend`. Backend-only scaffolds keep `buildTransitive/<name>.props` (appsettings schema registration) but have no `.targets`, `ui/`, or `BuildExtension` hook.

## Coding Conventions

- No unnecessary comments — code should be self-documenting
- No premature abstractions — build for what is needed now
- Prefer Spectre.Console for all user-facing output; never use raw `Console.Write`
- Commands go in `src/Umbraco.Community.BellaBoot/Commands/`, one static class per command with a `Build()` method
- Keep `Program.cs` minimal — just wiring up the command tree
- Shared process helpers live on `TargetCommand.RunAsync` (buffered) — reuse rather than duplicate

### System.CommandLine v3 preview quirks

- Invoke: `root.Parse(args).Invoke()` (not `InvokeAsync`)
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

Bump `<Version>` in `src/Umbraco.Community.BellaBoot/Umbraco.Community.BellaBoot.csproj` and commit (`Bump version to x.y.z`). Update `bellaboot ai-help`, `bellaboot help`, and README when commands change — all three describe the command surface.

## End Goal

`dotnet tool install -g Umbraco.Community.BellaBoot`
`bellaboot new package MyPackage`
→ scaffolds a complete Umbraco Bellissima package project
