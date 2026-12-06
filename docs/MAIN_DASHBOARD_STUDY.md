# Main dashboard redesign

## Layout contract

The main shell's landing content is a deliberately quiet workspace: the old customer/product/approval summary cards are removed. The landing dashboard uses three physical zones in a 25:50:25 ratio:

- A left quarter with a live local digital clock, a compact daily learning panel and ten user-selectable knowledge categories.
- An empty center half reserved for a future company logo.
- A right quarter with exactly eight one-line report slots. Each slot is independently selectable, persists by company and user through `WinPref`, and opens the selected report through the same central report navigation service used by the ribbon.

The dashboard follows the main shell's active theme and language. The information zone remains physically on the left and the report rail physically on the right in every locale; text and controls inside each zone follow the active RTL/LTR direction. The clock uses three split-flap-style tiles with a subtle vertical transition. It does not change the ribbon, quick-access bar, status bar, internal-window dock, or navigation host.

## Daily insight policy

The dashboard displays up to three educational cards per day from the categories enabled by the user: finance, markets, standards, Excel, reports, analysis, cost, inventory, audit and ShouTech program guidance. The selected categories rotate deterministically through a seven-day content cycle. If all categories are disabled, the cards are hidden.

The market material is explicitly educational and does not claim to show live exchange prices or investment signals. No fabricated quotes, indices, exchange rates, or performance figures are displayed. Online educational/news retrieval is not yet wired to the dashboard; the bundled Help library remains the offline source until a verified provider adapter and cache are implemented.

## Personalization and isolation

Report slot selections are stored with the existing preference store under the active company/user scope. No report data or credentials are written to preferences. Unknown or retired report keys fall back to the slot's safe default. The three dashboard zones are captured at the initial maximized content size and hosted in a fixed-size canvas. The surrounding viewport clips the canvas while the shell is restored or resized, rather than reflowing the three zones. The canvas offset follows a detected left/top-edge resize and resets when the window changes state, so maximizing reveals the original full canvas again. The canvas itself is intentionally anchored to physical left-to-right coordinates so the three columns never swap places in Arabic; text and interactive controls inside the side panels still inherit the active language direction. This single physical alignment pin is explicitly classified in the RTL audit. The report rail is fixed to eight slots and occupies one quarter of the captured canvas width.

## Benchmark comparison

- Microsoft Dynamics 365 and Microsoft 365 desktop patterns: clear landing workspace, consistent command navigation, compact information cards, keyboard-friendly native controls, and user-level personalization. ShouTech retains WPF-native controls and the existing ribbon rather than introducing a second navigation system.
- Phenix ERP v10: clock and information panel are retained as useful shell affordances; the report rail provides direct access without copying its older visual language.
- Al-Ameen ERP v10: direct access to frequent reports is preserved, while each shortcut is user-configurable.
- ERPNext and Odoo: the dashboard favors compact, actionable shortcuts and clear cards over a crowded home page. Report execution remains in the existing report windows and shared query layer.

## Validation targets

- Exactly eight report selectors and eight open actions.
- Daily cards show up to three facts from the user's enabled categories.
- Report selections persist per company and user.
- All four supported language catalogs provide the dashboard labels and all seven fact rotations.
- Arabic RTL and English/French/Turkish LTR inherit the shell direction.
- Physical left/center/right zones remain stable in RTL and LTR; only text and control direction changes.
- The fixed canvas is clipped by the viewport during restore/resize and is fully revealed when maximized.
- Clock digits animate with a short eased vertical transition and use shared theme resources.
- The existing ribbon routes and report navigation remain unchanged.
