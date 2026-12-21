# Umbraco.Community.BellaBoot

CLI tool for scaffolding and developing Umbraco packages and full Umbraco site projects, targeting **Umbraco 17.5 through 19**.

```
dotnet tool install -g Umbraco.Community.BellaBoot
```

To update to the latest version:

```
dotnet tool update -g Umbraco.Community.BellaBoot
```

`bellaboot help` prints the command reference (generated from the commands themselves, so it is always current); `bellaboot help --plain` prints it as plain text with every option, for AI agents and scripts. `bellaboot <command> --help` shows one command.

## Choosing an Umbraco version

Every command that takes a `[version]` resolves it against the official release feed (`releases.umbraco.com`), with NuGet as a fallback. Omit it to pick from a list of supported majors (each with its latest release and LTS/STS label), or pass one of:

| Input | Resolves to |
|---|---|
| `Latest` | newest stable release |
| `LTS` | newest release of the current LTS major |
| `19` | newest release of that major |
| `17.8` | newest patch of that minor |
| `17.8.2` | exactly that release |
| `19.1.0-rc` | that prerelease |

Anything below 17.5 is rejected; majors newer than BellaBoot has been verified against are allowed with a note.

## Commands

### `bellaboot new package <name>`
Scaffolds a new package project in the current directory.
Creates `<name>.Backend/` (NuGet package multi-targeting net10.0 for Umbraco 17.5–18 and net11.0 for Umbraco 19 — building needs the .NET 11 SDK — with an example backoffice API + OpenAPI document), `<name>.Extension/` (Vite + TypeScript with an example section calling that API), `<name>.slnx`, and `AGENTS.md`/`CLAUDE.md` describing the project for AI agents.

Pass `--backend-only` (`-b`) for packages with no backoffice UI (integrations, background services, phone-home style packages): the Extension, `ui/` folder, npm build hook, and example API are all skipped — you get a lean class library with a composer, an example service, and the appsettings schema, still packing cleanly to NuGet.

### `bellaboot new project <name> [version]`
Scaffolds a full Umbraco site solution — an agency-style base for client work. The name is normalized to a valid namespace (`my-project` → `My.Project`), and the folder `My.Project/` gets:

- **`My.Project.slnx`** + `AGENTS.md`/`CLAUDE.md` describing the project.
- **`My.Project.Umbraco/`** — `dotnet new umbraco` in IDEDevelopment mode (production-mode `appsettings.json`, SourceCodeAuto only in development — commandment-5 compliant), SQLite dev database, unattended install, and uSync pinned to the matching Umbraco major. ModelsBuilder writes to `Models/ModelsBuilder/` with namespace `My.Project.Umbraco.Models`. A migration plan enforces the *UmbraCommandments* on first boot: six document-type folders (Pages, Blocks, Compositions, Data, Repositories, Repository Items), an empty `siteRoot` repository document type (the only thing allowed at the content root), a published **WWW** root node, and every data type organized into `/Umbraco/<editor>` or `/Custom/<editor>` folders — kept that way by a `DataTypeSaved` notification handler. Everything the migration creates (folders, document types, the WWW node, data type folders) gets a **fixed or path-derived key**, so two developers, or two Umbraco Cloud environments, booting on separate databases end up with identical keys instead of colliding uSync/Deploy files.
- **`My.Project.Frontend/`** — MVC-first: **Tailwind 4** for Razor views (`site.css` scans both `Views/**/*.cshtml` and the Vue sources) plus Vue 3 for sprinkled interactivity. Every `src/components/*.ce.vue` auto-registers as a native custom element (`<myproject-hello-world>`) usable directly in Razor views — props via attributes, styles in shadow DOM, no mount scripts. `npm run watch`/`build` output `site.css` + `main.js` to `wwwroot/dist/`.
- **`My.Project.BackofficeExtensions/`** — TypeScript + Vite backoffice entry point with `@umbraco-cms/backoffice` pinned to the CMS major. Outputs to `App_Plugins/my.project.extensions/`; logs to the browser console on boot so you can verify the pipeline instantly.
- **`.mcp.json` + MCPUSER** — the Umbraco MCP server (`@umbraco-cms/mcp-dev`, pinned to the CMS major) configured out of the box. On first boot in Development/Local the site auto-creates an admin API user (`MCPUSER`) with a committed local-only client secret, so every developer who pulls the repo has working MCP immediately; on any other environment, and on any hosted instance (Azure App Service / Umbraco Cloud, container apps, Kubernetes) even when it runs as Development, the user and its credentials are removed if found. `.gitleaksignore` documents why the committed secret is intentional.
- **`UMBRACO-RULES.md`** — the ten project rules (short-form UmbraCommandments), referenced from `AGENTS.md`, which also prescribes the ViewComponent-per-block rendering pattern (adapter partial → plain model → ViewComponent) so block markup renders and tests without Umbraco.

