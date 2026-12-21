# Window Consolidation Architecture

## Goal

Reduce duplicated window implementation without changing business meaning, persisted data, permissions, audit behavior, keyboard workflows, or navigation entry points. A visual similarity is not sufficient reason to merge two entities or workflows.

## Canonical window families

| Family | Shared shell | Domain-specific behavior that remains separate |
|---|---|---|
| Master data cards | Record navigation, action bar, field layout, validation presentation, permission and audit hooks | Bank, currency, sales representative, cost center, customer/supplier fields and services |
| Transaction documents | Header/line editor, totals, tax/discount calculation presentation, attachments, print/preview and lifecycle actions | Invoice, quotation, order, purchase and manufacturing document lifecycle rules |
| Reports | Report workspace, filters host, grid, export/print, audit snapshot and drill-through infrastructure | Each report's own columns, filters, grouping, calculations, row menu and source navigation |
| Lookup/search | Search field, async paging, keyboard selection, loading/error/empty states | Entity-specific search columns and selection contracts |
| Definitions and groups | Reusable list/editor layout, CRUD commands and permissions | Definition set keys, party groups, sales-rep groups and temporary material offer groups remain distinct concepts |

## Existing consolidation to preserve

- CstCard is already the customer/supplier card over the shared party model. Do not create separate customer and supplier persistence engines.
- DefManagerWin is already driven by definition-set metadata and DefinitionService. Extend its definitions rather than adding one window per small definition set.
- GroupManagerWin already handles party and sales-representative groups by GroupKind. Keep those types explicit.
- DocSearchWin already switches between invoices, quotations and orders. Preserve mode-specific actions and open the selected source document.
- ItemsGroupWin is not the same concept as party/sales-representative groups. It represents temporary material collections for offers, gifts and discounts and must retain its own domain service.
- RptBase is the report foundation. Do not flatten report-specific behavior into a generic set of filters or context-menu actions.

## Central window inheritance contract

All WPF windows in the desktop application use one of the central roots:

- `BaseWin : ShellWin` — normal secondary work windows; owns the shared work-window chrome, commands, localization hooks, and per-company/user geometry behavior.
- `ShellWin : Window` — startup and transient secondary windows that need the live shell context but must not inherit work-window commands or geometry persistence.
- `ShellRibbonWin : RibbonWindow` — the main `MWin` shell; preserves the WPF Ribbon base type while applying the same shell context before the main window builds its content.

The splash, company picker, login, language picker, setup wizard, unlicensed gate, and vendor PostgreSQL activation windows derive from `ShellWin`. `MWin` derives from `ShellRibbonWin`. The About window remains a `BaseWin` window with geometry persistence explicitly disabled.

Windows CI runs `tools/audit_window_context.py` and fails if an application window directly inherits `Window` or `RibbonWindow` outside the two central root classes, if `BaseWin` stops inheriting `ShellWin`, or if the existing language/direction guards regress. This is a structural guard; it does not replace runtime tests for centering, company switching, RTL/LTR, theme changes, or window geometry.

## First implementation slice

The master-card family uses one BaseWin.CreateStandardActionBar implementation for CstCard, BnkCard, CurCard, RepCard and CcCard. DefManagerWin and GroupManagerWin now use the same helper as well.

The helper owns the common RTL-aware action-bar layout and border/padding behavior. Each window still owns its buttons, labels, event handlers, permission checks, validation, service calls and business actions. This is deliberate: only the genuinely common presentation was extracted. The definition manager continues to use DefSet metadata and DefinitionService; the group manager continues to distinguish party groups from sales-representative groups.

## Lookup and search inventory

- `LookupSuggest<T>` is already the reusable field-level suggestion/commit engine. Keep it as the canonical inline lookup behavior rather than introducing a second autocomplete implementation.
- `ContextualSearchAutoWire` already connects eligible fields and editable grid cells to typed contextual search providers. Preserve its typed resolution and keyboard ownership rules.
- `PickWin` is a generic in-memory result picker; it is not a replacement for database-backed, entity-specific search windows.
- `DocSearchWin` is a mode-aware document search workspace for invoices, quotations and orders, with lifecycle actions that must remain mode-gated.
- `PosInvoiceLookupWin` has POS-specific paging and cursor behavior. It must remain a specialized search surface while reusing shared grid/search primitives where safe.

Do not merge these into one giant lookup window. Consolidate the shared host behavior and retain typed result contracts, paging strategies, and domain-specific actions.

## Next migration slices

1. Master-card frame: move common record navigation, load/new/save/delete command state, busy/error presentation and audit hooks into a reusable composition component. Do not force all card fields into a dynamic schema before their validation and persistence contracts are mapped.
2. Definition/group workspace: share the list/editor visual shell, while keeping separate definition keys, group kinds, repositories and permissions. Explicitly exclude ItemsGroupWin from party group persistence.
3. Lookup center: consolidate repeated lookup dialogs behind a shared asynchronous, paged, keyboard-accessible host with typed selection contracts.
4. Document editor: extract header/line grid, totals presentation and common commands from document windows. Keep posting, reversal, conversion, stock, tax and accounting rules in their existing domain workflows.
5. Report center: route report definitions through RptBase and preserve report-specific filter schemas, columns, calculations, right-click menus, row lineage, permissions and immutable audit/export snapshots.

## Compatibility and safety rules

- Keep existing ribbon/menu/navigation entry points working while a family is migrated.
- Keep SQLite and PostgreSQL behavior equivalent.
- Do not change database schema or migration history as part of a UI-only consolidation.
- Keep all source code and comments in English; use the existing localization resources for UI strings.
- Every window must continue to inherit the active company, database provider, theme, language, direction and permissions through ShellContext/BaseWin.
- Preserve material_id for material identity and cls_id only for class identity.
- Do not remove legacy windows or wrappers until references, reflection/resource loading, permissions and actual open routes are verified.
- Test each completed family with empty data, seeded data, unavailable service/database, permission denial, company switching, and both RTL/LTR layouts.

## Competitive design checks

- Microsoft Dynamics 365: use list-page and details-master patterns for master data, and details-transaction patterns for header/line documents.
- Odoo: use one action with mode-specific views where the same model supports list/form/graph/pivot/calendar modes.
- ERPNext/Frappe: keep DocType metadata and list/form behavior reusable without erasing model-specific validation and permissions.
- Al Ameen ERP 10: retain unified party-card behavior and task-specific tabs/actions.
- Phenix ERP 10: validate compact, aligned forms and fast operational workflows; do not infer undocumented internal architecture.

## Verification status

The first implementation slice is a source-level refactor only. A Windows-targeted build and UI regression run are required before treating the slice as verified. No claim is made here that all windows have been merged or that every route has passed end-to-end testing.