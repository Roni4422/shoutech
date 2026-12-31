# Stage 17 — Professional installer: research, comparison, choice

Man, 2026-12-30. Research and comparison documented before implementation
(ultimate-plan research gate). Identity is ShouTech's own; no other
installer's look is copied.

## Requirements that decide the choice

Offline-first Windows ERP, per-machine install, company data per Windows
user outside the program folder (`%LOCALAPPDATA%\ShouTech\ERP`, AppPaths),
bundled PostgreSQL component, five standalone tools
(StSupp/StFix/StSrv/StUpd/StAct, merged in parallel), four setup languages
with Arabic RTL, scroll-gated EULA, upgrade/repair in place, downgrade
refused, uninstall that keeps data and the declared activation record,
silent deployment with explicit EULA acceptance, Authenticode signing when
the vendor certificate exists (none yet — documented gap, no fake signing).

## Alternatives

| Alternative | Source | Strength | Verdict for ShouTech |
|---|---|---|---|
| Inno Setup 6.6+/6.7+ | jrsoftware.org whatsnew (6.6 dark/dynamic styles, 6.7 background colors) https://jrsoftware.org/files/is7-whatsnew.htm | Declarative sections + Pascal Script, multilingual RTL wizard, components/types, custom pages, uninstall log, signing hook; 6.6 added `WizardStyle=modern dynamic` (light/dark following Windows) and built-in `windows11`/`slate` styles, 6.7 `WizardBackColor`(+DynamicDark) and `hidebevels` | **Chosen.** Already the shipped installer; the modern Fluent-like light/dark look is now native, so no custom-drawn wizard (which would break keyboard/assistive/RTL behavior) is needed |
| WiX / MSI (Windows Installer) | FireGiant WiX UI docs https://docs.firegiant.com/wix3/tutorial/user-interface/ ; Burn notes https://robmensching.com/blog/posts/2009/7/14/lets-talk-about-burn/ | Enterprise standard, GPO deployment, declarative component servicing, Burn bootstrapper with full custom UI | Rejected now: steep authoring, custom BA needed for a modern look, data-preservation uninstall prompt needs custom actions; revisit only if enterprise customers require GPO/MSI |
| NSIS | Comparison https://sparkles-docs.pages.dev/research/application-packaging/inno-setup-nsis | Compact, scriptable VM, makensis cross-host | Rejected: imperative script owns every mutation (rollback/uninstall correctness is hand-built), weaker declarative components/localization than Inno for this wizard |
| MSIX / Microsoft Store | Microsoft Learn https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/choose-distribution-path | Store re-signs, built-in updates, clean uninstall | Rejected: package identity/containerized storage conflicts with per-company database files and bundled PostgreSQL; sideloading needs a trusted certificate on every machine; no custom install steps (EULA gate, database guidance) |
| ClickOnce | Microsoft distribution paths (same Learn article) | Simple per-user updates | Rejected: per-user only, weak offline media, no per-machine ERP install |
| Commercial ERP installers (pattern study only) | Vendor setup wizards generally | Language first, license, components, database step, summary, progress, finish actions | Pattern adopted functionally (already present), appearance not copied |

## Choice and style

Stay on Inno Setup, require **6.7+** at build time (build script refuses
older ISCC so the style directives cannot silently degrade), and use the
native modern style: `WizardStyle=modern dynamic windows11 includetitlebar
hidebevels` — light blue-gray slate background (`WizardBackColor=#EDF1F5`)
in light mode, multi-level dark slate (`WizardBackColorDynamicDark=
#16202B`, white text from the built-in dark style) following the Windows
theme. This is Fluent/Mica-*like* in palette and calm layout; true Mica
backdrop is not available to an Inno wizard and is not faked.

## What stage 17 adds on top of the existing wizard

