# File Impact Report

Generated from commit: `20250288d29a08be003a2c6bcf38de7a407ef8cc`

This report ranks files by the number of distinct tracked source files that reference them in the current best-effort semantic graph. A high count means a change may have a wider impact; it is not a measure of file quality or proof of runtime usage.

## Highest-dependency files

| File | Direct dependents |
|---|---:|
| `src/Dom/ErrorCodes.cs` | 311 |
| `app/SvcApp/AppHost.cs` | 240 |
| `src/Infra/GuardedDb.cs` | 189 |
| `src/Dom/NumFmt.cs` | 180 |
| `app/SvcApp/ErrorCatalog.cs` | 179 |
| `app/SvcApp/Permissions.cs` | 156 |
| `app/Views/BaseWin.cs` | 149 |
| `app/Views/AppState.cs` | 144 |
| `app/Views/F2WinUi.cs` | 125 |
| `app/AppConfig.cs` | 95 |
| `app/SvcApp/VisuId.cs` | 91 |
| `app/SvcApp/Auth.cs` | 81 |
| `app/SvcApp/Data.cs` | 80 |
| `app/SvcApp/SchMig.cs` | 74 |
| `app/SvcApp/Localization.cs` | 71 |
| `app/SvcApp/DlgSvc.cs` | 65 |
| `app/InvDoc.cs` | 59 |
| `app/SvcApp/IServices.cs` | 54 |
| `App.xaml.cs` | 53 |
| `tests/Kern.Tests/TstMig.cs` | 50 |
| `src/Dom/Entty/Fin.cs` | 49 |
| `src/Infra/JrnRp.cs` | 48 |
| `app/UsrPref.cs` | 46 |
| `src/Infra/GlPosting.cs` | 45 |
| `src/Infra/PartyLedger.cs` | 45 |
| `app/SvcApp/WinAct.cs` | 43 |
| `src/Infra/AccStR.cs` | 42 |
| `src/Dom/Entty/ComDoc.cs` | 39 |
| `src/Dom/Intfc/ICommDocRepo.cs` | 37 |
| `app/SvcApp/Inventory.cs` | 36 |

## Project and service wiring

Project files: 46; project-reference edges: 42; explicit source-membership edges: 48; MSBuild import edges: 0.

DI registrations: 63; AppHost composition slots: 49; XAML window/view entries: 25.

See `project_graph`, `dependency_injection` and `window_catalog` in `FILE_SEMANTIC_DEPENDENCIES.json` for detailed links and reverse dependents.

## Before modifying or deleting a file

1. Inspect its direct dependents in `FILE_SEMANTIC_DEPENDENCIES.json` under `reverse_dependents`.
2. Inspect its explicit path references in `FILE_DEPENDENCIES.json`.
3. Search for reflection, dependency-injection registrations, resource keys, generated code and runtime-composed paths; these may not be represented.
4. Build the affected projects and run their tests. Do not delete a file solely because this report shows no dependents.

Scope: 594 C# files, 30 XAML files and 25 native C/C++ files; 5142 C# edges, 77 XAML edges and 52 native include edges.

The graph is best-effort. Unresolved framework or cross-project symbols, conditional native includes, compiler include paths, reflection, runtime DI, generated code, dynamic resource keys and runtime-composed paths can be absent.
