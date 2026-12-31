# ShouTech ERP packaging

## Installer choice: Inno Setup

ShouTech is distributed directly to customers as a Windows desktop ERP:
offline-first, no Windows services, no COM or driver registration, and
company data stored per Windows user under
`%LOCALAPPDATA%\ShouTech` with exactly `Data` and `Backups` (see `AppPaths`), outside the install
folder. The installer must therefore:

- install per-machine into Program Files with Start-menu/desktop shortcuts;
- upgrade in place without touching company databases;
- never delete company data on uninstall (owner correction 2026-12-31);
- work from offline media (USB/download) as one `setup.exe`;
- be Authenticode-signable once the vendor certificate exists.

**Inno Setup 6.7+** fits (stage 17 research: `docs/ULT_S17_INST.md`) all of these: free, script-driven (version
controlled, CI-friendly), multilingual wizard (English, Arabic, French,
Turkish), custom uninstall logic in Pascal Script, and built-in
signing support. Alternatives considered:

- **MSIX** — Microsoft's recommended Store path, but package identity
  and containerized storage change where app data lives, and direct
  sideloading needs a trusted certificate on every customer machine.
  Wrong fit for an offline ERP with per-company database files.
- **WiX / MSI** — the enterprise standard for Group Policy deployment,
  but a steep authoring model for a small team, and the
  data-preservation uninstall prompt needs custom actions. Revisit if
  enterprise customers require GPO deployment.
- **ClickOnce** — per-user installs and weak offline-media support;
  not suitable for a per-machine ERP.

Sources: Microsoft Learn, "Publish your first Windows app" (distribution
paths, signing requirements); KomuraSoft, "MSI vs MSIX vs ClickOnce:
Choosing Windows App Deployment" (decision criteria by OS integration
depth and update responsibility).

## Publish profile

`pkg/pub/WinX64.pubxml` publishes **self-contained**
win-x64: customer machines need no separate .NET runtime. The
framework-dependent alternative (`-FrameworkDependent` in the build
script) is smaller but requires the .NET 10 Desktop Runtime on the
customer machine; use it only for controlled deployments where the
runtime is preinstalled.

## Bundled mini PostgreSQL

The installer bundles a minimal PostgreSQL so customers do not install
PostgreSQL separately. The bundled server's password is set only by
ShouTech employees during installation/activation — a customer-set
database password is dangerous, so the customer never sets, sees, or
changes it. The installer offers an unchecked post-install step,
**Activate bundled PostgreSQL (ShouTech employees only)**, which runs
the app with `--vendor-activate-postgres`; the installing employee
enters the password there, and it is stored only as a DPAPI-protected
opaque encrypted container under `%LOCALAPPDATA%\ShouTech\Data`. Without that
activation the wizard's **PostgreSQL (bundled)** choice refuses with
CO-3012 and tells the customer employees must activate it first. The
per-user folder holds exactly two folders — `Data` (one folder per company holding `<Company>.db`, plus opaque
encrypted containers; only the company database and `log.log` are
readable-named) and `Backups` — and the bundled server cluster
lives under its owner company's folder in `Data`. It starts the server when a bundled company opens
and stops it when the user switches to a SQLite company. An external PostgreSQL
server remains choosable in the wizard; that choice connects to a
server the customer already runs, so it asks for that server's
existing password instead of setting one.

Staging (Windows build machine): the bundled version is **pinned to
PostgreSQL 17.12 (EDB build 17.12-1)**. Download exactly
`postgresql-17.12-1-windows-x64-binaries.zip` from the official EDB
binaries host (`https://get.enterprisedb.com/postgresql/`) and pass it
to the build script: `-PostgresZip <path>` (or place it at
`pkg\pgsql.zip`). The script verifies the zip's SHA-256 against the
pinned value read from the official `.sha256` sidecar beside the zip
(`a2cd8a774389347b70be7748ac4a37ef43cb6ee539c5fc3e85ae264b15e4a04c`),
refuses any other version or a hash mismatch, never reuses a
previously staged `pkg\pgsql` folder unverified, stages only `bin`,
`lib`, `share`, and the PostgreSQL license file into `publish\pgsql`,
and runs the staged `postgres.exe --version` to prove it reports
17.12 before packaging. PostgreSQL's license permits bundling, and
its license file ships inside the `pgsql` folder. The build fails if
`postgres.exe`, `initdb.exe`, or `pg_ctl.exe` is missing, so an
installer without the bundled server cannot ship silently. Moving to
a newer minor means updating the four pinned values in
`build-installer.ps1` and the version in `THIRD-PARTY-NOTICES.txt`
together from the new official sidecar, then re-proving employee
activation and bundled company creation on Windows.