Existing (kept): language → scroll-gated bilingual EULA → welcome with
fresh/upgrade/repair verdict → requirements → folder (native required/
available space) → type/components → database guidance → Start-menu folder
→ shortcuts → ready summary → real stage progress → finished; downgrade
refusal; silent `/ACCEPTEULA`; uninstall keeps data by default (double
confirmation to delete, silent never deletes); recorded installer language.

Added: modern dynamic light/dark slate style; `tools` component binding the
five standalone tools **only if their files are staged** (`skipifsourcedoes
ntexist`, excluded from core so deselecting really omits them); Start-menu
tool shortcuts and Explorer right-click verbs
(`HKLM\Software\Classes\Applications\ShouTech.ERP.exe\shell\...`: contact,
database repair, server info, program repair/update, activation) created
only when the tool exe was installed; data/backup paths page (Database,
Backups, Settings under the per-user root) repeated in the ready summary;
finished-page activation/contact options when those tools exist; EULA demo
updated to Man's decision (demo 50 replaces 15 days/100 vouchers) with the
declared persistence of the activation/demo record after uninstall, in both
halves; build script publishes any of the five tool projects that exist,
signs them when signing, and refuses ISCC older than 6.7.

## Honest gaps

- No Authenticode certificate yet: unsigned setup triggers SmartScreen;
  `-Sign` path exists, nothing is signed without the vendor certificate.
- Data/backup folder is shown, not selectable in Setup: AppPaths is fixed
  per Windows user and Setup runs elevated (possibly another admin), so a
  selectable path would be a fake unless the app learns to read it. That is
  an app-side decision for Man, not installer decoration.
- Right-click verbs are Explorer `Applications` verbs; a Windows 11 jump
  list on the taskbar/Start icon is app code, not installer code.
- Tools may not exist yet when this merges: every binding is conditional,
  so the installer builds and runs correctly with zero, some, or all five.
- No server/company exists: no support URL/address is invented anywhere;
  StSupp/StAct own their endpoints when configured.
- Inno Setup compiles on Windows only; Linux verification is static guards
  (tests) plus script review. Clean install/upgrade/repair/uninstall and
  the Arabic RTL + dark/light visual check are Man's Windows proof.

## 2026-12-31 gap pass (research first)

Comparison: Inno Setup 6.6+ `WizardStyle=modern dynamic` follows the
Windows light/dark theme (already adopted); offline licensing practice
is a signed, device-bound activation document verified locally with a
public key, no shared secret in the client (already adopted: AES-256-GCM
+ RSA-PSS, demo 50, reinstall record). Gaps found internally and fixed:
installer text/ready summary still described the retired
`ShouTech\ERP\Database|Settings` layout; double-confirmed uninstall
data deletion targeted only that retired folder, so real company data
under `Data\<Company>` and `Backups` survived a confirmed delete;
duplicate unconditional English tool icons/Explorer verbs pointed at
tools the user may have deselected. Fix: Data/Backups wording in four
languages, uninstall deletes company folders + Backups + legacy ERP
folder while preserving files directly in Data (the EULA-declared
activation/demo containers, so deletion cannot reset the demo), one
localized conditional icon/verb set, guard test
`Installer_DataLayoutAndUninstallContract`. Windows proof still owed:
clean install/upgrade/repair/uninstall incl. both data answers.

## Owner correction 2026-12-31 (supersedes the uninstall part above)

Man: on uninstall the databases AND the company index must remain
always - a client may uninstall because of a fault in the program
itself, and the data is the jewel of the program. The
double-confirmed delete-company-data option added earlier the same
day is removed entirely: uninstall (silent or interactive) removes
the program, its tools, and its shortcuts only, never addresses
`{localappdata}` in code, and interactively only informs the user
in the installed language (`UninstallDataKept`, four languages)
that databases, `coms.stci`, Backups, and containers remain for a
later reinstall. Guard tests pin the absence of every delete-data
path. Windows proof owed: uninstall + reinstall keeps companies
and demo state.
