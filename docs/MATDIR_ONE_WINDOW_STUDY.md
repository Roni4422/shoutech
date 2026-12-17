# Material directory + class card in one window — study

Owner directive (2026-12-02): "دليل الاصناف وبطاقة الصنف نافذة واحدة" — the items/materials directory and the class card in one window; plus "دليل المواد لوحده من قائمة عرض" — the materials directory alone from the View menu. Evidence: Phenix photos transcribed in `~/workspace/research/phenix-material-tree-photo-2026-12-02.md` (functional scope only; ShouTech's form is its own).

## Comparison

| Aspect | Phenix (photo) | ShouTech before | ShouTech after this build |
|---|---|---|---|
| Directory + class card | One window: class/material tree + class card side by side | MatDirWin tree opened MatCard for materials and the separate groups window for classes; ClsWin was the only class-card surface | MatDirWin hosts the class card beside the tree; selecting a class loads its card in the same window; no ClsWin/groups dialog from the directory |
| Tree-only directory | Standalone materials tree from the View menu (search + folder tree) | View → Material tree opened the same MatDirWin | View → Material tree opens MatDirWin in directory mode: search + tree only; double-click/Enter opens the node in the one-window directory + card |
| Material picker | Directory doubles as search | MatDirWin ShowPicker (modal, material accept) | Unchanged in behavior; picker is tree-only, material search forced, double-click/Enter accepts the material |
| Search | Search field with material/class radio choice | One search box matching codes/names of both kinds | Material/class radio choice: material search keeps matching materials with their ancestor classes; class search keeps matching classes with all their children |
| Class card fields | Class code, class name, Latin name, warehouse, notes | ClsWin fields: card no., code, name, Latin name, warehouse, general specifications, image (notes/status preserved by the record, no ClsWin UI) | Same persisted ClsWin field set in-window, plus the record's notes field; parent shown read-only (no parent picker — a new child class takes its parent from the selected tree node); every shown field persists through `MatRepo.SaveGroup` |
| Material selection | Materials are tree children; the material card is the deep editor | Selecting a material showed nothing in the directory; double-click opened MatCard | Selecting a material shows its summary in-window (code, name, class, status, type, unit, barcode, stock, flags); the full multi-tab MatCard remains the deep editor (Edit / double-click / Enter) because embedding the full card would break the directory's tree-first form |
| Actions | New class, Edit, Delete class, New material, Class card, Print at the bottom | Bottom: New, Delete, Refresh, Print (group delete delegated to the groups window) | Bottom: New class, Edit, Save, Delete class, New material, Print (six visible); Refresh, material delete, copy code/name in the context menu and keyboard (F5/Del/Ins) |
| Delete | Delete class button | Material delete in-directory; group delete only from the groups window | Class delete in-window through `MatRepo.SoftDeleteGroup` (soft delete; refused while child classes/materials point at it); material delete unchanged through `MatRepo.SoftDelete` |
| Unsaved edits | n/a (single window) | Dialog isolation | Selecting another node with unsaved class edits asks before discarding; a material-card round trip preserves an unsaved class draft |
| Tree presentation | Class folders with material children | Landed fixes: code/name adjacent at the start side, yellow folders, Expand-all/Collapse-all, Arabic names in Arabic UI | Preserved unchanged |

## Built

- `MatDirWin`: tree + card side by side (tree at the start side in Arabic and English), selection loads the class card or material summary, class create/edit/save/delete in-window through the existing `MatRepo` class path, material summary with MatCard as deep editor, material/class search choice, dirty-selection guard, directory mode for View, picker mode unchanged in behavior. Window identity is mode-aware (`IWindowMode`): the one-window directory and the tree-only directory never satisfy each other's requests.
- `RibbonNav`: `View.MaterialTree` opens the tree-only directory; the Inventory material-directory entry still opens the one-window directory + card.
- `MWin`: the material-directory request goes through the central `WindowActivator` mode policy.
- No migration: every class field already exists in `material_groups`; the group/class store model is unchanged (`material_groups` remains the class store; `material_classes` untouched), and ClsWin's removed parent picker stays removed.

## Gaps recorded (not built as dead fields)

- **Embedded full material card**: Phenix keeps the material card as its own sectioned window; ShouTech's MatCard is a full multi-tab editor. The directory shows a summary and opens MatCard for deep editing rather than embedding a reduced second editor that would drift from MatCard's persistence.
- **Class status editing**: the class record carries `status`, but neither ClsWin nor the Phenix photo exposes a status editor; the status is shown in the tree and preserved on save, not edited here.
- **Membership editing**: `MatGroupWin` (material-group membership) remains its own window; the directory tree follows `materials.class_code`, as before.

## Verification

- App build 0 errors / 0 warnings; Kern.Tests builds 0/0 (execution is Windows-only, owed).
- Migrations: SQLite fresh + idempotent through 149 (no new migration in this build).
- RTL/screenfit/new-look/window-context audits pass; FILE_INDEX regenerated.
- Windows Arabic/English visual check owed: tree/card layout, class create/edit/delete, material summary + MatCard hand-off, directory mode, picker mode, search choice.
