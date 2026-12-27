# Setup wizard database choice — study

Man's reports (2026-12-02): the setup wizard (StpWiz) showed no
database choice — SQLite was hardcoded; the choice belongs on page 2.
SQLite is the default. PostgreSQL needs full attention: for a
PostgreSQL server the password is the one set when that server was
installed (only its owner knows it), and a mini PostgreSQL should be
bundled with the app so the customer does not install PostgreSQL
separately.

Man's corrections (2026-12-02, after the first build): the customer
must **not** set the bundled PostgreSQL password — "it's dangerous";
only the app's employees (ShouTech vendor/support staff) can set it.
The database file should be in a safe place, including the SQLite
files he flagged in `%LOCALAPPDATA%`. The ShouTech folder under
`%LOCALAPPDATA%` should hold just three folders — prefs & settings,
database, and backups — and the settings folder includes user
preferences, machine information, user information, and other
information files.

## Comparison (before building)

| System | How the database is chosen at company creation | Engine shipped with the app? |
|---|---|---|
| Al-Ameen (help text, classic generation) | The file-creation wizard's second step is the file location: a default location is proposed, or the user picks another; the real database lives in SQL Server, with a small connector file pointing at it. Installation itself offers Ameen Only / SQL Server Only / Ameen and SQL Server. | Yes — the installer bundles Microsoft SQL Server Desktop Engine and can install program + engine together. |
| Phenix v10 | No database-choice behavior is documented in the repository's Phenix evidence; nothing is claimed. | Unverified. |
| ERPNext / Frappe | The database type (MariaDB/PostgreSQL) is chosen by the administrator at site creation (`bench new-site`), before the web setup wizard runs; the wizard itself never asks. | No — server-installed database. |
| Odoo | The database is chosen by the server configuration / database manager, outside the company setup flow. | No — server-installed PostgreSQL. |
| ShouTech before this fix | No choice: `DatabaseProvider = "SQLite"` hardcoded in the wizard; PostgreSQL companies could only be opened against a preconfigured connection. | No. |

## Chosen pattern

Al-Ameen's shape fits a desktop ERP best: the database decision sits
early in the creation wizard (its step 2), and the engine can ship
with the app so a single-machine customer needs no separate database
installation. ShouTech adopts that shape with its own design:

- **Page 2** carries the database choice. **SQLite is preselected**
  (the default); the file-path flow on the storage page is unchanged.
- **PostgreSQL (bundled)** — the installer ships a minimal PostgreSQL
  (`pgsql` beside the executable: `bin`, `lib`, `share`, license).
  Its password is set only by ShouTech employees during
  installation/activation (see the vendor rule below); the wizard
  shows no password field for this choice. First use initializes one
  cluster in the safe place with the employee-set password; opening a
  bundled company starts the server, switching to a SQLite company
  stops it.
- **PostgreSQL (server)** — host, port, database, user name, and the
  password set when that PostgreSQL server was installed, with a test
  connection. Entering an existing server's password to connect is
  not setting one: that server is the customer's own, and its
  password was chosen by whoever installed it. Only its owner knows
  that password; it is never hardcoded, guessed, logged, or stored
  in plaintext (DPAPI-protected on the company record, the same
  CurrentUser protection the backup keys use).

### External server entry window

The company wizard keeps its main page compact. Choosing **PostgreSQL
(server)** opens a small dedicated dialog with three primary inputs:

1. **Server address** — host name or IP; the port may be appended as
   `:5432`. If omitted, port 5432 is used.
2. **Database name**.
3. **Password** — entered in a password control and never displayed in
   the wizard summary.

The database user defaults to `postgres`; a collapsed **Advanced
login settings** section allows the operator to enter a different
username when the server administrator has configured one. The dialog
offers a real connection test and a separate Save action. Saving the
details does not claim that an offline server is reachable; the wizard
can test again when the server is available. The credentials continue
through the existing company-record protection path (DPAPI), not a
new plaintext settings file.

The compact interaction groups server address, database and
authentication in one focused step, similar to the connection
workflows used by Microsoft database tools. It preserves ShouTech's
four-language direction and existing PostgreSQL provider rules. The
bundled PostgreSQL choice remains separate and never exposes
customer-editable server credentials.

## Vendor rule: employees set the bundled password

A customer-set database password is dangerous: customers pick weak
passwords, forget them (locking the company out of its own data),
share them, or write them down where anyone can find them. So the
bundled PostgreSQL password is set only by ShouTech employees:

- The installer offers an unchecked post-install step, **Activate
  bundled PostgreSQL (ShouTech employees only)**, which runs the app
  with `--vendor-activate-postgres`. That switch opens the vendor
  activation window; no customer-facing window reaches it, and the
  customer's own administrators cannot set the password either —
  only the employee installation/activation procedure can.
- The employee-entered password is stored only as a DPAPI-protected
  blob (`pgsql-vendor.pwd` in the Settings folder), never shown
  again and never logged. Company creation copies it into the
  company record's protected blob; any password arriving with a
  creation request for a bundled company is ignored.
- Until employees have activated it, the bundled choice refuses
  with **CO-3012** and explains plainly, in four languages, that
  ShouTech employees must activate it first — the customer is never
  asked to invent a password.
- An already-initialized cluster keeps working from the protected
  password on its company records even if the vendor store is lost;
  first initialization always requires the vendor password.

