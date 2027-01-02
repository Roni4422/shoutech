# File Impact Report

Generated from commit: `4d43f5d9efbbf5abd68f92ba9879355b6e3c7fa6`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 315 |
| `app/SvcApp/AppHost.cs` | 243 |
| `src/Infra/GuardedDb.cs` | 197 |
| `src/Dom/NumFmt.cs` | 185 |
| `app/SvcApp/ErrorCatalog.cs` | 180 |
| `app/SvcApp/Permissions.cs` | 161 |
| `app/Views/BaseWin.cs` | 149 |
| `app/Views/AppState.cs` | 147 |
| `app/SvcApp/DlgSvc.cs` | 138 |
| `app/Views/F2WinUi.cs` | 125 |
| `app/AppConfig.cs` | 98 |
| `app/SvcApp/VisuId.cs` | 93 |
| `app/SvcApp/Auth.cs` | 83 |
| `app/SvcApp/Data.cs` | 82 |
| `app/SvcApp/SchMig.cs` | 75 |
| `app/SvcApp/Localization.cs` | 72 |
| `app/InvDoc.cs` | 61 |
| `app/SvcApp/IServices.cs` | 57 |
| `App.xaml.cs` | 55 |
| `tests/Kern.Tests/TstMig.cs` | 51 |
| `src/Dom/Entty/Fin.cs` | 49 |
| `src/Infra/JrnRp.cs` | 49 |
| `src/Infra/PartyLedger.cs` | 49 |
| `src/Infra/GlPosting.cs` | 47 |
| `app/SvcApp/WinAct.cs` | 43 |
| `src/Infra/AccStR.cs` | 42 |
| `src/Dom/Entty/ComDoc.cs` | 39 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 37 |
| `app/SvcApp/Inventory.cs` | 36 |
| `app/SvcApp/InvRepo.cs` | 36 |

## Project and service wiring

Project files: 54; project-reference edges: 51; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 63; AppHost composition slots: 49; XAML window/view entries: 24.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 622 C# files, 28 XAML files and 25 native C/C++ files; 5472 C# edges, 75 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
