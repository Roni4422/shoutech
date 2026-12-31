# Main dashboard redesign

## Layout contract

Owner corrections 2026-12-08/10 (Windows photos) supersede the earlier
centered/three-zone layout: the main shell landing content is a quiet
workspace. Only the split-flap flip clock sits opposite the language
direction (physical left in Arabic, physical right in LTR languages),
with no caption above it, no date below it and no bordered section
around it. Daily information does not move with the clock; it keeps
its original language-direction side (physical right in Arabic,
physical left in LTR) as plain text on the window background — no
fields, cards or boxes. The former report rail was deleted entirely
by the owner; there is no fixed canvas, so the layout follows window
size. Text inside the daily-information block follows the active
RTL/LTR direction.

Owner correction 2026-12-31 (video): the clock must not jump when a
ribbon menu opens or hides. Microsoft's minimized-ribbon pattern puts
tab contents in a drop-down overlay (`Ribbon.IsMinimized` /
`IsDropDownOpen`, Microsoft Learn), so the drop-down itself never
reflows content; the jump came from ShouTech shifting the clock down
on open and back on close. The clock now sits permanently a little
below the expanded ribbon (fixed clearance in `DashVw`, raised only
if a taller menu is measured, never lowered on close), so the opened
menu never covers it and its position is independent of ribbon
visibility in all four languages, on resize/maximize, with the
engraved line under the ribbon unchanged.

Owner photo 2026-12-31 proved the ribbon drop-down floating above
another program (Phenix): a WPF Popup is its own top-level window and,
opened programmatically, has no mouse capture to auto-close on app
switch. No Topmost is set anywhere in the shell. The drop-down now
closes synchronously on command click (WindowActivator also closes it
before any window shows), on Esc, on minimize, and on main-window
deactivation when switching programs, keeping normal Windows z-order.
All other shell popups were audited: none uses StaysOpen=true.

Each of the six digits is built from two clipped halves of one
full-height glyph, hinged at the middle (the modern split-flap
pattern, adapted as ShouTech's own WPF construction). On a change
the upper flap carrying the old digit folds down to the hinge with
shading, then the lower flap carrying the new digit drops into
place; only digits that actually changed flip.

## Daily insight policy

The dashboard displays up to three educational items per day as plain text from the classes enabled by the user: finance, markets, standards, Excel, reports, analysis, cost, inventory, audit and ShouTech program guidance. The selected classes rotate deterministically through a seven-day content cycle. If all classes are disabled, the cards are hidden.

The market item is explicitly educational and does not claim to show live exchange prices or investment signals. No fabricated quotes, indices, exchange rates, or performance figures are displayed. Online educational/news retrieval is not yet wired to the dashboard; the bundled Help library remains the offline source until a verified provider adapter and cache are implemented.

## Personalization and isolation

Report slot selections are stored with the existing preference store under the active company/user scope. No report data or credentials are written to preferences. Unknown or retired report keys fall back to the slot's safe default. The three dashboard zones are captured at the initial maximized content size and hosted in a fixed-size canvas. The surrounding viewport clips the canvas while the shell is restored or resized, rather than reflowing the three zones. The canvas offset follows a detected left/top-edge resize and resets when the window changes state, so maximizing reveals the original full canvas again. The canvas itself is intentionally anchored to physical left-to-right coordinates so the three columns never swap places in Arabic; text and interactive controls inside the side panels still inherit the active language direction. This single physical alignment pin is explicitly classified in the RTL audit. The report rail is fixed to eight slots and occupies one quarter of the captured canvas width.

## Benchmark comparison

- Microsoft Dynamics 365 and Microsoft 365 desktop patterns: clear landing workspace, consistent command navigation, compact information cards, keyboard-friendly native controls, and user-level personalization. ShouTech retains WPF-native controls and the existing ribbon rather than introducing a second navigation system.
- Phenix ERP v10: clock and information are retained as quiet shell affordances without copying its older visual language.
- Al-Ameen ERP v10 / Sahli Soft: calm main window with the clock as a quiet affordance; ShouTech keeps it borderless on the left.
- ERPNext and Odoo: the dashboard favors compact, actionable shortcuts and clear cards over a crowded home page. Report execution remains in the existing report windows and shared query layer.

## Validation targets

- Daily text shows up to three facts from the user's enabled classes on the language-direction side, without cards or boxes.
- Report selections persist per company and user.
- All four supported language catalogs provide the dashboard labels and all seven fact rotations.
- Arabic RTL and English/French/Turkish LTR inherit the shell direction.
- Only the clock is opposite the language direction; daily information stays on the language-direction side and its text follows the language.
- No caption above the clock, no date below it, no bordered clock section.
- Each digit is two clipped halves; the flip is a clear two-stage fold/drop using shared theme resources.
- The existing ribbon routes and report navigation remain unchanged.