## Safe place: three folders, Database is the safe place

The per-user folder `%LOCALAPPDATA%\ShouTech\ERP` holds exactly
three folders (owner rule 2026-12-02). Database files live in the
Database folder — the safe place — not scattered through casually
browsable folders. Man flagged that SQLite files sat in
`%LOCALAPPDATA%`; the answer is the consolidated layout below, with
the Settings and Database folders ACL-hardened on Windows.

- **Settings** — prefs & settings: user preferences
  (`userprefs.json`, `serwin.json`, window-state `*.prefs.json`),
  machine information (`device.json`, `device.id`), user
  information (`user.dat`, `license.local.json`), the POS printer
  choice, the barcode design, e-invoice protected secret files
  under `Settings\einvoice`, and the protected secret blobs
  (bundled PostgreSQL vendor password, STEI signing key, backup
  key, export key). Secrets stay DPAPI-protected exactly as
  before; nothing secret becomes plaintext by moving folders.
- **Database** — the safe place: company SQLite files, the
  `companies.json` index, the bundled PostgreSQL data directory
  (`Database\pgsql-data`), the sync queue and snapshots
  (`Database\sync`), and document attachments
  (`Database\Attachments`).
- **Backups** — per-company backups, unchanged.
- Logs are not in this folder: they stay in the app folder, and
  the layout migration never moves log files into
  `%LOCALAPPDATA%`.
- On Windows the Settings and Database folder ACLs are hardened
  to the current user, SYSTEM, and Administrators only
  (inheritance removed), applied at startup by the layout
  migration and when a managed database folder or the bundled
  data directory is created or started.
- Existing installs are never orphaned. At startup, before
  preferences or companies are read, the layout migration moves
  every known legacy location into its new home: root preference
  files and the old `Prefs`, `cfg`, `Security`, and `sec` folders
  into Settings; the roaming POS/barcode files and the
  machine-level backup key into Settings; the old
  `%LOCALAPPDATA%\ShouTech\einvoice` secrets into
  `Settings\einvoice`; `data\companies.json`, `data\pgsql-data`,
  the rest of `data`, and `sync` into Database; and
  `%LOCALAPPDATA%\ShouTech\Attachments` into
  `Database\Attachments`. A file moves only when its target does
  not exist yet: it is copied to a temporary file, the copy is
  length-verified, then moved into place and the source removed.
  Any failure is reported (SYS-0007) and leaves the legacy file
  in place; emptied legacy folders are removed. When both a
  legacy file and its new-home file exist, the new home wins and
  the legacy file is left untouched — nothing is overwritten. An
  initialized PostgreSQL cluster in the Database folder wins over
  a legacy cluster, whose files are never merged into it; a
  legacy cluster that could not move keeps opening from its old
  folder (ACL-hardened on start). If a move could not complete,
  the company index, user preferences, vendor password blob,
  signing key, backup key, e-invoice secrets, and attachments
  still read from their legacy locations, so no setting,
  database, or backup is orphaned. SQLite files already in the
  Database folder stay there, and a company file recorded at
  another path keeps opening from its recorded path; backup and
  restore follow the company record.
- Honest limit: folder ACLs stop other users and casual tampering;
  they cannot stop the owning Windows user themselves. Protection
  against that rests on the DPAPI-protected credentials and the
  app's own controls, not on the folder.
- The target database is created when missing (through the
  maintenance database, name validated to plain identifier
  characters), then migrations run. Wrong credentials give DB-1007;
  an unreachable server gives DB-1001; incomplete settings give
  CO-3009; an unreadable saved password gives CO-3010; a bundled
  server that cannot start gives CO-3011.
- The company record carries provider, host, port, database, user,
  the protected password, and the bundled flag. Company listing,
  opening, verification, profile update, backup, and switching all
  respect the provider; no path treats a PostgreSQL database name as
  a SQLite file.

## Packaging

Inno Setup remains the installer. `packaging/build-installer.ps1`
stages the bundled PostgreSQL from the official Windows binaries zip
(`-PostgresZip`), keeping only `bin`, `lib`, `share`, and the license
file, and fails the build if the server executables are missing.
PostgreSQL's license permits bundling; its license file ships in the
`pgsql` folder. Inno compiles on Windows only, so the compile and
the bundled-server clean-machine test stay on the Windows checklist
in `packaging/README.md`.

## Proof

- Kern.Tests `PgChoiceTests`: a PostgreSQL-choice request builds a
  record carrying provider PostgreSQL with its host/port/database/
  user and bundled flag; database-name validation; connection-string
  building contains no password when none is given; the vendor rule
  (first initialization without an employee-set password is refused
  with CO-3012, the vendor password wins, an initialized cluster may
  use its record password, empty vendor passwords are rejected, the
  vendor store lives in the Settings folder); the three-folder
  layout (managed-path recognition, protected-directory creation,
  and the layout migration on temporary roots: the full legacy
  layout moves into Settings/Database/Backups with contents
  intact and only the three folders left, a both-exist conflict
  keeps the new home and the legacy file, and a second run is
  idempotent).
- Headless gates: build, migrator, audits, catalog parity, harnesses.
- Owed on Windows: Kern.Tests execution, the wizard visual check, a
  live PostgreSQL creation/open run (bundled and external), the
  three-folder layout and ACLs on a real upgraded profile, and the
  installer compile + clean-machine bundled test.
