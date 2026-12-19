# Repository Architecture

This chart describes the current repository structure and project references. It is an architectural map, not a claim that every module listed in product documentation is fully implemented or wired into one application layer.

## System context

```mermaid
flowchart TB
    User[ERP user]
    Desktop["ShouTech.ERP<br/>Windows WPF client"]
    Service["svc<br/>Windows background service"]
    Migrator["SqlMigrator<br/>CLI migration tool"]
    Native["SecEng<br/>native C++ security library"]
    SQLite[(SQLite)]
    PostgreSQL[(PostgreSQL)]
    Webhooks["External HTTP(S)<br/>webhook recipients"]
    MigrationFiles["dba/mig/sqlite<br/>dba/mig/postgresql"]
    Archive["archive<br/>legacy SQL Server/reference material"]

    User --> Desktop
    Desktop --> SQLite
    Desktop --> PostgreSQL
    Service --> SQLite
    Service --> PostgreSQL
    Service --> Webhooks
    Migrator --> MigrationFiles
    Migrator --> SQLite
    Migrator --> PostgreSQL
    subgraph Separate["Outside the .NET solution project graph"]
        Native["SecEng<br/>native C++ security library"]
        Archive["archive<br/>legacy SQL Server/reference material"]
    end
```

The supported active database providers are SQLite and PostgreSQL. SQL Server assets under `archive/` are reference material, not active provider migrations.

## .NET solution project references

```mermaid
flowchart BT
    Domain["Dom (Domain.dll)<br/>entities, enums, interfaces"]
    Application["App<br/>application services"]
    Infrastructure["Infra<br/>database repositories"]
    DesktopApp["ShouTech.ERP<br/>WPF desktop executable"]
    Tests["Kern.Tests<br/>xUnit test project"]
    Migrator["SqlMigrator<br/>standalone CLI"]
    Service["svc<br/>Windows worker executable"]

    Application --> Domain
    Infrastructure --> Domain
    DesktopApp --> Domain
    DesktopApp --> Application
    DesktopApp --> Infrastructure
    Tests --> DesktopApp
    Tests -. "build/reference only<br/>(ReferenceOutputAssembly=false)" .-> Migrator
```

`build/ShouTech.sln` is the checked-in curated .NET solution and includes the active projects shown above. Standalone harnesses under `tools/` and the native `sec/` CMake/C++ build are intentionally validated by their own CI steps and are not solution projects. The root WPF project is `ShouTech.ERP.csproj` (assembly `ShouTech.ERP`). It references `src/Dom/Dom.csproj` (assembly `Domain`), `src/App/App.csproj` (assembly `App`), and `src/Infra/Infra.csproj` (assembly `Infra`). The former SQL Server-only inventory adapter is archived under `archive/legacy_inventory/` and excluded from the active solution. The WPF client also retains legacy presentation-facing services; this is a transitional, mixed architecture rather than a strict single-direction clean-architecture stack.

## Desktop application

```mermaid
flowchart LR
    Startup["App.xaml / App.xaml.cs<br/>WPF startup and lifecycle"]
    Host["Services/AppHost.cs<br/>composition root / service locator"]
    UI["Views, ViewModels,<br/>Navigation, Localization"]
    LegacyServices["Services and Reporting<br/>existing ERP behavior"]
    Application["App"]
    Domain["Dom (Domain.dll)"]
    Infrastructure["Infra"]
    Providers["Microsoft.Data.Sqlite<br/>Npgsql"]
    DB[(SQLite or PostgreSQL)]

    Startup --> Host
    Host --> UI
    UI --> LegacyServices
    UI --> Application
    Application --> Domain
    LegacyServices --> Infrastructure
    Infrastructure --> Domain
    Infrastructure --> Providers
    LegacyServices --> Providers
    Providers --> DB
```

- `AppHost.Initialize()` loads application configuration and initializes shared services. It exposes legacy app services and selected newer application/infrastructure services, including journal and accounting-structure services.
- The root WPF project still includes SQLite and PostgreSQL provider packages because legacy presentation-facing services and repositories use provider APIs directly. `src/Infra/` owns the newer repository implementations, but provider isolation is not yet complete. This is a tracked migration boundary, not a claim of strict UI/data separation.
- Configuration defaults are in `cfg/appset.json`; connection strings should be supplied through `SHOUTECH_CONNECTION_STRING` or `SHOUTECH_DB_CONNECTION`. Provider selection uses `SHOUTECH_DB_PROVIDER`.

## Database schema and background delivery

```mermaid
flowchart LR
    Dev["Developer / deployment operator"]
    Migrator["tools/SqlMigrator"]
    SQL["dba/mig/{sqlite,postgresql}<br/>ordered SQL migrations"]
    History["schema_migrations<br/>IDs and SHA-256 checksums"]
    DB[(SQLite / PostgreSQL)]
    App["ShouTech.ERP and repositories"]
    Outbox["outbound_messages"]
    Worker["svc / OutboundMessageWorker"]
    Endpoint["HTTP(S) webhook"]

    Dev --> Migrator
    Migrator --> SQL
    Migrator --> History
    SQL --> DB
    History --> DB
    App --> DB
    App --> Outbox
    Outbox --> DB
    Worker --> DB
    Worker --> Endpoint
```

The migration tool discovers nested SQL migration files, applies each migration transactionally, and checks stored SHA-256 hashes to detect edits to already-applied files. For an existing database without migration history, it refuses automatic application; `--baseline-existing` should only be used after reviewing the schema and taking a backup.

