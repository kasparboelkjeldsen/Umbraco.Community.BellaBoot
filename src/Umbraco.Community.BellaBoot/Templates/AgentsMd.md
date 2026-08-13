# {name}

<!--#frontend-->
{name} is an Umbraco Bellissima (v14+) backoffice package: a .NET backend (NuGet package) plus a TypeScript/Lit frontend extension that runs inside the Umbraco backoffice.
<!--/frontend-->
<!--#backend-only-->
{name} is a backend-only Umbraco package: a .NET class library that packs as a NuGet package and hooks into Umbraco through composers and services — no backoffice UI component.
<!--/backend-only-->

## Created with BellaBoot

This project was scaffolded by [BellaBoot](https://github.com/kasparboelkjeldsen/Umbraco.Community.BellaBoot) (`dotnet tool install -g Umbraco.Community.BellaBoot`). BellaBoot is also the day-to-day workflow tool for this repo — prefer its commands over doing the steps by hand:

| Command | What it does |
|---|---|
| `bellaboot target [version]` | Spin up an Umbraco test instance in `Umbraco/<version>/` (uSync + project reference to the backend) |
<!--#frontend-->
| `bellaboot dev [version]` | Run `dotnet watch` on the instance + `vite build --watch` on the extension, output wired into the instance's `App_Plugins/`. Auto-regenerates the typed API client when the backend contract changes. `--verbose` for raw logs. |
| `bellaboot generate [version]` | Regenerate the typed API client in `{name}.Extension/src/api/` from the running instance's OpenAPI spec |
<!--/frontend-->
<!--#backend-only-->
| `bellaboot dev [version]` | Run `dotnet watch` on the instance with a filtered event log. `--verbose` for raw logs. |
<!--/backend-only-->
| `bellaboot nuget [version]` | Bump patch version, pack to `nuget/`, spin up (or reuse) `Umbraco/<version>-nuget/` with the package installed from the local feed |
| `bellaboot publish` | Bump version, pack a Release build, push to NuGet |
| `bellaboot dist-usync [source]` | Copy uSync content from one instance to all others |
| `bellaboot list` | Show all Umbraco instances in this repo |
| `bellaboot delete <version>` | Remove an instance from disk and the solution |

Run `bellaboot ai-help` for a fuller, agent-oriented reference.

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

- The backend targets net10.0 (Umbraco 17/18). Targeting a prerelease Umbraco with `bellaboot target`/`bellaboot nuget` adds that release's framework to the csproj automatically — code must keep compiling for every listed TargetFramework.
<!--#frontend-->
- The OpenAPI document is named `{name}-api-v1`; swagger JSON lives at `/umbraco/swagger/{name}-api-v1/swagger.json` on a running instance. Keep controller `[MapToApi]` and `SwaggerComposer` in sync with that name.
- API endpoints use backoffice authorization (`AuthorizationPolicies.BackOfficeAccess`); frontend calls need a bearer token from `UMB_AUTH_CONTEXT`.
- Building the backend also builds the extension (`npm run build`) unless the `BELLABOOT_DEV` property/env var is `true` (set automatically by `bellaboot dev`, where vite watch handles it instead).
- The extension's vite output goes to `{name}.Backend/ui/` by default; `bellaboot dev` redirects it into the running instance via the `OUT_DIR` env var.
- The custom section must be enabled for a user group (Users → Groups → add the "{name}" section) before it shows up in the backoffice.
<!--/frontend-->
<!--#backend-only-->
- Register services and hook into Umbraco via `IComposer` classes in `Composers/` — Umbraco discovers them automatically.
- Package configuration belongs in a strongly-typed options section; keep `appsettings-schema.{name}.json` in sync so consuming sites get IntelliSense.
<!--/backend-only-->