## Installer wizard flow

The sequence is exact (owner directive 2026-12-10): **first the
language window, then the EULA in that language, then the
installation pages and the installation progress bar.** The
standard Inno welcome page would sit between language and EULA,
so it is disabled and replaced by a custom welcome page after
the license page. All wizard text (standard pages and custom
pages) is provided in English, Arabic, French, and Turkish;
Arabic is shown right-to-left by the wizard, the window can be
enlarged, and the standard Windows controls keep keyboard
navigation (Tab, Shift+Tab, Space, Enter) and assistive tools for
Windows dialogs working. Verify the Arabic layout visually on
Windows after any wizard change.

1. **Language window** — always first; the previous language is
   preselected on upgrade/repair. The chosen language drives the
   whole wizard, the EULA order below, and the language recorded
   for the program (see "Recorded installer language").
2. **License agreement (EULA)** — immediately after the language,
   in that language as far as an approved text exists. The
   shipped agreement is one bilingual document (English half,
   separator, Arabic half): an Arabic setup shows the Arabic half
   first with English following, every other setup shows English
   first with Arabic following. French and Turkish have no
   approved agreement translation yet, so their license page
   states explicitly that the agreement is presented in English
   with the Arabic text following in the same document; no
   unapproved translation is shown. The full document is always
   shown and accept stays disabled until it is scrolled to the
   end (see below).
3. **Welcome** — what will happen, that company data lives outside
   the program folder, that the chosen language is recorded, and
   whether an existing installation was detected (with its
   version). A detected installation means upgrade or repair:
   folder and settings are reused, program files are replaced,
   company data is kept. Re-running the same version repairs the
   program files.
4. **Before you begin** — requirements (64-bit Windows 10/11,
   administrator rights, disk space for the chosen components),
   close the program, and back up company data before an upgrade
   or repair. No hardware figures are promised here; add measured
   minimums only when they are known.
5. **Program folder** — always shown, previous folder reused on
   upgrade; the page states company data is not stored there.
6. **Installation type and components** — **Full** (default,
   recommended) installs the program files plus the bundled
   PostgreSQL server; **SQLite only** omits the server for
   computers that will never open a PostgreSQL company;
   **Custom** allows the same choice per component. The program
   component is fixed. Running Setup again with Full adds the
   server later. Component sizes are shown.
7. **Database guidance** — SQLite (default, preselected, no server
   or password), bundled PostgreSQL (activated afterwards by a
   ShouTech employee only, who sets its password; the customer
   never does), or an existing external PostgreSQL server
   (configured in the program with that server's existing
   password). The page creates no company or database and asks
   for no password; the choice is checked against the components
   (bundled PostgreSQL without its component is refused with
   guidance), repeated in the ready summary, and written to the
   setup log. The real database is confirmed in the program's
   company setup.
8. **Start-menu folder** — suggested name, or no Start-menu
   shortcuts. The folder also gets an uninstall shortcut.
9. **Additional shortcuts** — desktop shortcut, unchecked by
   default; shortcuts can be changed later in Windows.
10. **Ready summary** — folder, type, components, Start-menu
    folder, tasks, database guidance, fresh/upgrade/repair
    verdict, and the error/rollback guidance below. Nothing is
    installed before **Install** is clicked.
11. **Installing** — progress bar, current file name, and a real
    stage label for each stage Setup runs (creating folders,
    installing program files, creating shortcuts, saving settings,
    registering with Windows, saving uninstall information,
    finishing, and rolling back if needed), with a
    do-not-switch-off note. If an error occurs or the user
    cancels, Setup rolls back the program files it changed; the
    user should note the exact message, keep the setup log from
    the Windows temporary folder (`SetupLogging=yes`), then re-run
    the same setup to repair or hand the message and log to
    whoever supports the installation. Company data must not be
    deleted to fix an installation error.
