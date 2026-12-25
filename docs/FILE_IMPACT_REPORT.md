# File Impact Report

Generated from commit: `5149d217006e5731bbcd4ce4196cb00d9b02b894`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 303 |
| `app/SvcApp/AppHost.cs` | 235 |
| `src/Dom/AppError.cs` | 194 |
| `src/Infra/GuardedDb.cs` | 180 |
| `app/SvcApp/ErrorCatalog.cs` | 175 |
| `app/SvcApp/Permissions.cs` | 149 |
| `app/Views/BaseWin.cs` | 145 |
| `app/Views/AppState.cs` | 138 |
| `app/Views/F2WinUi.cs` | 122 |
| `app/SvcApp/VisuId.cs` | 90 |
| `app/AppConfig.cs` | 89 |
| `app/SvcApp/Auth.cs` | 77 |
| `app/SvcApp/Data.cs` | 77 |
| `app/SvcApp/SchMig.cs` | 71 |
| `app/SvcApp/Localization.cs` | 69 |
| `app/SvcApp/DlgSvc.cs` | 63 |
| `app/InvDoc.cs` | 58 |
| `app/SvcApp/IServices.cs` | 55 |
| `App.xaml.cs` | 51 |
| `tests/Kern.Tests/TstMig.cs` | 48 |
| `src/Infra/JrnRp.cs` | 47 |
| `app/UsrPref.cs` | 45 |
| `src/Infra/PartyLedger.cs` | 44 |
| `src/Infra/GlPosting.cs` | 43 |
| `src/Dom/Entty/ComDoc.cs` | 39 |
| `src/Infra/AccStR.cs` | 39 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 37 |
| `app/SvcApp/Inventory.cs` | 36 |
| `src/Dom/Entty/MasterCards.cs` | 35 |
| `app/LocRes/Loc.cs` | 34 |

## Project and service wiring

Project files: 45; project-reference edges: 40; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 600 C# files, 30 XAML files and 25 native C/C++ files; 5128 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
