# File Impact Report

<<<<<<< HEAD
Generated from commit: `2405b86cdbb5846031538fd1464a7e2473f6e48f`
=======
Generated from commit: `3a9cc7b3a054bfe38bd821b67cdb9d2de00b067e`
>>>>>>> origin/reduce-latest-2026-12-04

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 248 |
| `app/SvcApp/AppHost.cs` | 206 |
| `app/SvcApp/ErrorCatalog.cs` | 154 |
| `src/Dom/AppError.cs` | 150 |
| `app/Views/BaseWin.cs` | 126 |
| `app/SvcApp/Permissions.cs` | 120 |
| `app/Views/AppState.cs` | 111 |
| `app/Views/F2WinUi.cs` | 100 |
| `app/SvcApp/VisuId.cs` | 81 |
| `app/AppConfig.cs` | 74 |
| `app/SvcApp/Data.cs` | 62 |
| `app/SvcApp/Auth.cs` | 58 |
| `app/SvcApp/SchMig.cs` | 50 |
| `app/InvDoc.cs` | 48 |
| `app/SvcApp/IServices.cs` | 48 |
| `app/SvcApp/Localization.cs` | 41 |
| `App.xaml.cs` | 40 |
| `src/Infra/JrnRp.cs` | 38 |
| `src/Dom/Entty/ComDoc.cs` | 36 |
| `app/UsrPref.cs` | 35 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 35 |
| `src/Infra/GlPosting.cs` | 33 |
| `src/Infra/AccStR.cs` | 32 |
| `app/SvcApp/InvRepo.cs` | 29 |
| `src/Dom/Entty/MasterCards.cs` | 29 |
| `app/LocRes/Loc.cs` | 28 |
| `src/Infra/PartyLedger.cs` | 28 |
| `tools/SqlMig/Program.cs` | 28 |
| `tools/StDbConv/Program.cs` | 28 |
| `app/SvcApp/Inventory.cs` | 27 |

## Project and service wiring

Project files: 39; project-reference edges: 36; explicit source-membership edges: 45; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 476 C# files, 30 XAML files and 25 native C/C++ files; 3803 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
