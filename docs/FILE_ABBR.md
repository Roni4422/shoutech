# ShouTech ERP — Naming and Abbreviation Reference

This document describes the names and locations that exist on the current repository branch. The generated [File and Folder Index](FILE_INDEX.md) is the authoritative inventory of individual paths; this guide explains the naming conventions and the principal abbreviations.

## Naming rules

- Keep established public type names, database identifiers, migration IDs, resource keys and serialized contract names stable unless a separately reviewed compatibility change is made.
- Use concise, meaningful names for new internal files and folders. Prefer an established abbreviation over inventing another spelling.
- Do not shorten names when doing so makes the business meaning ambiguous.
- Keep WPF XAML and its code-behind together. They are a single UI unit, not duplicate files.
- Keep large cohesive source files intact when splitting them would add indirection without improving ownership or maintainability.
- Do not rename or merge applied SQL migrations. Migration identity and checksums are part of the database upgrade contract.
- User-facing text belongs in localization resources; source code and comments use English.

## Canonical folder names

| Path token | Meaning | Ownership |
|---|---|---|
| `app/` | Desktop application presentation | WPF windows, view models, UI services, navigation, reports, localization and themes |
| `src/Dom/` | Domain | Entities, value types, enums, contracts and business rules |
| `src/App/` | Application | Use cases and orchestration |
| `src/Infra/` | Infrastructure | Persistence, repositories and external adapters |
| `dba/` | Database assets | Authoritative DDL, seeds and provider migrations |
| `svc/` | Background service | Independent Windows worker |
| `tools/` | Developer tools | Migration CLI and focused verification harnesses |
| `tests/` | Automated tests | Regression and integration test projects |
| `sec/` | Security | Native C++ security library and tests |
| `cfg/` | Configuration | Non-secret application defaults |
| `docs/` | Documentation | Architecture, engineering, product and user guides |

The desktop startup is at the repository root: `ShouTech.ERP.csproj`, `App.xaml` and `App.xaml.cs`. There is no second WPF application definition under `app/`.

## Common file-name tokens

| Token | Meaning | Usage |
|---|---|---|
| `Acc` | Accounting / account | Accounting windows and services |
| `App` | Application | Application-level composition and configuration |
| `Bkp` | Backup | Backup operations and UI |
| `Cat` | Class | Class maintenance |
| `Com` | Company or commercial, depending on context | Use the containing namespace and type to disambiguate |
| `Cfg` | Configuration | Configuration types |
| `Coa` | Chart of accounts | Accounting structure |
| `Dom` | Domain | Domain project |
| `Inv` | Inventory or invoice, depending on context | Use the containing module and type to disambiguate |
| `Infra` | Infrastructure | Persistence and external adapters |
| `Jrn` | Journal | Journal entry and journal UI |
| `Loc` | Localization | Language and localized resources |
| `Mat` | Material | Inventory master data |
| `Mod` | Module | Module navigation and workspace |
| `Nav` | Navigation | Navigation services and models |
| `Pos` | Point of sale | POS operations |
| `Prm` | Permission | Access control |
| `Pur` | Purchase | Purchasing workflows |
| `Rep` / `Rpt` | Report / reporting | Reporting features |
| `Sal` | Sales | Sales workflows |
| `Svc` / `Serv` | Service | Service types |
| `Sup` | Supplier | Supplier workflows |
| `Tax` | Tax | Tax setup, calculation and reporting |
| `VM` | ViewModel | Presentation state and commands |
| `Win` | Window | WPF window types |
| `Wrt` | Writer | File or document writer |
| `Xpt` | Export | Export pipeline |

Abbreviations such as `Inv` and `Com` are context-sensitive. Do not infer a type's business meaning from a short token alone.

## Current entry-point and project map

| Path | Purpose |
|---|---|
| `ShouTech.ERP.csproj` | Sole WPF desktop executable project |
| `App.xaml`, `App.xaml.cs` | WPF application definition and lifecycle |
| `build/ShouTech.sln` | Product and engineering solution |
| `src/Dom/Dom.csproj` | Domain library; preserves the `Domain` assembly identity |
| `src/App/App.csproj` | Application use-case library |
| `src/Infra/Infra.csproj` | Infrastructure library |

