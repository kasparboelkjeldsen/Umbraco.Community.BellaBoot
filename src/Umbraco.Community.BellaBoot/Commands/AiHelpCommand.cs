using System.CommandLine;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class AiHelpCommand
{
    private const string Text = """
        BellaBoot — Umbraco Bellissima (v14+) package & site project scaffolding CLI
        dotnet tool install -g Umbraco.Community.BellaBoot

        COMMANDS

        bellaboot new package <name> [--output|-o <dir>] [--author <name>] [--backend-only|-b]
          Creates <name>.slnx, <name>.Backend/, <name>.Extension/, AGENTS.md and CLAUDE.md.
          --backend-only skips the Extension entirely: no ui/, no BuildExtension npm hook,
          no example controller/swagger — just the composer, an example service, and the
          appsettings schema wired through buildTransitive props. It still packs to NuGet,
          and target/nuget/dev/list/delete all work (dev runs dotnet watch only).
          Backend: net10.0 NuGet package (Umbraco 17/18), MSBuild targets that copy ui/ to Umbraco
            wwwroot/App_Plugins/<namelower>.frontend on build, JSON schema, ServiceComposer,
            example API controller/service, and a SwaggerComposer registering the OpenAPI
            document "<name>-api-v1". Building Backend triggers npm run build in Extension
            (AfterTargets) unless the BELLABOOT_DEV env var/property is "true".
          Extension: Vite + TypeScript, esproj for VS, outputs to Backend/ui/ by default.
            Registers an example section + section view calling the API. Has a "generate"
            npm script (openapi-ts) that writes a typed client to src/api/ using the
            SWAGGER_URL env var. Set OUT_DIR env var to redirect vite output to a live
            Umbraco wwwroot (used by dev command).

        bellaboot new project <name> [version] [--output|-o <dir>] [--email] [--password] [--friendly-name]
          Scaffolds a full Umbraco site solution (agency base for client projects) in <Name>/.
          The name is normalized to a valid namespace (my-project -> My.Project). Version is
          Latest (default), LTS or a semver string. Creates:
            <Name>.slnx, AGENTS.md, CLAUDE.md, UMBRACO-RULES.md (the ten project rules)
            .mcp.json               Umbraco MCP server (@umbraco-cms/mcp-dev pinned to the CMS
              major, base URL baked from launchSettings, override via UMBRACO_MCP_URL). Works
              with zero setup: on first boot in Development/Local a McpApiUserHandler creates
              an admin API user MCPUSER (client id umbraco-back-office-mcp-local-only) with a
              committed local-only secret; on any other environment the handler DELETES that
              user if present. .gitleaksignore documents why the secret is committable.
            AGENTS.md also prescribes the block rendering pattern: one ViewComponent per block
              (adapter partial maps block content -> plain model -> Component.InvokeAsync;
              markup in Views/Shared/Components/<Name>/Default.cshtml) so components render
              and test without Umbraco.
            <Name>.Umbraco/               dotnet new umbraco (IDEDevelopment mode: appsettings.json
              is Production/Nothing/UseHttps, appsettings.Development.json is Development +
              SourceCodeAuto), SQLite dev database, unattended install, uSync pinned to the
              matching major. ModelsBuilder writes to Models/ModelsBuilder with namespace
              <Name>.Umbraco.Models. Ships a package migration plan ("the UmbraCommandments"):
              six document type folders (Pages, Blocks, Compositions, Data, Repositories,
              Repository Items), a siteRoot document type (Repositories folder, icon-globe,
              allowed at root), a published WWW content node at the root, and organizes all
              data types into /Umbraco/<editorAlias> or /Custom/<editorAlias> folders. A
              DataTypeSaved notification handler keeps organizing data types saved at the root.
            <Name>.Frontend/              MVC-first frontend: Tailwind 4 (site.css scans BOTH
              <Name>.Umbraco/Views/**/*.cshtml and the Vue sources via @source) + Vue 3 for
              sprinkled interactivity. Every src/components/*.ce.vue is auto-registered as a
              custom element <{el}-kebab-name> for direct use in Razor views. npm run build|watch
              outputs site.css + main.js to <Name>.Umbraco/wwwroot/dist
              (link ~/dist/site.css, script ~/dist/main.js).
            <Name>.BackofficeExtensions/  TypeScript + Vite, @umbraco-cms/backoffice pinned to
              the CMS major (^<major>.0.0). Single entry point src/index.ts registers manifests;
              npm run build|watch outputs to <Name>.Umbraco/App_Plugins/<namelower>.extensions.
          Note: target/nuget/dev/generate/list are package-workflow commands and do not apply
          to site projects — use dotnet run + npm run watch directly.

        bellaboot target [version] [--output|-o <dir>] [--models-mode|-mm <mode>]
          Installs Umbraco.Templates pinned to the requested version (resolves Latest from
          releases.umbraco.com), installs Umbraco to Umbraco/<version>/ with uSync (latest
          uSync of the matching Umbraco major, resolved from NuGet), adds a
          ProjectReference to the backend, and adds the project to the solution in /Umbraco/.
          Umbraco project is named Umbraco-<version>. When the version is a prerelease
          (e.g. 19.0.0-rc), the Umbraco.Cms nuspec on NuGet is inspected for its required
          .NET framework, and that TargetFramework + a matching Umbraco.Cms reference are
          added to the backend csproj automatically.

        bellaboot nuget [version] [--output|-o <dir>] [--models-mode|-mm <mode>]
          Increments backend patch version, runs dotnet pack to nuget/ (bump reverted if pack
          fails). If Umbraco/<version>-nuget/ already exists, just installs the new package
          version into it. Otherwise installs a fresh Umbraco to Umbraco/<version>-nuget/
          with uSync, installs the packed package from the local feed, and writes a
          nuget.config pointing at nuget/. Project named Umbraco-<version>-nuget.

        bellaboot dev [version] [--output|-o <dir>] [--frontend-only|-f] [--verbose|-v]
                      [--no-generate] [--open]
          Picks a target from Umbraco/ (auto if one, prompts if many, or use version arg).
          In a backend-only package (no *.Extension folder) it runs dotnet watch alone.
          Starts dotnet watch run in the Umbraco project dir (with BELLABOOT_DEV=true and,
          unless --verbose, Serilog quieted to Warning) and npm run dev in Extension with
          OUT_DIR=Umbraco/<version>/wwwroot/App_Plugins/<namelower>.frontend.
          By default shows a filtered event log (listening URL, file changes, rebuild times,
          errors/warnings); raw streams are written to .bellaboot/logs/{dotnet,vite}.log and
          shown live with --verbose. After each app (re)start or hot reload it fetches the
          swagger JSON, and when the hash differs from .bellaboot/swagger.hash it runs the
          extension's generate script to regenerate src/api/ (disable with --no-generate).
          If either process dies the other is stopped and the last log lines are printed.
          --open launches the backoffice in the browser once listening.

        bellaboot generate [version] [--output|-o <dir>]
          Fetches https://<instance>/umbraco/swagger/<PackageId>-api-v1/swagger.json from the
          running instance (URL read from Properties/launchSettings.json) and runs the
          extension's generate npm script (openapi-ts) to write a typed client to src/api/.
          The instance must be running. Requires the generate script (BellaBoot 0.3+ scaffolds).

        bellaboot list [--output|-o <dir>]   (alias: ls)
          Table of Umbraco/ instances: folder, Umbraco.Cms version, type (project reference
          vs local nuget feed), uSync presence, size on disk.

        bellaboot dist-usync [source] [--output|-o <dir>]
          Copies a uSync/ folder to all other Umbraco instances. Source is the given instance
          folder name, or the one with the newest uSync file when omitted.

        bellaboot delete <version> [--yes|-y] [--output|-o <dir>]   (alias: del)
          Removes Umbraco/<version>/ and Umbraco/<version>-nuget/ from disk and removes
          their project entries from the .slnx solution file (drops the /Umbraco/ folder
          element if it becomes empty). Prompts for confirmation unless --yes.

        STRUCTURE (after new + target)
          <name>.slnx
          AGENTS.md / CLAUDE.md         project guide for agents and humans
          <name>.Backend/
            <name>.Backend.csproj       net10.0 NuGet package (prerelease targets add TFMs)
            buildTransitive/            <name>.props  <name>.targets
            ui/                         compiled frontend output (do not edit)
            Composers/                  ServiceComposer.cs  SwaggerComposer.cs
            Controllers/ExampleController.cs
            Services/                   IExampleService.cs  Implementation/ExampleService.cs
          <name>.Extension/
            <name>.Extension.esproj
            openapi-ts.config.js        reads SWAGGER_URL env var
            src/index.ts                registers section + section view manifests
            src/elements/section-view.ts
            src/api/                    generated typed client (do not edit)
            public/umbraco-package.json
            vite.config.ts              reads OUT_DIR env var
          Umbraco/
            <version>/                  Umbraco project with uSync + ProjectReference to Backend
            <version>-nuget/            Umbraco project with uSync + local NuGet package
          .bellaboot/                   dev logs + swagger hash (safe to delete/gitignore)
        """;

    public static Command Build()
    {
        var command = new Command("ai-help", "Print a compact description of all commands for AI-agent consumption");
        command.SetAction((_) =>
        {
            AnsiConsole.WriteLine(Text);
            return 0;
        });

        return command;
    }
}
