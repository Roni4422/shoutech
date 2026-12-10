# File Impact Report

<<<<<<< HEAD
Generated from commit: `16c63bbdb47afffdc1311f6cdae37afec22735d1`
=======
Generated from commit: `24c8b6b739b4d68d02a52484b3ef18740839bb09`
>>>>>>> origin/reduce-latest-2026-12-04

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 258 |
| `app/SvcApp/AppHost.cs` | 215 |
| `app/SvcApp/ErrorCatalog.cs` | 160 |
| `src/Dom/AppError.cs` | 157 |
| `app/Views/BaseWin.cs` | 131 |
| `app/SvcApp/Permissions.cs` | 128 |
| `app/Views/AppState.cs` | 116 |
| `app/Views/F2WinUi.cs` | 105 |
| `app/SvcApp/VisuId.cs` | 84 |
| `app/AppConfig.cs` | 75 |
| `app/SvcApp/Auth.cs` | 65 |
| `app/SvcApp/Data.cs` | 65 |
| `app/SvcApp/DlgSvc.cs` | 56 |
| `app/SvcApp/SchMig.cs` | 51 |
| `app/SvcApp/IServices.cs` | 50 |
| `app/InvDoc.cs` | 48 |
| `app/SvcApp/Localization.cs` | 46 |
| `App.xaml.cs` | 40 |
| `app/UsrPref.cs` | 39 |
| `src/Infra/JrnRp.cs` | 38 |
| `src/Dom/Entty/ComDoc.cs` | 36 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 35 |
| `src/Infra/GlPosting.cs` | 33 |
| `app/LocRes/Loc.cs` | 32 |
| `src/Infra/AccStR.cs` | 32 |
| `src/Dom/Entty/MasterCards.cs` | 30 |
| `app/SvcApp/InvRepo.cs` | 29 |
| `tools/SqlMig/Program.cs` | 29 |
| `tools/StDbConv/Program.cs` | 29 |
| `app/SvcApp/Inventory.cs` | 28 |

## Project and service wiring

Project files: 40; project-reference edges: 36; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 497 C# files, 30 XAML files and 25 native C/C++ files; 4020 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
