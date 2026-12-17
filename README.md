# ShouTech ERP

The Windows desktop ERP application has one startup project at the repository root: `ShouTech.ERP.csproj`.

## Main entry point

- Project: `ShouTech.ERP.csproj`
- WPF application definition: `App.xaml`
- Application bootstrap and lifecycle: `App.xaml.cs`

## Repository map

- [Architecture](docs/ARCHITECTURE.md) — technical layers and project boundaries.
- [Structure audit](docs/STRUCTURE_AUDIT.md) — canonical folder layout and ownership.
- [Complete file/folder index](docs/FILE_INDEX.md) — searchable paths for every repository file and directory.
- [Abbreviation dictionary](docs/FILE_ABBR.md) — shortened file and folder names with their full meanings.
- [Developer guide](DEV.md) — engineering workflow and build guidance.

## Build and run

Install the .NET 10 SDK on Windows. The desktop application, supporting .NET projects, and test project currently target .NET 10. The native security component is built separately with CMake in Windows CI. CI validates the root entry point and the test project; Windows 10/11 compatibility still requires testing on the supported operating-system matrix.

```powershell
dotnet build
dotnet run

# Tests
dotnet test tests/Kern.Tests/Kern.Tests.csproj --configuration Release
```

Plain `dotnet build` / `dotnet run` from the repository root are the
rule: the root holds exactly one project (`ShouTech.ERP.csproj`, no
root solution beside it). WPF markup compilation can leave a
generated `ShouTech.ERP_<hash>_wpftmp.csproj` beside the real project
after an interrupted or failed build; the build deletes stale
`*_wpftmp.csproj` files, any leftover can safely be deleted by hand,
and `dotnet run --project ShouTech.ERP.csproj` remains an unambiguous
fallback while one exists.

The Windows background worker, SQL migration CLI, libraries, and tests remain separate supporting projects. They are not alternate startup points for the desktop ERP.

Developer and user documentation remains under `docs/`.
