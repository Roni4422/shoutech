# ShouTech ERP packaging

## Installer choice: Inno Setup

ShouTech is distributed directly to customers as a Windows desktop ERP:
offline-first, no Windows services, no COM or driver registration, and
company data stored per Windows user under
`%LOCALAPPDATA%\ShouTech\ERP` (see `AppPaths`), outside the install
folder. The installer must therefore:

- install per-machine into Program Files with Start-menu/desktop shortcuts;
- upgrade in place without touching company databases;
- ask explicitly before deleting company data on uninstall;
- work from offline media (USB/download) as one `setup.exe`;
- be Authenticode-signable once the vendor certificate exists.

**Inno Setup 6** fits all of these: free, script-driven (version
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

`Properties/PublishProfiles/WinX64.pubxml` publishes **self-contained**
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
blob under `%LOCALAPPDATA%\ShouTech\ERP\Settings`. Without that
activation the wizard's **PostgreSQL (bundled)** choice refuses with
CO-3012 and tells the customer employees must activate it first. The
per-user folder holds exactly three folders — `Settings` (user
preferences, machine information, user information, and other info
files), `Database`, and `Backups` — and the setup wizard initializes
the bundled server under `Database\pgsql-data`, the safe place that
also holds company SQLite files, with the Settings and Database
folder ACLs hardened to the current user, SYSTEM, and
Administrators. It starts the server when a bundled company opens
and stops it when the user switches to a SQLite company. An external PostgreSQL
server remains choosable in the wizard; that choice connects to a
server the customer already runs, so it asks for that server's
existing password instead of setting one.

Staging (Windows build machine): download the official PostgreSQL
Windows x64 binaries zip (EDB portable build) and pass it to the build
script: `-PostgresZip <path>` (or place it at `packaging\pgsql.zip`).
The script stages only `bin`, `lib`, `share`, and the PostgreSQL
license file into `publish\pgsql` — PostgreSQL's license permits
bundling, and its license file ships inside the `pgsql` folder. The
build fails if `postgres.exe`, `initdb.exe`, or `pg_ctl.exe` is
missing, so an installer without the bundled server cannot ship
silently.

## Windows build checklist

The installer cannot be compiled on Linux (Inno Setup is Windows-only).
On a Windows machine with the .NET 10 SDK and Inno Setup 6 installed:

1. Pull the release branch and rebuild:
   `dotnet build ShouTech.ERP.csproj -c Release` (0 errors, 0 warnings).
2. Run `powershell -ExecutionPolicy Bypass -File packaging\build-installer.ps1`
   (add `-Sign` once the Authenticode certificate is installed and
   `SHOUTECH_SIGN_CERT_THUMBPRINT` is set).
3. Verify `packaging\output\ShouTech-ERP-Setup-<version>.exe` exists.
4. Clean-machine test: install on a Windows 10/11 VM without the .NET
   runtime; confirm the language picker appears first, then company
   selection, then sign-in.
5. Create a company through the setup wizard; post one invoice;
   close the app.
6. Upgrade test: install the next build over it; confirm the company
   and its data are untouched and the invoice is still there.
7. Uninstall test: uninstall and answer **No** to the data question;
   reinstall and confirm the company data survived. Repeat answering
   **Yes** and confirm `%LOCALAPPDATA%\ShouTech\ERP` is gone.
8. Trial/license test: on an unlicensed install, confirm the
   unlicensed message appears after the splash with **License** and
   **Continue to trial**; start the trial, confirm the trial days
   show in the main window, then import a valid license file and
   confirm the program opens licensed. Confirm the publish output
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
   `%LOCALAPPDATA%\ShouTech\ERP` holds only `Settings`, `Database`,
   and `Backups`, and that the `Settings` and `Database` folder
   ACLs allow only the current user, SYSTEM, and Administrators.

## EULA and device identity

The installer shows `packaging/EULA.txt` (English/Arabic). It is a
template: `build-installer.ps1` fails a customer build while any
bracketed item remains, so a lawyer-reviewed text with the vendor
name, jurisdiction, and commercial terms must replace it before
sale. `-AllowTemplateEula` exists only for internal test builds.
The `StDevId` device-identity client is excluded from the customer
package by default because no receiving server exists yet; the
build fails if a stray `StDevId*` file reaches the publish output.
`-IncludeDeviceIdentity` is the explicit opt-in for the future
server phase.

## Signing

Unsigned installers trigger Windows SmartScreen warnings. Before the
first paid release, buy an Authenticode code-signing certificate
(OV or EV) in the vendor's name and build with `-Sign`. The build
script signs both the application exe and the setup exe with a
SHA-256 timestamp.
