# File Impact Report

Generated from commit: `a9e35f6dae35974eaa594ff023731d1462ceed64`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 243 |
| `app/SvcApp/AppHost.cs` | 201 |
| `app/SvcApp/ErrorCatalog.cs` | 150 |
| `src/Dom/AppError.cs` | 147 |
| `app/Views/BaseWin.cs` | 123 |
| `app/SvcApp/Permissions.cs` | 118 |
| `app/Views/AppState.cs` | 109 |
| `app/Views/F2WinUi.cs` | 98 |
| `app/SvcApp/VisuId.cs` | 79 |
| `app/AppConfig.cs` | 73 |
| `app/SvcApp/Data.cs` | 61 |
| `app/SvcApp/Auth.cs` | 55 |
| `app/SvcApp/IServices.cs` | 49 |
| `app/SvcApp/SchMig.cs` | 49 |
| `app/InvDoc.cs` | 48 |
| `App.xaml.cs` | 39 |
| `app/SvcApp/Localization.cs` | 38 |
| `src/Infra/JrnRp.cs` | 37 |
| `app/UsrPref.cs` | 35 |
| `src/Dom/Entty/ComDoc.cs` | 35 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 34 |
| `src/Infra/GlPosting.cs` | 33 |
| `src/Infra/AccStR.cs` | 32 |
| `app/SvcApp/InvRepo.cs` | 29 |
| `src/Dom/Entty/MasterCards.cs` | 29 |
| `app/LocRes/Loc.cs` | 28 |
| `src/Infra/PartyLedger.cs` | 28 |
| `app/Themes/VisuId.xaml` | 27 |
| `tools/SqlMig/Program.cs` | 27 |
| `tools/StDbConv/Program.cs` | 27 |

## Project and service wiring

Project files: 38; project-reference edges: 35; explicit source-membership edges: 45; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 467 C# files, 30 XAML files and 25 native C/C++ files; 3723 C# edges, 76 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
