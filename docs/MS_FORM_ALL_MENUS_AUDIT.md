# Microsoft form + all-menus central audit (2026-12-16)

Base: `4180ffc1` (reduce-latest line). Scope: central files only
(`BaseWin`, `RptBase`, `GridSearchBehavior`, `DlgSvc`, `VisuId.xaml`),
so every menu family inherits the fixes; menu-slice branches own
window-specific repairs. Preserved: RTL/4 languages, blue-gray
accent, 22px fields, bottom buttons, 50% first-open cap, MWin clock.

## Comparison (before -> after)

| Area | Microsoft / benchmark pattern | ShouTech before | After |
|---|---|---|---|
| Close/basic bottom bar | Win11 dialogs/windows: visible Close/Cancel in bottom command area, Esc cancels modal, caption X never the only exit | 97 RptBase reports + BarWin/BcdDesWin/JrnWin had **no Close button**; report buttons carried no action key, so primary/button-minimum conventions skipped them | `RptBase` gains localized Close (IsCancel) + Tag action keys; `BaseWin.EnsureBottomCloseButton` injects a bottom Close into any window lacking Close/Cancel (bottom-most action panel, else a wrapped bottom bar) |
| Search Enter | Excel Find / Business Central list search: Enter in search field searches, match selected + colored | Report material filter: Enter did nothing (side "..." button only); choosing a material did not move to its row | Material filter Enter opens the picker (same as "..."); pick refreshes, selects, scrolls to and colors the matching row; Enter in any other report filter runs the report; `GridSearchBehavior.SearchAndSelect` is the reusable Enter contract for window search boxes |
| Row color | Selected row stays visibly colored when focus is in the search box | Cell style killed focus visual (`FocusVisualStyle={x:Null}`); inactive selection lost its color | Explicit matched-row paint (`TableSelectedBrush`) in grid search; row style's unconditional selected paint verified (cell stays transparent); cells use the Win11 focus ring |
| Keyboard | Focus starts on first input; Ctrl+W closes window; F6 regions, Ctrl+F search, F1/F9 (already present) | Focus nowhere on open for many windows; no Ctrl+W | Central initial focus on first input (only if unclaimed; window's own Loaded focus still wins); Ctrl+W closes through `OnClosing` dirty-confirm |
| Accessibility | UIA name on every actionable control; dialogs announce | CheckBox/RadioButton/ToggleButton/ListView got no generated UIA name; dialog glyph announced, message not a live region, dialog ignored owner FlowDirection | Toggle family + ListView covered; `DlgSvc` mirrors owner direction, glyph hidden from UIA, message is an assertive live region, window/buttons named |
| Fluent form | Win11 Fluent/Mica, rounded, Segoe, compact 22px (already central via VisuId/Win11Chrome) | Already in place | Unchanged (verified, not rebuilt) |

## Evidence

- Window census (scripted): 245 window-ish classes — 133 BaseWin,
  97 RptBase (BaseWin-derived), 8 raw Window (startup shell:
  ComWin/Lang/LogWin/SplWin/StpWiz/Unlicensed/VendorPg + BaseWin
  itself), 1 RibbonWindow (MWin), rest UserControls.
- No-Close census before fix: all RptBase files (CloAcW 20,
  MatMoveWin 21, SupAgingWin 17, SalRpt 12, PurRpt 9, PriceListWin 9,
  HrReports 4, GrniWin 2, CrmFunnelWin, SalExceptWin) plus BarWin,
  BcdDesWin, JrnWin.
- Tests: `tests/Kern.Tests/MsFormT.cs` (close-key theory + central
  wiring guards, 12 cases). Build (`dotnet test -m:1`, Kern.Tests
  incl. ShouTech.ERP): 0 errors, 0 warnings. Test host cannot
  execute on Linux (Microsoft.WindowsDesktop.App absent);
  assertions replicated against sources and pass; Windows/CI
  execution owed.

## Gaps (not claimed done)

- ~604 raw `MessageBox.Show` call sites still bypass `DlgSvc`
  (native dialog: correct but not Fluent/RTL-mirrored). Migrate
  per menu slice; central service is ready.
- Startup raw-Window family (ComWin/LogWin/...) does not inherit
  BaseWin conventions; by design (pre-shell), audited only.
- Access keys (Alt+letter) not auto-generated: duplicate/RTL
  shaping risk; needs a per-language assignment pass.
- Windows visual/keyboard proof owed (Linux build only): injected
  Close placement, initial focus, row color, RTL dialog mirroring.