| `docs/FILE_INDEX.md` | Generated complete path inventory |
| `tools/gen_index.py` | File and folder index generator |

## UI file groups

A WPF view and its code-behind are intentionally paired. Examples from the current tree:

```text
app/Views/MWin.xaml       + app/Views/MWin.xaml.cs
app/Views/LogWin.xaml     + app/Views/LogWin.xaml.cs
app/Views/ComWin.xaml     + app/Views/ComWin.xaml.cs
app/Views/BinWin.xaml     + app/Views/BinWin.xaml.cs
app/Views/ModuleWorkspaceView.xaml
                          + app/Views/ModuleWorkspaceView.xaml.cs
app/Views/MatCard.xaml
                          + app/Views/MatCard.xaml.cs
```

## Maintenance

After adding, moving or removing files, regenerate the index from the repository root:

```powershell
python tools/gen_index.py
```

Update this reference only for conventions and abbreviations that are actually used. Do not maintain speculative “original long name” mappings or list files that no longer exist.

## Preferred short names for internal files

Use these established abbreviations for new internal implementation files when the resulting name remains clear:

| Long concept | Preferred file token |
|---|---|
| Accounting structure | AccStruct |
| Purchase matching | PurMatch |
| Commercial document | ComDoc |
| Purchase landed cost | PurLandCost |
| Stock recalculation | StkRecalc |
| Repository | Repo |
| Service | Svc |
| Workflow | Wf |
| Configuration | Cfg |
| Dependency | Deps |

These are file-path conventions, not instructions to rename public C# types, serialized keys, database objects or applied migrations. Existing paths are renamed only after dependency-map review and a successful build/test pass.

## Shortened infrastructure paths now in use

- `src/Infra/AccStructRepo.cs` — accounting structure persistence.
- `src/Infra/PurMatchRepo.cs` — purchase matching policy persistence.
- `src/Infra/ComDocRepo.cs` — commercial document persistence.
- `src/Infra/PurLandCostRepo.cs` — purchase landed-cost persistence.
- `src/Infra/StkRecalcSvc.cs` — stock cost recalculation.

The public C# type names inside these files remain unchanged to preserve source compatibility.

## Shortened application and domain paths

- `app/Views/SupQuoteCmpWin.cs` — supplier quotation comparison window
- `app/Views/SupQuoteEntryWin.cs` — supplier quotation entry window
- `src/Dom/Entities/PurReqWf.cs` — purchase requisition workflow entity
- `src/Dom/Interfaces/IReconRepo.cs` — reconciliation repository contract
- `app/BoolVisConv.cs` — Boolean-to-visibility WPF converter
- `src/Infra/JrnRepo.CashDay.cs` — journal repository cash-day query implementation

The public C# type names are intentionally unchanged; only the physical source paths are shortened.

## Recent path reductions

- `docs/window-field-persistence-audit.md` → `docs/WinFieldAudit.md` — shorter audit document path; generator and ShellContext reference updated together.
- `docs/PROCUREMENT_OPEN_SOURCE_REFERENCE.md` → `docs/ProcRef.md` — shorter procurement research reference.

Folder names are reviewed using the same rule: shorten only when the new token is unambiguous within its parent. Keep established project roots (`src/Dom`, `src/App`, `src/Infra`, `app`, `dba`, `sec`, `svc`, `tests`, `tools`) stable because they are architectural boundaries and referenced by build tooling.


## Applied path shortening

- `tools/migcheck.py` — migration checksum audit.
- `tools/errcheck.py` — error-reporting coverage audit.
- `tools/btncheck.py` — minimum window-button verification.
- `tools/engcheck.py` — English-only source verification.
- `tools/devfence.py` — development-mode license fence verification.

These physical path changes do not rename public C# types, runtime contracts, database objects, or applied migrations.

- `docs/IntlStd.md` — international standards and compliance commitment.

- `docs/WinFieldAudit.md` — window field and persistence audit; generated by `tools/audit_window_context.py`.
- `docs/ProcRef.md` — procurement open-source reference research.
- `docs/TaxRoadmap.md` — multi-country tax engine roadmap.
- `docs/TaxStatus.md` — tax engine implementation status.

