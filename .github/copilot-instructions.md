# Copilot Instructions — `centralcmd/odyssey`

The rules for this repository live in one place: the root [`CLAUDE.md`](../CLAUDE.md), with the rules for
each feature area in [`docs/architecture/`](../docs/architecture/). Read `CLAUDE.md` before changing code, and
the matching area file before changing code in that area. This file only points there, so the two can never
disagree (issue #719).

The essentials, which `CLAUDE.md` states in full:

- **.NET 10** full-stack finance app: ASP.NET Core API (`Odyssey.Api`), Blazor WebAssembly client
  (`Odyssey.Client`, MudBlazor), background worker (`Odyssey.Worker`), business logic in `Odyssey.Core`, DTOs in
  `Odyssey.Dtos`, one EF Core context (`OdysseyContext`) over one MariaDB database.
- **Build and test:** `dotnet build Odyssey.sln`, then `dotnet test Odyssey.sln --no-build`. Run
  `dotnet format whitespace Odyssey.sln` before pushing; CI checks it.
- **Package versions** are pinned in `Directory.Packages.props`; never add `Version=` to a `.csproj`.
- **Commits and PR titles** follow Conventional Commits with the scopes listed in `CLAUDE.md`.
