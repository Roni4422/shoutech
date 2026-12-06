# Main dashboard redesign

## Layout contract

The main shell's landing content is a deliberately quiet workspace: the old customer/product/approval summary cards are removed. The landing dashboard has three fixed physical zones in a 25:50:25 ratio:

- A one-quarter left information zone with a live local digital clock and three vertically stacked daily insight cards.
- A one-quarter right report rail with exactly eight one-line report slots. Each slot is independently selectable, persists by company and user through `WinPref`, and opens the selected report through the same central report navigation service used by the ribbon.

The dashboard follows the main shell's active theme and language. The information zone remains physically on the left and the report rail physically on the right in every locale. The central 50% is deliberately empty and named as a future logo area; no logo is rendered until the product owner supplies one. Text and controls inside the side zones follow the active RTL/LTR direction. The clock uses three split-flap-style tiles with a subtle vertical transition. It does not change the ribbon, quick-access bar, status bar, internal-window dock, or navigation host.

## Daily insight policy

The three cards are deterministic for the calendar day and rotate through a seven-day educational cycle:

1. One finance/accounting concept.
2. One capital-markets or international-accounting-standard concept.
3. One ShouTech feature or operating rule.

The market card is explicitly educational and does not claim to show live exchange prices or investment signals. No fabricated quotes, indices, exchange rates, or performance figures are displayed. A live market feed requires a separately selected, licensed data provider and is intentionally not simulated.

## Personalization and isolation

Report slot selections are stored with the existing preference store under the active company/user scope. No report data or credentials are written to preferences. Unknown or retired report keys fall back to the slot's safe default. The report rail is fixed to eight slots and occupies one quarter of the main content width. The left insight rail also occupies one quarter; the central half remains empty for future branding.

## Benchmark comparison

- Microsoft Dynamics 365 and Microsoft 365 desktop patterns: clear landing workspace, consistent command navigation, compact information cards, keyboard-friendly native controls, and user-level personalization. ShouTech retains WPF-native controls and the existing ribbon rather than introducing a second navigation system.
- Phenix ERP v10: clock and information panel are retained as useful shell affordances; the report rail provides direct access without copying its older visual language.
- Al-Ameen ERP v10: direct access to frequent reports is preserved, while each shortcut is user-configurable.
- ERPNext and Odoo: the dashboard favors compact, actionable shortcuts and clear cards over a crowded home page. Report execution remains in the existing report windows and shared query layer.

## Validation targets

- Exactly eight report selectors and eight open actions.
- Daily cards always contain two financial/market facts and one ShouTech fact.
- Report selections persist per company and user.
- All four supported language catalogs provide the dashboard labels and all seven fact rotations.
- Arabic RTL and English/French/Turkish LTR inherit the shell direction.
- Physical left/right dashboard zones remain stable while each zone's content mirrors for RTL/LTR.
- Clock digits animate with a short eased vertical transition and use shared theme resources.
- The existing ribbon routes and report navigation remain unchanged.
