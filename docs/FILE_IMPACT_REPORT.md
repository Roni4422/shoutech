# File Impact Report

Generated from commit: `9f2330514f04bd26db2fd038384248209e42f58b`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 292 |
| `app/SvcApp/AppHost.cs` | 228 |
| `src/Dom/AppError.cs` | 186 |
| `app/SvcApp/ErrorCatalog.cs` | 168 |
| `app/SvcApp/Permissions.cs` | 145 |
| `app/Views/BaseWin.cs` | 140 |
| `app/Views/AppState.cs` | 133 |
| `app/Views/F2WinUi.cs` | 117 |
| `app/AppConfig.cs` | 85 |
| `app/SvcApp/VisuId.cs` | 84 |
| `app/SvcApp/Data.cs` | 74 |
| `app/SvcApp/Auth.cs` | 73 |
| `app/SvcApp/SchMig.cs` | 71 |
| `app/SvcApp/Localization.cs` | 64 |
| `app/SvcApp/DlgSvc.cs` | 60 |
| `app/InvDoc.cs` | 53 |
| `app/SvcApp/IServices.cs` | 51 |
| `tests/Kern.Tests/TstMig.cs` | 46 |
| `App.xaml.cs` | 45 |
| `src/Infra/JrnRp.cs` | 45 |
| `app/UsrPref.cs` | 43 |
| `src/Infra/PartyLedger.cs` | 42 |
| `src/Infra/GlPosting.cs` | 41 |
| `src/Dom/Entty/ComDoc.cs` | 39 |
| `src/Infra/AccStR.cs` | 39 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 37 |
| `src/Dom/Entty/MasterCards.cs` | 34 |
| `app/LocRes/Loc.cs` | 33 |
| `tools/SqlMig/Program.cs` | 33 |
| `tools/StDbConv/Program.cs` | 33 |

## Project and service wiring

Project files: 45; project-reference edges: 40; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 563 C# files, 30 XAML files and 25 native C/C++ files; 4638 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