### `bellaboot adapt [path]`
Adapts an existing **Umbraco Cloud** repository (the one Cloud gives you to clone, with a `.umbraco` file and `src/UmbracoProject/`) to the same base `new project` creates, instead of starting fresh:

- Renames `src/UmbracoProject` → `src/<Name>.Umbraco` (folder, csproj, namespaces, launch profile) and rewrites `.umbraco` to match.
- Converts the site from `DevelopmentMode.Backoffice` to IDEDevelopment: drops the runtime Razor compilation package, sets production runtime mode / ModelsBuilder `Nothing` in `appsettings.json`, and SourceCodeAuto in `appsettings.Development.json`. Production runtime mode requires a fixed `UmbracoApplicationUrl`; pass `--live-url`/`--staging-url` (or answer the prompts) to fill it in.
- Adds the commandments migration plan (deterministic keys), `src/<Name>.Frontend/`, `src/<Name>.BackofficeExtensions/`, `.mcp.json` + MCPUSER, `UMBRACO-RULES.md`, `AGENTS.md`/`CLAUDE.md` (written for Umbraco Deploy rather than uSync) and a `<Name>.slnx`.
- `--assets commit` (built CSS/JS committed so Cloud serves them as pushed) or `--assets ci` (build output gitignored, a `cloud.zipignore` added, for CI pipelines that build and deploy through the Cloud API).

Shows a summary and asks before touching anything (`--yes` to skip); commit or stash first so the result is one reviewable diff. Running it on an already adapted repo is a no-op.

### Driving Umbraco as an agent: MCP or CLI
`new project` and `adapt` take `--agent-tools mcp|cli|both` (default `both`). It decides how AI agents reach the running site:

- **`mcp`** writes `.mcp.json`, so MCP clients start Umbraco's official MCP server.
- **`cli`** installs a `bellaboot-drive` skill and documents `bellaboot drive`, with no MCP client or server to configure.

Both use the same local-only API user, so either works on the first boot.

### `bellaboot drive <command>`
Drives a running Umbraco site through the Management API. stdout is always JSON, errors are JSON on stderr, and exit codes are stable (0 ok, 1 API error, 2 usage, 3 auth, 4 not found). Inside a BellaBoot site project it needs no setup:

```
bellaboot drive status
bellaboot drive doctype create --alias blogPost --name "Blog post"
bellaboot drive doctype allow-child siteRoot blogPost
bellaboot drive content create --doctype blogPost --name "Hello" --parent WWW --publish
```

- **Curated commands** for document types, data types, templates, content, media, dictionary, languages, files and webhooks. They accept names and paths as well as GUIDs.
- **Every official MCP tool** as a one-shot command: `drive tool list --search <text>`, `drive tool describe <name>`, `drive tool call <name> --args '<json>'`. This runs Umbraco's own [`@umbraco-cms/mcp-dev`](https://github.com/umbraco/Umbraco-CMS-MCP-Dev) package (MIT), matched to the site's Umbraco major and installed from npm on first use. Needs a Node version that package supports (22, 24 or 26+).
- **Any Management API operation**: `drive ops list|show`, `drive call`, `drive api`.

