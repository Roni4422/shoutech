# File Impact Report

Generated from commit: `51529b67f7240c82f2eccb19a65a3fedd8946f90`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 251 |
| `app/SvcApp/AppHost.cs` | 208 |
| `app/SvcApp/ErrorCatalog.cs` | 156 |
| `src/Dom/AppError.cs` | 151 |
| `app/Views/BaseWin.cs` | 128 |
| `app/SvcApp/Permissions.cs` | 123 |
| `app/Views/AppState.cs` | 112 |
| `app/Views/F2WinUi.cs` | 101 |
| `app/SvcApp/VisuId.cs` | 81 |
| `app/AppConfig.cs` | 74 |
| `app/SvcApp/Data.cs` | 63 |
| `app/SvcApp/Auth.cs` | 61 |
| `app/SvcApp/SchMig.cs` | 50 |
| `app/InvDoc.cs` | 48 |
| `app/SvcApp/IServices.cs` | 48 |
| `app/SvcApp/Localization.cs` | 43 |
| `App.xaml.cs` | 40 |
| `src/Infra/JrnRp.cs` | 38 |
| `src/Dom/Entty/ComDoc.cs` | 36 |
| `app/UsrPref.cs` | 35 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 35 |
| `src/Infra/GlPosting.cs` | 33 |
| `src/Infra/AccStR.cs` | 32 |
| `app/LocRes/Loc.cs` | 30 |
| `src/Dom/Entty/MasterCards.cs` | 30 |
| `app/SvcApp/InvRepo.cs` | 29 |
| `app/SvcApp/Inventory.cs` | 28 |
| `src/Infra/PartyLedger.cs` | 28 |
| `tools/SqlMig/Program.cs` | 28 |
| `tools/StDbConv/Program.cs` | 28 |

## Project and service wiring

Project files: 39; project-reference edges: 36; explicit source-membership edges: 45; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 480 C# files, 30 XAML files and 25 native C/C++ files; 3852 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
