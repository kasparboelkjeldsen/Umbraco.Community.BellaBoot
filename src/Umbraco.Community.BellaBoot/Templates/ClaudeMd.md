# {name} — Claude Instructions

<!--#frontend-->
{name} is an Umbraco Bellissima (v14+) backoffice package (backend NuGet + TypeScript/Lit frontend extension), scaffolded and managed with [BellaBoot](https://github.com/kasparboelkjeldsen/Umbraco.Community.BellaBoot) (`dotnet tool install -g Umbraco.Community.BellaBoot`).
<!--/frontend-->
<!--#backend-only-->
{name} is a backend-only Umbraco package (a .NET class library packed as NuGet, no backoffice UI), scaffolded and managed with [BellaBoot](https://github.com/kasparboelkjeldsen/Umbraco.Community.BellaBoot) (`dotnet tool install -g Umbraco.Community.BellaBoot`).
<!--/backend-only-->

Read **AGENTS.md** in this directory for the full project description, structure, conventions, and the BellaBoot command reference — it is the canonical guide for working in this repo.

Quick rules:

- Use `bellaboot` commands for workflow tasks (test instances, dev loop, packing, publishing) instead of manual steps; `bellaboot ai-help` prints the full reference.
<!--#frontend-->
- `{name}.Backend/ui/` and `{name}.Extension/src/api/` are generated output — never edit them by hand.
<!--/frontend-->
- Backend targets net10.0 (Umbraco 17/18); targeting a prerelease Umbraco can add newer frameworks to the csproj — code must compile for all listed TargetFrameworks.
- `Umbraco/<version>/` folders are disposable local test instances, not part of the package.
