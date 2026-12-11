# File Impact Report

Generated from commit: `f79b38e989397e19d2dd6b0977078d8d91f21aee`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 275 |
| `app/SvcApp/AppHost.cs` | 223 |
| `src/Dom/AppError.cs` | 170 |
| `app/SvcApp/ErrorCatalog.cs` | 166 |
| `app/SvcApp/Permissions.cs` | 136 |
| `app/Views/BaseWin.cs` | 136 |
| `app/Views/AppState.cs` | 124 |
| `app/Views/F2WinUi.cs` | 105 |
| `app/SvcApp/VisuId.cs` | 84 |
| `app/AppConfig.cs` | 79 |
| `app/SvcApp/Data.cs` | 73 |
| `app/SvcApp/Auth.cs` | 69 |
| `app/SvcApp/Localization.cs` | 62 |
| `app/SvcApp/DlgSvc.cs` | 60 |
| `app/SvcApp/SchMig.cs` | 58 |
| `app/SvcApp/IServices.cs` | 51 |
| `app/InvDoc.cs` | 50 |
| `App.xaml.cs` | 41 |
| `app/UsrPref.cs` | 40 |
| `src/Infra/JrnRp.cs` | 39 |
| `src/Dom/Entty/ComDoc.cs` | 36 |
| `src/Infra/PartyLedger.cs` | 36 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 35 |
| `src/Infra/GlPosting.cs` | 35 |
| `src/Infra/AccStR.cs` | 33 |
| `app/LocRes/Loc.cs` | 32 |
| `tools/SqlMig/Program.cs` | 32 |
| `tools/StDbConv/Program.cs` | 32 |
| `src/Dom/Entty/MasterCards.cs` | 31 |
| `app/SvcApp/Inventory.cs` | 30 |

## Project and service wiring

Project files: 43; project-reference edges: 39; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 526 C# files, 30 XAML files and 25 native C/C++ files; 4245 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
