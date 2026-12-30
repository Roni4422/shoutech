# Window opening proportions (2026-12-30)

Live defect: every window opened too big and too wide (item-card
photo, company mo3tamad). Man then hand-resized the item card to
about half the screen width, full height, and said «يكفي هكذا»
(enough like this) — that photo is the acceptance proportion.

## Comparison (functional reference only, ShouTech identity kept)

- Al-Ameen / Phenix card windows (item, customer, account cards):
  fixed, content-sized dialogs well under full screen; the card
  does not stretch to the monitor, fields keep working widths,
  and only document/report windows with a lines table open wide.
- Windows dialogs (Win32/WPF guidance): size to content, centre
  on screen, never exceed the work area; saved geometry is
  validated/clamped against the current work area instead of
  trusted blindly after a monitor or policy change.
- Excel/Office document windows are the wide exception because
  the grid is the document — the same split ShouTech applies:
  grid-dominant windows wide, cards content-sized.

## Root cause found

`IsGridDominantWindow` counted ANY DataGrid, including the small
units grid inside the item card's tab pages, so every card was
forced to the 84% x 86% grid floor; saved oversized geometry
then won over every cap on reopen.

## Contract (WindowOpenPolicy.OpeningSize, enforced in BaseWin)

| Family | Opening width | Opening height | Saved oversized |
|---|---|---|---|
| Card | about 50% of work area (cap 52%, max target 980) | declared content, cap 94% | clamped to caps; saved maximized reopens normal; saved narrower kept |
| Grid (invoice/voucher/report/entry list, table outside tabs) | floor 78%, cap 88% | floor 84%, cap 92% | clamped to caps |
| Entry/tool | cap 62% | cap 88% | clamped; saved maximized reopens normal |
| Exempt (owner asked large: items directory, full-owner) | declared, trimmed to work area | declared, trimmed to work area | trimmed to work area |

Cards are never grid-dominant; the dominating table must sit
outside tab pages. Form fields cap at 480px instead of
stretching across a wide window. Windows open screen-centred;
free resize/maximize after opening is untouched, and the next
open clamps an oversized saved size back to the family cap.

Declared-size audit 2026-12-30: 17 XAML windows declare Width
(median 780; widest shell 1200, DatWin 1180, PrmWin 1120,
AccCard 1020 — all now family-capped at open); code-built
windows declare up to 1360 (POS touch surface, exempt by its
own sizing) and 1180 for several grid windows (grid-capped).

Proof owed: Man's Windows run — item card opens about half
width, invoice/report open wide with the table dominant, an
old oversized saved size reopens clamped.
