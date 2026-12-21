# {name} — Claude Instructions

<!--#frontend-->
{name} is an Umbraco (17.5–19) backoffice package (backend NuGet + TypeScript/Lit frontend extension), scaffolded and managed with [BellaBoot](https://github.com/kasparboelkjeldsen/Umbraco.Community.BellaBoot) (`dotnet tool install -g Umbraco.Community.BellaBoot`).
<!--/frontend-->
<!--#backend-only-->
{name} is a backend-only Umbraco package (a .NET class library packed as NuGet, no backoffice UI), scaffolded and managed with [BellaBoot](https://github.com/kasparboelkjeldsen/Umbraco.Community.BellaBoot) (`dotnet tool install -g Umbraco.Community.BellaBoot`).
<!--/backend-only-->

Read **AGENTS.md** in this directory for the full project description, structure, conventions, and the BellaBoot command reference — it is the canonical guide for working in this repo.

Quick rules:

- Use `bellaboot` commands for test instances, packing and publishing (`bellaboot help --plain` prints the reference). Run the test instance and the extension watcher yourself, as described under "Running it" in AGENTS.md.
<!--#frontend-->
- `{name}.Backend/ui/` and `{name}.Extension/src/api/` are generated output — never edit them by hand.
<!--/frontend-->
- Backend multi-targets net10.0 (Umbraco 17.5–18) and net11.0 (Umbraco 19); targeting a newer Umbraco can add further frameworks to the csproj — code must compile for all listed TargetFrameworks.
- `Umbraco/<version>/` folders are disposable local test instances, not part of the package.