For other sites, create an API user in the backoffice and run `bellaboot drive login --url <url> --client-id <id> --client-secret <secret> --name <profile>`, or set `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID` and `UMBRACO_CLIENT_SECRET`. `bellaboot drive help --plain` lists everything; `bellaboot drive skill install` adds the skill to an existing repo.

### `bellaboot target [version]`
Spins up an Umbraco test instance at `Umbraco/<version>/` with uSync installed (the latest uSync release matching the Umbraco major, so an Umbraco 17 instance gets uSync 17.x) and a project reference to the backend. Installs the matching `Umbraco.Templates` version so an explicit version (e.g. `17.3.5`) gives you exactly that release. Accepts any version input (see above).

BellaBoot inspects the `Umbraco.Cms` package on NuGet for its required .NET version; if your backend does not target it yet (e.g. an older scaffold targeting Umbraco 19 on net11.0, or a prerelease of the next major), it adds that TargetFramework plus a matching `Umbraco.Cms` reference so the project reference just works.

### Running a package (no `dev` command)
BellaBoot no longer runs the development loop itself — agents (and you) start the processes directly, and every package's `AGENTS.md` says how:

- `dotnet run` in `Umbraco/<version>/`, with `BELLABOOT_DEV=true` so the backend skips its `npm run build` hook.
- `npm run watch` in `<name>.Extension/`, with `OUT_DIR` set to `Umbraco/<version>/wwwroot/App_Plugins/<namelower>.frontend` so builds land in the running site.
- `bellaboot generate` after changing an API contract.

Running `bellaboot dev` prints those commands filled in for the package you are in (packages scaffolded before 1.2 call the watch script `dev`; it is picked up automatically).

### `bellaboot generate [version]`
Regenerates the typed API client in `<name>.Extension/src/api/` from a running instance's OpenAPI spec (`/umbraco/openapi/<name>-api-v1.json` on Umbraco 19, `/umbraco/swagger/<name>-api-v1/swagger.json` on 17.5–18 — both are tried) using [@hey-api/openapi-ts](https://heyapi.dev/).

### `bellaboot publish`
Bumps the backend patch version (`--minor`/`--major`, or `--no-bump`), packs a Release build and pushes it to NuGet (`--api-key` or the `NUGET_API_KEY` env var; `--source` for another feed). Asks for confirmation unless `--yes`.

### `bellaboot nuget [version]`
Increments the backend patch version, packs it to `nuget/`, and spins up a fresh Umbraco instance at `Umbraco/<version>-nuget/` with the package installed from the local feed. Re-running against an existing instance just installs the newly packed version — a fast "test as a real package" loop.

### `bellaboot list` (alias: `ls`)
Lists all Umbraco test instances with their Umbraco.Cms version, type, uSync presence and size on disk.

### `bellaboot dist-usync [source]`
Copies a uSync folder to all other instances — from the named instance, or from the one with the most recently modified uSync files.

### `bellaboot delete <version>` (alias: `del`)
Removes `Umbraco/<version>/` and `Umbraco/<version>-nuget/` from disk and strips their entries from the `.slnx` solution file. Asks for confirmation unless `--yes`.

## Backoffice AI skills

The scaffolded extension project includes npm scripts to install Umbraco backoffice AI skills for your editor of choice:

```
npm run skills:claude
npm run skills:copilot
npm run skills:cursor
npm run skills:windsurf
```

## Tips

- The example section registered by the scaffold only appears after enabling it for your user group (Users → Groups → sections).
- Projects scaffolded by older versions keep working with all commands. Before 0.3 the `BuildExtension` target has no `BELLABOOT_DEV` condition and there is no `generate` script — copy both from a fresh scaffold to get them.
