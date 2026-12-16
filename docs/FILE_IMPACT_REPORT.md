# File Impact Report

Generated from commit: `36b18bc1b36b9a11ce042d39c1a09bf1035181f0`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 288 |
| `app/SvcApp/AppHost.cs` | 225 |
| `src/Dom/AppError.cs` | 182 |
| `app/SvcApp/ErrorCatalog.cs` | 167 |
| `app/SvcApp/Permissions.cs` | 140 |
| `app/Views/BaseWin.cs` | 139 |
| `app/Views/AppState.cs` | 130 |
| `app/Views/F2WinUi.cs` | 109 |
| `app/SvcApp/VisuId.cs` | 84 |
| `app/AppConfig.cs` | 83 |
| `app/SvcApp/Data.cs` | 74 |
| `app/SvcApp/Auth.cs` | 72 |
| `app/SvcApp/SchMig.cs` | 67 |
| `app/SvcApp/Localization.cs` | 64 |
| `app/SvcApp/DlgSvc.cs` | 60 |
| `app/InvDoc.cs` | 51 |
| `app/SvcApp/IServices.cs` | 51 |
| `App.xaml.cs` | 43 |
| `src/Infra/JrnRp.cs` | 43 |
| `app/UsrPref.cs` | 42 |
| `src/Infra/PartyLedger.cs` | 42 |
| `src/Infra/GlPosting.cs` | 41 |
| `src/Dom/Entty/ComDoc.cs` | 38 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 37 |
| `src/Infra/AccStR.cs` | 37 |
| `src/Dom/Entty/MasterCards.cs` | 33 |
| `tools/SqlMig/Program.cs` | 33 |
| `tools/StDbConv/Program.cs` | 33 |
| `app/LocRes/Loc.cs` | 32 |
| `app/SvcApp/Inventory.cs` | 31 |

## Project and service wiring

Project files: 44; project-reference edges: 40; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 546 C# files, 30 XAML files and 25 native C/C++ files; 4450 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
