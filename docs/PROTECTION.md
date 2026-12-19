# Installed-file protection

Owner directive (2026-12-10): after installation, **all** program
files must be very strongly encrypted/protected. This document states
exactly what is implemented, what is impossible for any program that
must run offline on the customer's machine, and what remains owed.
Nothing here is decorative: every claim is enforced by
`tools/ProtPack` during packaging or is labelled as owed.

## Inventory: what installs, and its protection

| Installed class | Examples | Protection |
|---|---|---|
| App-owned data | `cfg/appset.json`, `Resources/Lang/*.json`, `Resources/Errors/*.json`, `Resources/COA/**` (templates + catalogs), `Resources/Currencies/**`, `dba/mig/**` (migration SQL + `checksums.json`), `docs/*.md` (help/quick-start) | **Encrypted** into `ShouTech.stpk` (AES-256-GCM, random nonce per entry, entry paths encrypted too). Plaintext deleted from the publish folder; loaders decrypt in memory only (`src/Dom/ProtPack.cs`). A tampered pack fails closed; a planted plaintext file never overrides the pack. |
| First-party code | `ShouTech.ERP.exe`, `ShouTech.ERP.dll`, `Domain.dll`, `App.dll`, `Infra.dll` | Cannot be encrypted at rest and still execute (see below). Protected by: Release build with no symbols, **Authenticode signing of every first-party binary** (`-Sign`, verified in the build), and a **licensed-obfuscator hook** (`SHOUTECH_OBFUSCATOR_CMD`). A `-Sale` build refuses to proceed without both. Icons/XAML are compiled into the assemblies, not loose files. |

The About window now performs a runtime Windows `WinVerifyTrust` check for the required first-party executable and assemblies (plus the optional device-identity binaries when installed). It requires every checked file to validate and to use the same certificate. A failed or unavailable check is displayed as untrusted; it is not presented as a verified ShouTech publisher. This is a tamper-evidence and provenance check, not a local-administrator-proof barrier. Pinning the approved vendor certificate to the legal publisher remains an owner decision.
| Third-party code | .NET runtime + library DLLs, `runtimes/win-x64/native/e_sqlite3.dll` | Ships as-is with publishers' signatures intact (re-signing would destroy provenance). Non-Windows/native-arch leftovers and all `*.pdb` are stripped by the pack step. |
| Bundled database server | `pgsql/**` (bin/lib/share + license) | Third-party server that reads its own share files; encrypting them would break it. Its license file ships readable, as required. Symbols stripped. |
| .NET host manifests | `ShouTech.ERP.deps.json`, `ShouTech.ERP.runtimeconfig.json` | Read by the native host before any app code runs; they contain no secrets (audited) and cannot be encrypted without a custom host. |
| Legal text | `EULA.txt`, `THIRD-PARTY-NOTICES.txt` | Must stay readable as legal text. |
| License / design / data-exchange files | license envelopes, `.strd/.stid/.stld` designs, branch data exchange, backups | Already encrypted by their own services (AES-256-GCM envelopes/containers; backups password-encrypted). Unchanged by this phase. |
| Runtime state (not installed) | company databases, preferences, DPAPI-protected secret blobs, logs, `installer-language.txt` (language code only) | Live under the per-user app-data folder, outside the program folder. Secrets there are DPAPI-protected, never plaintext. Upgrade/uninstall rules for company data are unchanged. |
| Never ships | `*.pdb`, source (`*.cs`, `*.xaml`, project files), source maps, `dev/**`, `developer-license.dat`, license-creator binaries, `secrets*`, key files (`*.pfx/*.key/*.pem/*.snk`) | Stripped by the pack step; the audit fails the build if any remain. A real secret value in any shipped text file also fails the build — secrets never ship, not even inside the encrypted pack. |

Upgrade rule: the installer deletes legacy plaintext locations
(`cfg/appset.json`, `Resources/Lang|Errors|COA|Currencies`, `dba`,
`docs`, `*.pdb`) before installing, so upgrading an older plaintext
installation cannot leave readable files beside the pack. Company
data is outside the program folder and is never touched by this.
Uninstall removes the pack with the program files as before.

## Why executables cannot be "encrypted files"