## Shortened regression test paths

- `tests/Kern.Tests/MatPostTests.cs` — service material posting regression tests.
- `tests/Kern.Tests/MatCardTests.cs` — material-card round-trip regression tests.
- `tests/Kern.Tests/UnitPostTests.cs` — unit-equivalent posting regression tests.
- `tests/Kern.Tests/JrnRevTests.cs` — journal reversal guard regression tests.
- `tests/Kern.Tests/PurMatchTests.cs` — purchase matching service regression tests.

Only physical test file paths were shortened; test classes and test method names remain unchanged.


## Compact regression test paths (4–6 characters)

- `tests/Kern.Tests/BsCcyT.cs` — Base Currency regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/BtSerT.cs` — Batch Serial Engine regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/BdGdT.cs` — Budget Guard regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/ChBkT.cs` — Cheque Bank Rec Step8 regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/ChMfT.cs` — Cheque Mfg Service regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/CoaUnT.cs` — Coa Unification regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/CrmPlT.cs` — Crm Pipeline regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/DtExT.cs` — Data Exchange Step10 regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/DtSegT.cs` — Date Seg regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/DefSvT.cs` — Definition Service regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/EinvT.cs` — Einv Xml regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/ErpSvT.cs` — Erp Svc regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/ErrCtT.cs` — Error Catalog regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/GlPstT.cs` — Gl Posting regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/GrdNvT.cs` — Grid Cell Navigator regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/GrnAgT.cs` — Grni Payable Aging regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/HrPayT.cs` — Hr Payroll regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/InvPcT.cs` — Inv Post Correctness regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/JrnRvT.cs` — Jrn Rev regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/LndAlT.cs` — Landed Cost Allocator regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/LicT.cs` — Licensing regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/LogSvT.cs` — Log Serv regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/MntT.cs` — Maint regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/MfgBdT.cs` — Manufacturing Build regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/MstCdT.cs` — Master Card Service regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/MtPstT.cs` — Mat Post regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/MfgOpT.cs` — Mfg Ops regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/OpsSvT.cs` — Operations Service regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/OrdChT.cs` — Order Chain Step9 regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/OrdSvT.cs` — Order Service regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/PtyUnT.cs` — Party Unification regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/PgChT.cs` — Pg Choice regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/Ph3SvT.cs` — Phase3Service regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/Ph4ScT.cs` — Phase4Security regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/PosBdT.cs` — Pos Build regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/PstCmT.cs` — Posting Completeness regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/PrMtT.cs` — Pur Match regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/PurRqT.cs` — Pur Req regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/QltGtT.cs` — Quality Gate regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/RbcPmT.cs` — Rbac Permission regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/RtrMfT.cs` — Router Mfg Step11 regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/SalPsT.cs` — Sales Chain Posting regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/SalChT.cs` — Sales Chain regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/SchMgT.cs` — Schema Migrator regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/StiRtT.cs` — Stei Round Trip regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/TaxEgT.cs` — Tax Engine regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/TstAsm.cs` — Test Assembly.cs regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/UntPsT.cs` — Unit Post regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/Unt1.cs` — Unit Test1.cs regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/UsrPfT.cs` — Usr Pref regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/ValEnT.cs` — Valuation Engine regression tests; test types and methods are unchanged.
- `tests/Kern.Tests/WthTxT.cs` — Withholding Tax regression tests; test types and methods are unchanged.

- `tests/Kern.Tests/MtCdTt.cs` — material-card round-trip regression tests; compact six-character path.


## Compact developer-tool folders

