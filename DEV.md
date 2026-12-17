# ShouTech ERP Development Guide

## Developer roadmap and engineering standards

Before changing a module, use these canonical documents:

1. [Developer Roadmap](docs/DEVELOPER_ROADMAP.md) — delivery phases, release gates, priorities and Definition of Done.
2. [Developer Handbook](docs/DEVELOPER_HANDBOOK.md) — architecture, database, accounting, security, UI, localization, testing and pull-request rules.
3. [Module Catalog](docs/MODULE_CATALOG.md) — business module ownership, dependencies and acceptance evidence.
4. [Engineering Reference Library](docs/ENGINEERING_REFERENCE_LIBRARY.md) — international ERP, accounting, security, AI and country-authority sources.

The roadmap is a living plan, not a claim that every feature is complete. Update its status only with source, test and CI evidence. Keep all changes on the approved development branch and do not commit directly to `main`.

## Supported databases

ShouTech supports SQLite and PostgreSQL only. SQL Server-specific scripts and implementations are not part of the active runtime.

- Install the .NET 10 SDK. CI currently uses this SDK.
- The desktop application, supporting libraries, background service, SQL migration tool and test project currently target .NET 10. The native security component is built separately with CMake and is not a .NET target.
- CI validates the root application entry point, the test project, the native security build and its license-rejection test. Passing CI does not by itself prove compatibility on every supported Windows 10/11 release; retain that as a separate release-validation requirement.
- SQLite is suitable for local development and single-user deployments.
- PostgreSQL is suitable for server deployments and concurrent multi-user workloads.

## Configure and run

From the repository root, `ShouTech.ERP.csproj` is the application entry point:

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

Use `cfg/appset.json` for non-secret provider defaults. Keep credentials out of source control and provide connection strings through `SHOUTECH_CONNECTION_STRING` or `SHOUTECH_DB_CONNECTION`. Select the provider with `SHOUTECH_DB_PROVIDER=sqlite` or `SHOUTECH_DB_PROVIDER=postgresql`.

Run `dotnet run --project tools/SqlMig/SqlMigrator.csproj -- --provider sqlite --connection "Data Source=./shoutech_erp.sqlite3" --dry-run` to inspect migrations before applying them. Review `docs/DATABASE_MIGRATIONS.md` before migrating an existing database.

The Windows background service currently runs the provider-neutral outbound webhook queue worker. Configure `SHOUTECH_DB_CONNECTION` and optionally `SHOUTECH_DB_PROVIDER=SQLite|PostgreSQL`. POS synchronization is intentionally not advertised as active until a portable, idempotent synchronization contract is defined. See `docs/ALAMEEN_LOGIC_ADAPTATION.md` for the business rules extracted from the Al-Ameen reference archive and the remaining accounting reversal caveat.

## Accounting chart and fiscal close controls

The provider-neutral `AccountingStructureRepository` is exposed through `AppHost.AccountingStructure`. It creates company-specific chart accounts and calendar fiscal years with monthly periods, closes periods in chronological order, and closes years only after all periods are closed and revenue/expense balances have been cleared by a posted closing entry. See `docs/ACCOUNTING_CHART_PERIODS_YEAR_CLOSE.md` before using these controls. Existing databases should be backed up and their chart of accounts and fiscal-year dates reviewed before new postings are enabled.