A Windows program is loaded by the operating system and the .NET
host directly from its `.exe`/`.dll` images. If those bytes were
encrypted at rest, something on the machine would have to decrypt
them before execution — a custom loader holding the key — and the
decrypted code would then exist in memory and be extractable there.
Every commercial protection scheme for desktop code therefore
combines the same ingredients instead of literal file encryption:

1. **Obfuscation** of the IL (renaming, control-flow and string
   encryption, anti-tamper checks) so decompilation yields
   unreadable code. This is the single biggest code-protection step
   and it requires a licensed commercial obfuscator — none is
   bundled, so the build exposes the hook and `-Sale` fails without
   it rather than pretending.
2. **Authenticode signing** of every first-party binary and the
   installer (tamper evidence, publisher identity, SmartScreen
   reputation). Requires the vendor certificate; `-Sign` signs and
   verifies all first-party binaries, `-Sale` requires it.
3. **Encrypted resources/data** with authenticated encryption —
   implemented here as the pack.
4. **No symbols, no source, no dev artifacts** in the package —
   implemented and audited here.
5. **License enforcement** (dongle/activation) as the commercial
   gate — existing modules, unchanged here.

Patterns considered and rejected, with reasons:

- **Single-file publish**: extracts assemblies to a temp folder at
  runtime (plaintext on disk) and complicates signing/obfuscation.
  Worse protection, not better.
- **Trimming / NativeAOT**: not supported for WPF; would break the
  program.
- **ReadyToRun native images**: IL remains in the image; modest
  benefit, larger package, startup behaviour unproven here. Optional
  future step after Windows proof, not enabled blind.
- **Custom encrypted loader / packer**: the classic malware shape;
  triggers antivirus/SmartScreen, breaks signing and servicing, and
  the key still ships with the loader. Rejected.
- **Per-machine key (DPAPI) for shipped resources**: the installer
  would have to decrypt/re-encrypt per machine and per user, breaks
  repair/upgrade and multi-user installs, and the running program
  still holds the key. The pack key ships split into two XOR shares
  in the binary; see the honest limit below.

## Honest limit of the pack

The program must read its own resources offline, so the decryption
key ships inside the program (split into XOR shares so no single
byte string is the key). The pack therefore gives strong encryption
at rest — installed files reveal neither content nor layout to
inspection, copying, or casual modification, and any edit is
detected — but it is not secrecy against a determined reverse
engineer who extracts the key from the binary. Obfuscation (owed,
licensed tool) raises that cost substantially. No real secret is
ever placed in the pack; the build fails if one is found.

## Build usage

```powershell
# Internal build (pack + audit always run; unsigned, unobfuscated,
# with loud warnings):
powershell -ExecutionPolicy Bypass -File packaging\build-installer.ps1

# Sale build (fails closed without certificate + obfuscator):
$env:SHOUTECH_SIGN_CERT_THUMBPRINT = "<vendor cert thumbprint>"
$env:SHOUTECH_OBFUSCATOR_CMD = "<obfuscator command line; publish folder is appended>"
powershell -ExecutionPolicy Bypass -File packaging\build-installer.ps1 -Sign -Sale
```

`tools/ProtPack` commands (build-time only, never shipped):
`pack <publishDir>`, `verify <publishDir>`, `audit <publishDir>`.

## Owed / not proven here

- **Signing certificate**: purchase/identity validation is an owner
  decision; until then builds are unsigned and SmartScreen will warn.
- **Obfuscator licence + configuration**: choose a commercial .NET
  obfuscator, configure it for WPF (XAML/BAML, reflection, data
  binding, serialization must keep working), wire
  `SHOUTECH_OBFUSCATOR_CMD`, and prove startup on Windows. Until
  then first-party IL is readable by decompilers — stated plainly.
- **Windows proof**: clean install, upgrade over a plaintext
  install (legacy files gone), repair, uninstall, first run in all
  four languages, company creation (packed migrations + COA
  templates), help window, self-check — on a real Windows machine.
  This Linux environment proved the pack/audit/verify pipeline on a
  simulated publish folder, not the installed program.
- **Program-folder ACLs**: default `Program Files` permissions
  (admin write, user read/execute) are relied on; no custom ACL is
  set, because the app and vendor-activation paths must keep working
  for standard users. Revisit only with Windows proof.
- **Key rotation**: changing the pack key means changing the two
  shares in `src/Dom/ProtPack.cs` and repacking; old packs then fail
  closed by design. Rotate if a build's key is ever exposed.