- `tools/BankT/` — shortened from `tools/BankHarness/`; contained project and source names remain stable.
- `tools/BinT/` — shortened from `tools/BinHarness/`; contained project and source names remain stable.
- `tools/DateT/` — shortened from `tools/DateHarness/`; contained project and source names remain stable.
- `tools/EinvT/` — shortened from `tools/EinvHarness/`; contained project and source names remain stable.
- `tools/FinT/` — shortened from `tools/FinHarness/`; contained project and source names remain stable.
- `tools/FmtT/` — shortened from `tools/FmtHarness/`; contained project and source names remain stable.
- `tools/HrForm/` — shortened from `tools/HrFormulaHarness/`; contained project and source names remain stable.
- `tools/Info/` — shortened from `tools/InfoHarness/`; contained project and source names remain stable.
- `tools/LicT/` — shortened from `tools/LicHarness/`; contained project and source names remain stable.
- `tools/MfgOp/` — shortened from `tools/MfgOpsHarness/`; contained project and source names remain stable.
- `tools/NumT/` — shortened from `tools/NumHarness/`; contained project and source names remain stable.
- `tools/P2pT/` — shortened from `tools/P2pHarness/`; contained project and source names remain stable.
- `tools/PerfT/` — shortened from `tools/PerfHarness/`; contained project and source names remain stable.
- `tools/Period/` — shortened from `tools/PeriodHarness/`; contained project and source names remain stable.
- `tools/Perm/` — shortened from `tools/PermHarness/`; contained project and source names remain stable.
- `tools/PosT/` — shortened from `tools/PosHarness/`; contained project and source names remain stable.
- `tools/Recalc/` — shortened from `tools/RecalcHarness/`; contained project and source names remain stable.
- `tools/Reset/` — shortened from `tools/ResetHarness/`; contained project and source names remain stable.
- `tools/SalRpt/` — shortened from `tools/SalRptHarness/`; contained project and source names remain stable.
- `tools/ShFix/` — shortened from `tools/ShellFixHarness/`; contained project and source names remain stable.
- `tools/SqlMig/` — shortened from `tools/SqlMigrator/`; contained project and source names remain stable.
- `tools/StkRv/` — shortened from `tools/StkResvHarness/`; contained project and source names remain stable.
- `tools/TaxPrg/` — shortened from `tools/TaxProgHarness/`; contained project and source names remain stable.
- `tools/Tools/` — shortened from `tools/ToolsHarness/`; contained project and source names remain stable.
- `tools/W1Tst/` — shortened from `tools/W1Harness/`; contained project and source names remain stable.
- `tools/RepoG/` — shortened from `tools/RepoGraph/`; contained project and source names remain stable.


## Compact application window paths (4–6 characters)

- `app/Views/PurRcR.cs` — Purchase receipt-return window; the C# type and runtime behavior are unchanged.
- `app/Views/PurAtW.cs` — Purchase attachments window; the C# type and runtime behavior are unchanged.
- `app/Views/PurMtW.cs` — Purchase match-policy window; the C# type and runtime behavior are unchanged.
- `app/Views/PurRqW.cs` — Purchase requisition window; the C# type and runtime behavior are unchanged.
- `app/Views/PurLdW.cs` — Purchase landed-cost window; the C# type and runtime behavior are unchanged.
- `app/Views/BatSrW.cs` — Batch/serial picker window; the C# type and runtime behavior are unchanged.
- `app/Views/FinAnW.cs` — Financial analysis window; the C# type and runtime behavior are unchanged.
- `app/Views/CloAcW.cs` — Closing accounts window; the C# type and runtime behavior are unchanged.
- `app/Views/CrmAcW.cs` — CRM activities window; the C# type and runtime behavior are unchanged.
- `app/Views/CusRpW.cs` — Custom reports window; the C# type and runtime behavior are unchanged.
- `app/Views/DelDsW.cs` — Delivery desk window; the C# type and runtime behavior are unchanged.
- `app/Views/GrpMgW.cs` — Group manager window; the C# type and runtime behavior are unchanged.
- `app/Views/HrAtW.cs` — HR attendance window; the C# type and runtime behavior are unchanged.
- `app/Views/InsW.cs` — Installments window; the C# type and runtime behavior are unchanged.
- `app/Views/PtyMgW.cs` — Party manager window; the C# type and runtime behavior are unchanged.
- `app/Views/SalDlW.cs` — Sales delivery window; the C# type and runtime behavior are unchanged.
- `app/Views/SupQtW.cs` — Supplier quotation entry window; the C# type and runtime behavior are unchanged.
- `app/Views/ComIvW.cs` — Compress invoices window; the C# type and runtime behavior are unchanged.