12. **Finished** — quick-start guidance (launch, language,
    company, sign-in; create a company in the program and confirm
    the database there; SQLite is the default; bundled PostgreSQL
    needs employee activation first), the unchecked employee-only
    **Activate bundled PostgreSQL** step (only when that component
    was installed), and the launch option.

### Upgrade, rollback, and downgrade policy

- **Upgrade** is in place: run the newer setup over the existing
  installation; program files are replaced, company databases and
  settings are kept, and database migrations apply forward-only
  (checksum-verified) at first launch.
- **Install rollback**: cancelling or an error during setup rolls
  back the program files setup changed; company data is never
  touched by setup. Legacy plaintext program files from an older
  installation are deleted only after a successful install
  (`ssPostInstall`), never before it, so a cancelled or rolled-back
  upgrade leaves the previous installation intact and runnable.
  Re-running the same setup repairs. Only one Setup instance can
  run at a time (`SetupMutex`).
- **Downgrade is refused by Setup itself**: running an older setup
  over a newer installed version stops before anything is touched
  (message in the setup language, always logged, silent runs
  refused too). Same-version repair and upgrades are unaffected.
  **Downgrade is not a rollback path.** Once a newer version has
  migrated a company database, an older program must not open it:
  migrations are forward-only and the older build does not know the
  newer schema. The supported way back is: reinstall the older
  version, then restore the company backup taken before the upgrade
  (the wizard's "Before you begin" step). Support must never advise
  deleting company data or hand-editing the migration ledger to
  force a downgrade.
- **Auto-update** does not exist yet: the Updates window is manual
  until a vendor update server is configured and the installer is
  Authenticode-signed. Until then every upgrade is a deliberate,
  backup-first setup run.

### Recorded installer language

The language chosen in the first window is recorded for the
program so it opens in that language. The installer runs elevated
and may be running as a different administrator than the end
user, so it must not write the end user's
the end user's preferences in `%LOCALAPPDATA%\ShouTech\Data` directly
(wrong profile, wrong owner, and merging JSON in the installer
could corrupt existing preferences). Instead, after a successful
installation (`ssPostInstall`, so a cancelled or rolled-back
install records nothing) Setup writes the language code
(`ar`/`en`/`fr`/`tr`) to `installer-language.txt` in the program
folder and logs it. On first run the program consumes that seed
in `UsrPref.Load`: only when the user has not already chosen a
language in the program (`LangSet` is false) it sets
`Lang`/`LangSet` and saves the existing per-user preferences, so
each Windows user gets the installer language recorded in their
own preferences (in the database), and an upgrade or repair can never change
an existing user's chosen language. The seed file is removed on
uninstall. Silent installs record the `/LANG=` language the same
way.

Silent deployment keeps the same contract: `/SILENT` or
`/VERYSILENT` is refused without the authorized deployer's
explicit `/ACCEPTEULA`. The default silent type is Full;
`/TYPE=sqliteonly` and `/COMPONENTS=core` select the SQLite-only
installation, and `/DIR=`, `/GROUP=`, `/TASKS=desktopicon`, and
`/LOG=<file>` follow the standard Inno Setup switches. Uninstall — silent or
interactive — removes the program, its tools, and its shortcuts
only. Company databases, the company index (`coms.stci`),
`Backups`, and the opaque containers under
`%LOCALAPPDATA%\ShouTech\Data` **always remain untouched**;
there is no delete-company-data option (owner correction
2026-12-31: a client may uninstall because the program itself
has a fault, and the data is the jewel of the program).
Interactive uninstall only informs the user, in the installed
language, that the data remains for a later reinstall.

## Stage 17 modern style and standalone tools

The wizard uses the native Inno 6.7+ dynamic style
(`WizardStyle=modern dynamic windows11 includetitlebar hidebevels`):
light blue-gray slate like the program, multi-level dark slate with
white text following the Windows theme. The build script refuses
ISCC older than 6.7. The five standalone tools
(StSupp/StFix/StSrv/StUpd/StAct) are a `tools` component bound only
when staged: the build script publishes each tool project that
exists, and Start-menu shortcuts, Explorer right-click verbs, and
finished-page activation/contact options are created only when the
tool exe was actually installed. A data/backup folders page shows
the fixed per-user Data/Backups paths (shown, not
selectable: AppPaths is fixed and Setup runs elevated). The EULA
demo is 50 journal vouchers or invoices (replacing the old trial),
with the signed activation/demo record declared to remain after
uninstall. Signing still needs the vendor certificate; without it
SmartScreen warns and nothing is signed.

## Windows build checklist

The installer cannot be compiled on Linux (Inno Setup is Windows-only).
On a Windows machine with the .NET 10 SDK and Inno Setup 6 installed:

1. Pull the release branch and rebuild:
   `dotnet build ShouTech.ERP.csproj -c Release` (0 errors, 0 warnings).
2. Run `powershell -ExecutionPolicy Bypass -File pkg\build-installer.ps1`
   (add `-Sign` once the Authenticode certificate is installed and
   `SHOUTECH_SIGN_CERT_THUMBPRINT` is set).
3. Verify `pkg\output\ShouTech-ERP-Setup-<version>.exe` exists.
4. Clean-machine test: install on a Windows 10/11 VM without the .NET
   runtime; confirm the exact wizard order (language window,
   scroll-gated EULA in that language, welcome, requirements,
   folder, type/components,
   database guidance, Start-menu folder, shortcuts, ready summary,
   installing progress bar with stage labels, finished quick
   start), then confirm the program opens in the installer
   language (recorded in the user's preferences as
   `Lang`/`LangSet`) before company selection and sign-in.
   Repeat with a French or Turkish setup and confirm the license
   page states the agreement is in English with Arabic following,
   and with an Arabic setup and confirm the Arabic agreement half
   comes first. On an upgrade where the user already chose a
   different language in the program, confirm that language is
   kept. Repeat the wizard in Arabic and
   confirm the whole window is right-to-left with no clipped text,
   and once with keyboard only (Tab, Shift+Tab, Space, Enter) and
   an enlarged wizard window. Confirm choosing bundled PostgreSQL
   guidance with the SQLite-only type is refused with guidance, and
   that a SQLite-only install has no `pgsql` folder and no
   employee activation step on the finished page.
5. Create a company through the setup wizard; post one invoice;
   close the app.
6. Upgrade/repair test: install the next build over it; confirm the
   welcome and requirements pages report the existing version, the
   folder/settings are reused, and the company, its data, and the
   invoice are untouched. Re-run the same build and confirm it
   repairs the program files without touching company data.
   Cancel once during installation and confirm Setup rolls back,
   the setup log exists in the Windows temporary folder, and the
   company still opens afterwards.
7. Uninstall test: uninstall and confirm the notice says only the
   program/tools/shortcuts are removed and the data remains;
   confirm the company folders, `coms.stci`, the opaque containers
   under `%LOCALAPPDATA%\ShouTech\Data`, and `Backups` are all
   untouched, then reinstall and confirm the same companies open
   and the demo is not re-granted. Repeat with a silent
   uninstall (`/VERYSILENT`) and confirm company data is kept.
   Confirm a silent install without `/ACCEPTEULA` is refused and
   with `/ACCEPTEULA` succeeds.
8. Demo/license test: on an unactivated install, confirm demo
   mode (display only, 50 journal vouchers or invoices, most
   windows disabled) with the demo badge in the main window;
   there is no 15-day/100-voucher trial. Then activate by
   email/password or import a valid signed activation file and
   confirm the program opens fully licensed with data preserved. Confirm the publish output
   and installer contain no `dev` folder, no `LicenseCreator`, and
   no `developer-license.dat` (delete `dev/` before publishing).
9. Bundled PostgreSQL test: during installation check **Activate
   bundled PostgreSQL (ShouTech employees only)** and set the
   password; create a company with **PostgreSQL (bundled)** on setup
   page 2 (no password field appears), confirm the company opens and
   posts; close and reopen the company and confirm the bundled
   server starts again; switch to a SQLite company and confirm the
   bundled server stops. Repeat without activation and confirm the
   wizard refuses with CO-3012. Confirm `pgsql` in the install
   folder contains the PostgreSQL license file, that
   `%LOCALAPPDATA%\ShouTech` holds only `Data` and `Backups`, and
   that in `Data` only the company database and `log.log` are
   readable-named (everything else opaque encrypted containers).

## EULA and device identity

The installer shows `pkg/EULA.txt` (English/Arabic), the same
file the program ships for About -> License agreement. It is a
comprehensive draft template: `build-installer.ps1` fails a customer
build while any bracketed item remains, so a lawyer-reviewed text
with the vendor name, jurisdiction, and commercial terms must
replace it before sale. `-AllowTemplateEula` exists only for
internal test builds. The accept option stays disabled until the
agreement is scrolled to the bottom (in the installer and in the
in-program viewer). Silent installation (`/SILENT`/`/VERYSILENT`)
is refused unless the authorized deployer passes `/ACCEPTEULA`;
see `docs/EULA_TEMPLATE.md` for the decision register.
The `StDevId` device-identity client is excluded from the customer
package by default because no receiving server exists yet; the
build fails if a stray `StDevId*` file reaches the publish output.
`-IncludeDeviceIdentity` is the explicit opt-in for the future
server phase.

## Third-party notices, updates, and support contacts

`pkg/THIRD-PARTY-NOTICES.txt` ships in the publish output and
installer (via `ShouTech.ERP.csproj`): the inventory of the resolved
NuGet package graph (direct + transitive) with MIT / Apache-2.0 /
PostgreSQL license texts, the self-contained .NET runtime, SQLite
(public domain), and the bundled PostgreSQL server (whose own
license file also ships inside `pgsql`). Regenerate/verify it
whenever a package reference or the staged PostgreSQL version
changes; `tests/Kern.Tests/CfgNotT.cs` guards the direct packages.

The repository-root `LICENSE.txt` (Apache 2.0 text) is **not** part
of the customer package: default item inclusion is disabled in
`ShouTech.ERP.csproj`, nothing copies it to publish output, and the
installer packages only the publish folder. Whether it applies to
the source repository remains an owner/lawyer decision (see
`docs/EULA_TEMPLATE.md`); it must not be presented to customers as
the ShouTech ERP license — the EULA is. The Apache-2.0 text inside
the third-party notices covers only the Apache-licensed components
listed there.

No external service is promised by the shipped configuration:
there is no auto-update (the Updates window is manual and inert
until a vendor server is configured), no telemetry endpoint
(online check-in stays inert while `Licensing.Activation.
ActivationServer` is empty and `OnlineServices.Enabled` is false),
no local-LLM/Ollama endpoint (the built-in assistant is local
analysis), and website/support contacts ship blank until the owner
supplies verified ones (About shows support rows only when
configured). Version identity is unified at 10.6.0
(`cfg/appset.json`, `ShouTech.ERP.csproj`, installer), publisher
"ShouTech Software" (existing product publisher name, not a
verified legal entity).

## Signing

Unsigned installers trigger Windows SmartScreen warnings. Before the
first paid release, buy an Authenticode code-signing certificate
(OV or EV) in the vendor's name and build with `-Sign`. The build
script signs both the application exe and the setup exe with a
SHA-256 timestamp.


## Backup file association (2026-12-31)

Double-clicking a ShouTech backup (`.stb`) or encrypted package
(`.stei`) in Windows Explorer opens ShouTech exclusively: the
installer registers machine ProgIds `ShouTech.Backup.1` /
`ShouTech.Package.1` with `OpenWithProgids`, the program icon and
a quoted `"%1"` open command (`ChangesAssociations=yes`), removed
on uninstall while company data always remains. Windows protects
a per-user default choice with its UserChoice hash, so the
installer registers the handler; it cannot seize a default the
user chose. Association is only the default opener - the
AES-256-GCM encryption is the protection.

The file opens the Restore Backup window: verified backup
company/date/version, target choice (matching existing company
or a new company created as the receiving shell), explicit
full-replacement warning, safety backup for an existing target,
mismatch refused (DATA-4011), tampered/wrong file refused
(DATA-4010). Nothing auto-restores and no company is silently
created. After restore the company is in the Companies window
list like the rest and opens with its own username/password.
