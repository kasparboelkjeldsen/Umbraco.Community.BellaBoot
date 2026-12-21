# {name}

<!--#frontend-->
{name} is an Umbraco (17.5–19) backoffice package: a .NET backend (NuGet package) plus a TypeScript/Lit frontend extension that runs inside the Umbraco backoffice.
<!--/frontend-->
<!--#backend-only-->
{name} is a backend-only Umbraco package: a .NET class library that packs as a NuGet package and hooks into Umbraco through composers and services — no backoffice UI component.
<!--/backend-only-->

## Created with BellaBoot

This project was scaffolded by [BellaBoot](https://github.com/kasparboelkjeldsen/Umbraco.Community.BellaBoot) (`dotnet tool install -g Umbraco.Community.BellaBoot`). BellaBoot manages the test instances and packaging for this repo — prefer its commands over doing those steps by hand:

| Command | What it does |
|---|---|
| `bellaboot target [version]` | Spin up an Umbraco test instance in `Umbraco/<version>/` (uSync + project reference to the backend) |
<!--#frontend-->
| `bellaboot generate [version]` | Regenerate the typed API client in `{name}.Extension/src/api/` from the running instance's OpenAPI spec |
<!--/frontend-->
| `bellaboot nuget [version]` | Bump patch version, pack to `nuget/`, spin up (or reuse) `Umbraco/<version>-nuget/` with the package installed from the local feed |
| `bellaboot publish` | Bump version, pack a Release build, push to NuGet |
| `bellaboot dist-usync [source]` | Copy uSync content from one instance to all others |
| `bellaboot list` | Show all Umbraco instances in this repo |
| `bellaboot delete <version>` | Remove an instance from disk and the solution |

`bellaboot help --plain` lists every command and option.

## Running it

Start these yourself as long-running background processes (there is no `bellaboot dev`). `<version>` is a folder under `Umbraco/` — create one with `bellaboot target` first.

<!--#frontend-->
1. **Umbraco** — in `Umbraco/<version>/`, `dotnet run` with `BELLABOOT_DEV=true`, which skips the backend's `npm run build` hook because the watcher builds the extension:
   - PowerShell: `$env:BELLABOOT_DEV='true'; dotnet run`
   - bash: `BELLABOOT_DEV=true dotnet run`

   The URL is in `Umbraco/<version>/Properties/launchSettings.json`. Restart it after C# changes.
2. **Extension** — in `{name}.Extension/`, `npm install` once, then `npm run watch` with `OUT_DIR` pointing into the running instance, so a backoffice reload picks up changes:
   - PowerShell: `$env:OUT_DIR="$PWD/../Umbraco/<version>/wwwroot/App_Plugins/{namelower}.frontend"; npm run watch`
   - bash: `OUT_DIR="$PWD/../Umbraco/<version>/wwwroot/App_Plugins/{namelower}.frontend" npm run watch`
3. **API client** — after changing an API controller's contract, with Umbraco running, run `bellaboot generate` to refresh `{name}.Extension/src/api/`.
<!--/frontend-->
<!--#backend-only-->
In `Umbraco/<version>/`, `dotnet run` (the URL is in `Properties/launchSettings.json`). Restart it after C# changes.
<!--/backend-only-->

## Structure

<!--#frontend-->
```
{name}.slnx                       solution (open this)
{name}.Backend/                   .NET class library, packs as the NuGet package
  Composers/ServiceComposer.cs    DI registrations
  Composers/SwaggerComposer.cs    registers the "{name}-api-v1" OpenAPI document
  Controllers/ExampleController.cs  backoffice API controller (bearer-token auth)
  Services/                       interfaces + Implementation/
  ui/                             compiled frontend output — do not edit by hand
  buildTransitive/                MSBuild props/targets shipped in the NuGet package;
                                  they register the appsettings schema and copy ui/
                                  into a consuming site's App_Plugins/
{name}.Extension/                 Vite + TypeScript + Lit frontend
  src/index.ts                    registers backoffice manifests (section + view)
  src/elements/section-view.ts    example element calling the backend API
  src/api/                        generated typed client (bellaboot generate) — do not edit by hand
  public/umbraco-package.json     backoffice manifest
Umbraco/<version>/                local test instances — never commit as part of the package
nuget/                            local NuGet feed used by `bellaboot nuget`
```
<!--/frontend-->
<!--#backend-only-->
```
{name}.slnx                       solution (open this)
{name}.Backend/                   .NET class library, packs as the NuGet package
  Composers/ServiceComposer.cs    DI registrations
  Services/                       interfaces + Implementation/
  buildTransitive/                MSBuild props shipped in the NuGet package;
                                  they register the appsettings schema in consuming sites
  appsettings-schema.{name}.json  JSON schema for this package's configuration section
Umbraco/<version>/                local test instances — never commit as part of the package
nuget/                            local NuGet feed used by `bellaboot nuget`
```
<!--/backend-only-->

## Conventions

- The backend multi-targets net10.0 (Umbraco 17.5–18) and net11.0 (Umbraco 19) — building it needs the .NET 11 SDK. Targeting a newer Umbraco with `bellaboot target`/`bellaboot nuget` adds that release's framework to the csproj automatically — code must keep compiling for every listed TargetFramework.
<!--#frontend-->
- The OpenAPI document is named `{name}-api-v1`; on a running instance it lives at `/umbraco/openapi/{name}-api-v1.json` (Umbraco 19) or `/umbraco/swagger/{name}-api-v1/swagger.json` (17.5–18). Keep controller `[MapToApi]` and `SwaggerComposer` in sync with that name.
- API endpoints use backoffice authorization (`AuthorizationPolicies.BackOfficeAccess`); frontend calls need a bearer token from `UMB_AUTH_CONTEXT`.
- Building the backend also builds the extension (`npm run build`) unless the `BELLABOOT_DEV` property/env var is `true` (set it while `npm run watch` is running).
- The extension's vite output goes to `{name}.Backend/ui/` by default (that is what gets packed); `OUT_DIR` redirects it into a running instance.
- The custom section must be enabled for a user group (Users → Groups → add the "{name}" section) before it shows up in the backoffice.
<!--/frontend-->
<!--#backend-only-->
- Register services and hook into Umbraco via `IComposer` classes in `Composers/` — Umbraco discovers them automatically.
- Package configuration belongs in a strongly-typed options section; keep `appsettings-schema.{name}.json` in sync so consuming sites get IntelliSense.
<!--/backend-only-->
