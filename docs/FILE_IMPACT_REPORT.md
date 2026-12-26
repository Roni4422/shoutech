# File Impact Report

Generated from commit: `5f265428884a058631b56352f532b7716c41b755`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 309 |
| `app/SvcApp/AppHost.cs` | 238 |
| `src/Infra/GuardedDb.cs` | 187 |
| `src/Dom/NumFmt.cs` | 178 |
| `app/SvcApp/ErrorCatalog.cs` | 177 |
| `app/SvcApp/Permissions.cs` | 155 |
| `app/Views/BaseWin.cs` | 149 |
| `app/Views/AppState.cs` | 142 |
| `app/Views/F2WinUi.cs` | 125 |
| `app/AppConfig.cs` | 93 |
| `app/SvcApp/VisuId.cs` | 91 |
| `app/SvcApp/Auth.cs` | 80 |
| `app/SvcApp/Data.cs` | 79 |
| `app/SvcApp/SchMig.cs` | 73 |
| `app/SvcApp/Localization.cs` | 71 |
| `app/SvcApp/DlgSvc.cs` | 64 |
| `app/InvDoc.cs` | 59 |
| `app/SvcApp/IServices.cs` | 55 |
| `App.xaml.cs` | 52 |
| `src/Dom/Entty/Fin.cs` | 49 |
| `tests/Kern.Tests/TstMig.cs` | 49 |
| `src/Infra/JrnRp.cs` | 48 |
| `app/UsrPref.cs` | 46 |
| `src/Infra/GlPosting.cs` | 45 |
| `src/Infra/PartyLedger.cs` | 45 |
| `src/Infra/AccStR.cs` | 42 |
| `src/Dom/Entty/ComDoc.cs` | 39 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 37 |
| `app/SvcApp/Inventory.cs` | 36 |
| `src/Dom/Entty/MasterCards.cs` | 35 |

## Project and service wiring

Project files: 46; project-reference edges: 42; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 63; AppHost composition slots: 49; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 590 C# files, 30 XAML files and 25 native C/C++ files; 5089 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