The service polls the outbox and dispatches HTTP(S) webhooks. Email/SMS connectors and POS synchronization are not currently implemented as active service behavior. The desktop code also contains schema-bootstrap/ensure-schema paths; consult [Database Migrations](DATABASE_MIGRATIONS.md) and the relevant feature code before changing or applying schema behavior.

## Repository map

| Path | Responsibility |
|---|---|
| `ShouTech.ERP.csproj`, `App.xaml`, `App.xaml.cs` | Sole Windows desktop application and bootstrap |
| `app/` | WPF views, view models, services, navigation, reporting, localization, themes, and resources |
| `src/Dom/` | Domain entities, value types, contracts, and business rules |
| `src/App/` | Application use cases and orchestration |
| `src/Infra/` | SQLite/PostgreSQL persistence and infrastructure adapters |
| `archive/legacy_inventory/` | Archived SQL Server-only inventory adapter; excluded from active build |
| `dba/` | Authoritative schema assets and provider-specific migration history |
| `svc/` | Independent Windows background worker |
| `tools/` | SQL migration CLI and developer verification harnesses |
| `tests/` | Automated regression and integration tests |
| `sec/` | Native C++ security library and native tests |
| `cfg/` | Non-secret application defaults |
| `docs/` | Architecture, product, engineering, and user documentation |
| `archive/` | Historical schema snapshots and legacy reference material |

## Architectural caveats

- The WPF app combines older service/repository implementations with the newer `Dom` / `App` / `Infra` projects. The legacy SQL Server inventory adapter is archived and must not be reintroduced as an active dependency. Follow the actual feature call path before deciding where a change belongs.
- The `svc` and `SqlMigrator` projects reference their database providers directly; they do not depend on the infrastructure project.
- Native security code has its own CMake and Visual Studio project files. Its presence does not, by itself, establish that a managed application build compiles or packages the native library.
- Journal reversal creates a posted compensating journal entry (every source line copied with debit and credit swapped) linked through `reversal_of_entry_id`, marks the original entry as reversed, and writes audit events for both entries in one transaction. A unique partial index on `reversal_of_entry_id` prevents a second reversal of the same source entry. The legacy in-memory `AccServ` in `app` does not expose a reversal operation yet; posted corrections must go through the `src/` journal services. See [Accounting reversals](ACCOUNTING_CHART_PERIODS_YEAR_CLOSE.md).
- Product documentation describes a wider ERP feature set than the architecture chart can certify as implemented end-to-end.

## Further reading

- [Developer Roadmap](DEVELOPER_ROADMAP.md) — canonical phased delivery plan and release gates.
- [Developer Handbook](DEVELOPER_HANDBOOK.md) — required engineering practices and quality gates.
- [Module Catalog](MODULE_CATALOG.md) — module responsibilities, dependencies and acceptance evidence.
- [Engineering Reference Library](ENGINEERING_REFERENCE_LIBRARY.md) — external standards and product references.

- [Developer guide](DEV.md)
- [Database migrations](DATABASE_MIGRATIONS.md)
- [Accounting chart, periods, and year close](ACCOUNTING_CHART_PERIODS_YEAR_CLOSE.md)
- [Al-Ameen logic adaptation and caveats](ALAMEEN_LOGIC_ADAPTATION.md)

## Architecture refactoring program

The repository is being re-engineered incrementally. The audited target architecture, dependency rules, module boundaries, file-disposition policy and phase exit gates are maintained in [Architecture Refactoring Plan](REFACTOR.md). Do not treat this target as evidence that all legacy paths have already been migrated.

## Current desktop DI and company database scope

The implementation now uses one root Microsoft DI provider and a replaceable company scope:

1. App.xaml.cs calls AppHost.ConfigureDesktopServices, builds the root provider with scope validation, and passes that provider to AppHost.Initialize.
2. AppHost.ConfigureDesktopServices registers process-wide services as singletons and database-bound service/repository factories as scoped registrations.
3. CompanyDbCtx captures the active provider and connection string once when a company scope is created. A scoped repository cannot be resolved from the root provider.
4. ComWin configures the selected company's runtime database and calls AppHost.RebindDatabaseContext. The host resolves the complete company service graph in a new scope before publishing its compatibility properties, then disposes the previous scope.
5. If creation of the new scope fails, the incomplete scope is disposed and company-service compatibility properties are cleared; the app must not silently continue writing to the previous company's database.
6. App.OnExit stops the online coordinator, disposes the active company scope, and then disposes the root provider.

The static AppHost properties are now a compatibility facade over the current scoped instances, not the intended final consumption pattern. Existing windows and services still use that facade; therefore the composition-root migration is not complete until those consumers are moved to constructor injection and tested. Do not remove the facade or rename public service contracts based on a file-name cleanup.

### File and dependency maps

- docs/FILE_INDEX.md is the generated inventory of every tracked file and directory.
- docs/FILE_DEPENDENCIES.json records conservative explicit path references and reverse references.
- docs/FILE_SEMANTIC_DEPENDENCIES.json records best-effort C# symbol and WPF XAML dependencies, including DI registrations and resolved service consumers.
- docs/FILE_ABBR.md records the short-name convention and protected identifiers.
- tools/gen_index.py and the RepoGraph tool regenerate the structural and semantic maps. CI verifies the generated outputs.

Use all three maps before moving, renaming, merging or deleting a file. The explicit-path graph alone is not a complete call graph; inspect reflection, runtime keys, XAML resources, project items, migrations and tests as well.