## Compact service, repository and domain paths (4–6 characters)

- `app/GrdTbB.cs` — Shared data-grid table behavior; public type names and contracts remain unchanged.
- `app/Services/BatSrC.cs` — Batch/serial capture service; public type names and contracts remain unchanged.
- `app/Services/CshDrS.cs` — Cash drawer service; public type names and contracts remain unchanged.
- `app/Services/DtExG.cs` — Data exchange guard; public type names and contracts remain unchanged.
- `app/Services/ClsRepo.cs` — Product class repository adapter; public type names and contracts remain unchanged.
- `app/Services/RbRpR.cs` — Ribbon report router; public type names and contracts remain unchanged.
- `app/Services/TxRpS.cs` — Tax reporting service; public type names and contracts remain unchanged.
- `app/Services/WinAct.cs` — Window activation helper; public type names and contracts remain unchanged.
- `src/Infra/RecRp.cs` — Reconciliation repository; public type names and contracts remain unchanged.
- `src/Infra/OrdDcR.cs` — Order document repository; public type names and contracts remain unchanged.
- `src/Infra/MigBdR.cs` — Migration bundle reader; public type names and contracts remain unchanged.
- `src/Infra/DefRp.cs` — Definition repository; public type names and contracts remain unchanged.
- `src/Infra/MstCdR.cs` — Master-card repository; public type names and contracts remain unchanged.
- `src/Infra/OpsRp.cs` — Operations repository; public type names and contracts remain unchanged.
- `src/Infra/StkVlE.cs` — Stock valuation engine; public type names and contracts remain unchanged.
- `src/App/Services/RecSv.cs` — Reconciliation application service; public type names and contracts remain unchanged.
- `src/Dom/Interfaces/IMstR.cs` — Master-card repository interface; public type names and contracts remain unchanged.
- `src/Dom/Interfaces/IOpsR.cs` — Operations repository interface; public type names and contracts remain unchanged.
- `svc/OutMWr.cs` — Outbound message worker; public type names and contracts remain unchanged.


## Compact source folders (4–6 characters)

- `src/Dom/Entty/` — shortened from `src/Dom/Entities/`; namespaces, project references and public type names are unchanged.
- `src/Dom/Intfc/` — shortened from `src/Dom/Interfaces/`; namespaces, project references and public type names are unchanged.
- `src/Dom/Acctg/` — shortened from `src/Dom/Accounting/`; namespaces, project references and public type names are unchanged.
- `app/VwMdl/` — shortened from `app/ViewModels/`; namespaces, project references and public type names are unchanged.
- `app/Rptng/` — shortened from `app/Reporting/`; namespaces, project references and public type names are unchanged.
- `app/LocRes/` — shortened from `app/Localization/`; namespaces, project references and public type names are unchanged.

- `app/SvcApp/` — shortened from `app/Services/`; C# namespaces and service registrations are unchanged.
- `src/App/SvcApp/` — shortened from `src/App/Services/`; C# namespaces and service registrations are unchanged.


## Compact service, domain and infrastructure files (4–6 characters)

