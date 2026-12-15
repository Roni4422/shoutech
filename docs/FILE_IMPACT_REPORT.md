# File Impact Report

Generated from commit: `fdff250c8b7fe68acae42085b22e7e65158b3314`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 265 |
| `app/SvcApp/AppHost.cs` | 220 |
| `app/SvcApp/ErrorCatalog.cs` | 164 |
| `src/Dom/AppError.cs` | 160 |
| `app/Views/BaseWin.cs` | 135 |
| `app/SvcApp/Permissions.cs` | 133 |
| `app/Views/AppState.cs` | 119 |
| `app/Views/F2WinUi.cs` | 106 |
| `app/SvcApp/VisuId.cs` | 85 |
| `app/AppConfig.cs` | 77 |
| `app/SvcApp/Data.cs` | 69 |
| `app/SvcApp/Auth.cs` | 65 |
| `app/SvcApp/Localization.cs` | 62 |
| `app/SvcApp/DlgSvc.cs` | 61 |
| `app/SvcApp/SchMig.cs` | 52 |
| `app/InvDoc.cs` | 50 |
| `app/SvcApp/IServices.cs` | 50 |
| `App.xaml.cs` | 42 |
| `app/UsrPref.cs` | 39 |
| `src/Infra/JrnRp.cs` | 39 |
| `src/Dom/Entty/ComDoc.cs` | 37 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 36 |
| `app/LocRes/Loc.cs` | 33 |
| `src/Infra/GlPosting.cs` | 33 |
| `src/Infra/AccStR.cs` | 32 |
| `app/SvcApp/Inventory.cs` | 30 |
| `src/Dom/Entty/MasterCards.cs` | 30 |
| `src/Infra/PartyLedger.cs` | 30 |
| `app/SvcApp/InvRepo.cs` | 29 |
| `tools/SqlMig/Program.cs` | 29 |

## Project and service wiring

Project files: 40; project-reference edges: 36; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 60; AppHost composition slots: 47; XAML window/view entries: 26.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 513 C# files, 31 XAML files and 25 native C/C++ files; 4168 C# edges, 76 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
