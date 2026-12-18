# Microsoft interface phase — 2026-12-09

Owner directive: compare ShouTech interfaces with various Microsoft
programs, choose the best pattern for each area, then develop the
development branch (`reduce-latest`) from what was chosen. Comparison
source: `microsoft-interface-comparison-2026-12-09.md` (goal files).
Each part below was reviewed against the comparison before building.
Patterns are adapted as original ShouTech design; nothing is copied.

## Part 1 — Command discovery (Business Central Tell Me / Finance Favorites+Recent / Office search)

Before: Ctrl+K palette listed enabled ribbon buttons by current-language
title only, unclassified, no favorites/recent.
Now: Tell Me search over every enabled ribbon command by title in all
four languages plus tab/group, classified Commands / Reports /
Settings / Help, Help and Customize Quick Access included, favorites
(Ctrl+D or bottom button) and recent commands persisted per company +
user through WinPref, favorites/recent first on empty query, prefix
matches first on typed query. Disabled permission/license-gated
commands never appear.

## Part 2 — Field and table search (Excel Find/Filter; owner priority)

Before: Ctrl+F on a grid filtered visible bound columns; no column
choice, no find-next/previous, no highlight, no persistence, and
Ctrl+F did nothing outside a grid.
Now, centrally for every schedule/grid in every BaseWin window:
- Ctrl+F opens the focused/first schedule search, or focuses the
  window search field when there is no schedule.
- Partial/contains, multi-token, Arabic-variant and accent tolerant
  matching (shared LookupSearch) over code/barcode/name and all
  visible bound columns, dictionary/report rows included.
- Optional single-column search; filter-rows or find-only mode;
  Enter/F3 next, Shift+Enter/Shift+F3 previous, Previous/Next
  buttons, match position count, matching-cell highlight.
- Column choice and filter mode persist per company + user + window
  + grid through WinPref. RTL/LTR follows the live language.

## Part 3 — Settings search (Windows Settings / Visual Studio)

Options window gains a search field above the rail: sections match by
section title or any field/check label in any of the four languages,
non-matching rail sections hide, first match opens, no-match is
reported in the status bar.

## Part 4 — Accessibility and region navigation (Windows / Visual Studio / Excel / Outlook)

Central BaseWin automation naming now covers input/action controls
(text, combo, date, list, tree, grid, tab, slider, password) using
localization key, content/header, nearby form label, then tooltip;
tooltip also becomes HelpText when distinct. Explicit names are
preserved and generated names refresh on language change. F6 /
Shift+F6 cycles the window's major regions (Outlook pattern); Tab
order inside a region is unchanged.

## Part 5 — Right-mouse context menu, all windows (Phenix 10)

Phenix evidence reviewed first: Info Window floating from toolbar/POS,
right-click header -> Properties -> Advanced properties checklist
(inventory 5.2); Al-Ameen grid/field context actions used only as
secondary evidence where Phenix detail is unverified. Per window type:
schedule/grid Information on top + Search + standard schedule actions;
field Information + Cut/Copy/Paste/Select All/Clear; combo/list copy;
window Information/Search/Options/Help; main/startup/setup/vendor
Information/field editing/Help centrally. Own menus preserved, no dead
items, permissions and enabled states real, RTL/LTR follows window,
ContextMenu key/Shift+F10 same path.

## Pillars and honest gaps

UI: central Win11/blue-gray/compact tokens, bottom buttons in the
search dialog, native title bar, RTL mirroring. DB: no migration —
per-user UI state lives in the existing WinPref store (company/user
scoped); no company data is written. Linking: live company/user/
language/permissions at open. Posting: n/a (discovery/search only).
Persistence: favorites, recent, grid column+mode. Reports: report
commands are discoverable through Tell Me; report data unchanged.
Help: original guide updated (Reports and search; Keyboard section).

Not built in this phase, still gaps: Role Center home (owner removed
dashboard fields/open buttons 2026-12-08, so favorites/recent live in
Tell Me instead), Dark/Use-system/Contrast themes, pivot/charts and
report scheduling/sending, central dialog/message centre, Narrator
and Windows visual proof. Build/audit/CI evidence is recorded in the
commit and synchronization report; Windows download, rebuild and
visual check remain owed.