- `app/SvcApp/ActCor.cs` — Activation core; declarations, public names and behavior are unchanged.
- `app/SvcApp/DsgFlS.cs` — Design-file service; declarations, public names and behavior are unchanged.
- `app/SvcApp/PtyLgS.cs` — Party ledger service; declarations, public names and behavior are unchanged.
- `app/SvcApp/RcyBnS.cs` — Recycle-bin service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/BudSv.cs` — Budget application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/ChqSv.cs` — Cheque application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/CtrSv.cs` — Contract application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/DefSv.cs` — Definition application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/JrnSv.cs` — Journal application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/MstCdS.cs` — Master-card application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/MfgOpS.cs` — Manufacturing operations service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/MfgOdS.cs` — Manufacturing order service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/OpsSv.cs` — Operations application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/PlnSv.cs` — Planning application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/PrjSv.cs` — Project application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/QltSv.cs` — Quality application service; declarations, public names and behavior are unchanged.
- `src/App/SvcApp/SalChS.cs` — Sales-chain application service; declarations, public names and behavior are unchanged.
- `src/Dom/Entty/ComDoc.cs` — Commercial document domain models; declarations, public names and behavior are unchanged.
- `src/Dom/Entty/NavMod.cs` — Navigation domain models; declarations, public names and behavior are unchanged.
- `src/Dom/Entty/PurLdC.cs` — Purchase landed-cost domain model; declarations, public names and behavior are unchanged.
- `src/Dom/Entty/PurMtP.cs` — Purchase match-policy domain model; declarations, public names and behavior are unchanged.
- `src/Dom/Entty/Recon.cs` — Reconciliation domain models; declarations, public names and behavior are unchanged.
- `src/Infra/AstRp.cs` — Asset repository; declarations, public names and behavior are unchanged.
- `src/Infra/BomRp.cs` — Bill-of-materials repository; declarations, public names and behavior are unchanged.
- `src/Infra/BudRp.cs` — Budget repository; declarations, public names and behavior are unchanged.
- `src/Infra/ChqRp.cs` — Cheque repository; declarations, public names and behavior are unchanged.
- `src/Infra/ComRp.cs` — Commercial repository; declarations, public names and behavior are unchanged.
- `src/Infra/CtrRp.cs` — Contract repository; declarations, public names and behavior are unchanged.
- `src/Infra/CrmRp.cs` — CRM repository; declarations, public names and behavior are unchanged.
- `src/Infra/DbHlth.cs` — Database health checks; declarations, public names and behavior are unchanged.
- `src/Infra/JrnRp.cs` — Journal repository; declarations, public names and behavior are unchanged.
- `src/Infra/JrnCsD.cs` — Journal cash-day partial implementation; declarations, public names and behavior are unchanged.
- `src/Infra/LdCAl.cs` — Landed-cost allocator; declarations, public names and behavior are unchanged.
- `src/Infra/MfgOpR.cs` — Manufacturing operations repository; declarations, public names and behavior are unchanged.
- `src/Infra/MfgOdR.cs` — Manufacturing order repository; declarations, public names and behavior are unchanged.
- `src/Infra/PtyCrG.cs` — Party credit guard; declarations, public names and behavior are unchanged.
- `src/Infra/PlnRp.cs` — Planning repository; declarations, public names and behavior are unchanged.
- `src/Infra/PosRp.cs` — Point-of-sale repository; declarations, public names and behavior are unchanged.
- `src/Infra/PrjRp.cs` — Project repository; declarations, public names and behavior are unchanged.
- `src/Infra/PurLcR.cs` — Purchase landed-cost repository; declarations, public names and behavior are unchanged.
- `src/Infra/QltRp.cs` — Quality repository; declarations, public names and behavior are unchanged.
- `src/Infra/RcrRp.cs` — Recurring transaction repository; declarations, public names and behavior are unchanged.
- `src/Infra/SeqAl.cs` — Sequence allocator; declarations, public names and behavior are unchanged.
- `src/Infra/UntEq.cs` — Unit-equivalence engine; declarations, public names and behavior are unchanged.
- `src/Infra/ValMt.cs` — Valuation calculations; declarations, public names and behavior are unchanged.
- `app/Views/ActLgW.cs` — Activity log window; declarations, public names and behavior are unchanged.
- `app/Views/ChgPwW.cs` — Change-password window; declarations, public names and behavior are unchanged.
- `app/Views/PurRtW.cs` — Purchase return window; declarations, public names and behavior are unchanged.


## Additional compact UI, service and test paths (4–6 characters)

