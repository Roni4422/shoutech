# File Impact Report

Generated from commit: `a9d07b00152fd58ee9073fcfce098522af6309fc`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 267 |
| `app/SvcApp/AppHost.cs` | 219 |
| `app/SvcApp/ErrorCatalog.cs` | 164 |
| `src/Dom/AppError.cs` | 163 |
| `app/Views/BaseWin.cs` | 134 |
| `app/SvcApp/Permissions.cs` | 133 |
| `app/Views/AppState.cs` | 121 |
| `app/Views/F2WinUi.cs` | 105 |
| `app/SvcApp/VisuId.cs` | 84 |
| `app/AppConfig.cs` | 78 |
| `app/SvcApp/Data.cs` | 70 |
| `app/SvcApp/Auth.cs` | 67 |
| `app/SvcApp/Localization.cs` | 62 |
| `app/SvcApp/DlgSvc.cs` | 60 |
| `app/SvcApp/SchMig.cs` | 55 |
| `app/InvDoc.cs` | 50 |
| `app/SvcApp/IServices.cs` | 50 |
| `App.xaml.cs` | 41 |
| `app/UsrPref.cs` | 40 |
| `src/Infra/JrnRp.cs` | 39 |
| `src/Dom/Entty/ComDoc.cs` | 36 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 35 |
| `src/Infra/GlPosting.cs` | 34 |
| `src/Infra/AccStR.cs` | 33 |
| `src/Infra/PartyLedger.cs` | 33 |
| `app/LocRes/Loc.cs` | 32 |
| `src/Dom/Entty/MasterCards.cs` | 31 |
| `tools/SqlMig/Program.cs` | 31 |
| `tools/StDbConv/Program.cs` | 31 |
| `app/SvcApp/Inventory.cs` | 30 |

## Project and service wiring

Project files: 42; project-reference edges: 38; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 515 C# files, 30 XAML files and 25 native C/C++ files; 4164 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