- `app/GrdNav.cs` — Grid cell navigation helper; class/type names and behavior remain unchanged.
- `app/Rptng/RptDVM.cs` — Report designer view model; class/type names and behavior remain unchanged.
- `app/VwMdl/RbnVM.cs` — Ribbon tab view model; class/type names and behavior remain unchanged.
- `app/SvcApp/DtExS.cs` — Data export service; class/type names and behavior remain unchanged.
- `src/Dom/Intfc/ICrmR.cs` — CRM repository interface; class/type names and behavior remain unchanged.
- `src/Dom/Intfc/IHrR.cs` — HR repository interface; class/type names and behavior remain unchanged.
- `src/Infra/AccStR.cs` — Accounting structure repository; class/type names and behavior remain unchanged.
- `svc/WebSig.cs` — Webhook signature verifier; class/type names and behavior remain unchanged.
- `app/Views/CalcW.cs` — Calculator window; class/type names and behavior remain unchanged.
- `app/Views/CrmCpW.cs` — CRM campaign window; class/type names and behavior remain unchanged.
- `app/Views/CrmPlW.cs` — CRM pipeline window; class/type names and behavior remain unchanged.
- `app/Views/DefMgW.cs` — Definition manager window; class/type names and behavior remain unchanged.
- `app/Views/HrEmW.cs` — HR employee window; class/type names and behavior remain unchanged.
- `app/Views/HrStW.cs` — HR structure window; class/type names and behavior remain unchanged.
- `app/Views/OrdTrW.cs` — Order tracking window; class/type names and behavior remain unchanged.
- `app/Views/PtySrW.cs` — Party search window; class/type names and behavior remain unchanged.
- `app/Views/PerClW.cs` — Period closing window; class/type names and behavior remain unchanged.
- `app/Views/PosCoW.cs` — POS checkout window; class/type names and behavior remain unchanged.
- `app/Views/PosSeW.cs` — POS session window; class/type names and behavior remain unchanged.
- `app/Views/QcTmW.cs` — Quality-control template window; class/type names and behavior remain unchanged.
- `app/Views/SalRtW.cs` — Sales return window; class/type names and behavior remain unchanged.
- `app/Views/SupCmW.cs` — Supplier quotation comparison window; class/type names and behavior remain unchanged.
- `app/Views/UnlW.cs` — Unlicensed-mode window; class/type names and behavior remain unchanged.
- `tools/FmtT/BarCdT.cs` — Barcode regression checks; class/type names and behavior remain unchanged.
- `tools/FmtT/PrtCsT.cs` — Print consumer regression checks; class/type names and behavior remain unchanged.
- `tools/FmtT/PrtStT.cs` — Print settings regression checks; class/type names and behavior remain unchanged.


## Compact developer license tool paths

- `dev/LicCr/` — shortened from `dev/LicenseCreator/`.
- `dev/LicCr/LicCr.csproj` — project file; assembly and namespace remain `LicenseCreator`.
- `dev/LicCr/CrApp.xaml` and `CrApp.xaml.cs` — paired application definition.
- `dev/LicCr/MainW.xaml` and `MainW.xaml.cs` — paired main window files.
- The project now links `app/SvcApp/ActCor.cs`; no runtime type or license contract was renamed.


## Compact WPF view pairs and report engine

- `app/Views/AccCdP.xaml` and `app/Views/AccCdP.xaml.cs` — shortened from the matching `app/Views/AccCardPanel.xaml` pair; XAML class identities remain unchanged.
- `app/Views/ColChW.xaml` and `app/Views/ColChW.xaml.cs` — shortened from the matching `app/Views/ColChsWin.xaml` pair; XAML class identities remain unchanged.
- `app/Views/MtDrW.xaml` and `app/Views/MtDrW.xaml.cs` — shortened from the matching `app/Views/MatDirWin.xaml` pair; XAML class identities remain unchanged.
- `app/Views/MtGrW.xaml` and `app/Views/MtGrW.xaml.cs` — shortened from the matching `app/Views/MatGroupWin.xaml` pair; XAML class identities remain unchanged.
- `app/Views/ModWsp.xaml` and `app/Views/ModWsp.xaml.cs` — shortened from the matching `app/Views/ModuleWorkspaceView.xaml` pair; XAML class identities remain unchanged.
- `app/Views/RptGrV.xaml` and `app/Views/RptGrV.xaml.cs` — shortened from the matching `app/Views/ReportGridVw.xaml` pair; XAML class identities remain unchanged.
- `app/Views/RstCoW.xaml` and `app/Views/RstCoW.xaml.cs` — shortened from the matching `app/Views/RestoreCoWin.xaml` pair; XAML class identities remain unchanged.
- `app/Rptng/FrmEng.cs` — report formula engine; type names remain unchanged.
