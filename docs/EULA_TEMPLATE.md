# ShouTech ERP — EULA drafting template and decision register

> **Status:** comprehensive Arabic + English **draft**, not legal
> advice and not approved for customer sale. The single canonical
> operative draft is `pkg/EULA.txt`; the installer license page
> and the in-program About → License agreement window both use that
> same shipped file, so the texts cannot diverge. This document is
> the audit/decision register for completing it. A customer installer
> build fails while any bracketed item remains in `pkg/EULA.txt`
> (`-AllowTemplateEula` is internal-test only).

## What was audited (2026-12-10)

- Previous `pkg/EULA.txt`: 12 sections, fuller Arabic than this
  file's old text, but generic telemetry wording, trial length not
  stated, weak post-termination data wording, and missing definitions,
  metrics, audit/true-up, fees/refunds, confidentiality/privacy,
  IP-claim remedy, third-party schedule, partner authority,
  assignment, force majeure, notices, amendments, export/sanctions,
  limitation period and prevailing-language mechanics.
- Previous `docs/EULA_TEMPLATE.md`: English 12 sections with only an
  Arabic summary — not a co-official Arabic text. Replaced by this
  register plus the canonical bilingual draft.
- Installer: Inno Setup `LicenseFile=EULA.txt` showed the text and
  disabled Next until “I accept” was selected, but Accept could be
  selected without scrolling. Fixed in this phase (below).
- About window: no EULA view existed before this phase's first step,
  which opened the file externally. Replaced by an internal
  scroll-gated viewer (below).
- Actual product behavior the draft is aligned to: dongle / signed
  license file / hardware-bound activation / online / trial chain;
  demo 50 entries or invoices, display only, then view-only with data; signed demo/activation record remains after uninstall (ProgramData/registry/app data, hashed fingerprint), reinstall detected and stopped until activation
  preserved; check-in inert until a vendor server is configured and
  offline use under a valid local license; check-in categories as
  listed in draft §10 (including company contact/tax details and
  user name/e-mail/roles for seat comparison — the old “general
  information” wording understated this); daily encrypted backup
  package, at most three vendor copies, readable manifest metadata,
  no receiving server yet; device-identity agent excluded from
  customer packages by default; local AI analysis with proposals that
  require approval and do not auto-post; scheduled reports to a held
  outbox only, no external sending; support terms still undecided.
- Root `LICENSE.txt` is an Apache License 2.0 text. If it is meant to
  apply to ShouTech itself it conflicts with a proprietary EULA; if
  it is a leftover or a third-party license it must be identified as
  such. **Not changed** — owner/lawyer decision below. It is now
  verified excluded from the customer package (default item
  inclusion off, no publish copy, installer ships only the publish
  folder; guarded by `tests/Kern.Tests/CfgNotT.cs`), so customers
  never receive it as the product license. The §19 notices schedule
  now exists as shipped `pkg/THIRD-PARTY-NOTICES.txt`
  (resolved package inventory + MIT/Apache-2.0/PostgreSQL texts,
  runtime, SQLite, bundled PostgreSQL); lawyer to confirm it
  satisfies §19 before sale. Shipped configuration was also made
  truthful in the same pass: version 10.6.0 everywhere, dead
  dongle/license/internet requirement flags, telemetry endpoint,
  auto-update and Ollama/local-LLM settings removed (no consumers;
  entitlement chain and empty activation server are the real
  gates), and unverified website/support/company identifiers
  blanked so no external service or legal entity is promised.
- Configured publisher/website/support values in the app are not
  treated as verified legal-entity or contact facts for the EULA.

## Professional-pattern comparison (structure only, no text copied)

Public professional ERP/software terms were compared for structure:
layered documents (master terms + order/certificate + support terms
+ privacy/data terms with precedence), precise license metrics and
counting rules, activation/audit/true-up pairing, restrictions,
data-ownership separation, specific telemetry/privacy disclosure,
defined support/update scope, bounded warranty remedy, liability cap
with carve-outs, IP-claim remedy, termination separated from
accounting-data access, governing law/language, and boilerplate
(assignment, notices, amendments, severability, force majeure,
export). Short regional desktop EULAs were noted as weaker on
metrics, telemetry/privacy, liability and data-exit. The draft
follows the layered, explicit pattern in original ShouTech wording.

## Scroll-to-bottom acceptance (owner directive 2026-12-10)

- **Installer** (`pkg/ShouTech.iss`): the “I accept” radio is
  disabled when the license page is shown and is enabled only after
  the license memo's vertical scroll position reaches the bottom
  (polled via the Windows scroll-info API while the page is active;
  keyboard, mouse wheel, scrollbar drag and touch all move the same
  scroll position). If the whole text fits without scrolling, Accept
  enables immediately. Once reached, the gate latches so scrolling
  back up does not trap the user. Next is also guarded: it refuses
  to leave the license page until the bottom was reached and Accept
  is selected. A localized hint (English/Arabic/French/Turkish)
  states that Accept enables after scrolling to the end.
- **Silent install:** `/SILENT` / `/VERYSILENT` no longer imply
  acceptance. Silent installation is refused unless the deployer
  passes the explicit `/ACCEPTEULA` switch, which records the
  deployer's assertion of authority (draft §1). Owner/lawyer to
  confirm this deployment policy.
- **In program** (About → License agreement): internal viewer shows
  the same shipped `EULA.txt` (Arabic half first in Arabic UI),
  read-only and keyboard/screen-reader reachable. **Agree** is
  disabled until the text is scrolled to the bottom (or fits
  entirely), then latches enabled. Agreeing records the SHA-256 of
  the exact text and the time in user preferences and writes a
  security-audit event with company/user; it does not create a new
  license or change entitlement. Missing file: Agree stays disabled
  and a localized repair/support message is shown.
- Windows proof still owed: installer compile/run, scroll gate with
  mouse/keyboard/touch, Arabic RTL installer, high-DPI/resize,
  screen reader, silent refusal and `/ACCEPTEULA` path, and the
  in-program viewer in Arabic/English. Linux build/tests cannot
  prove Inno Setup or WPF behavior.

## Decisions for Man / lawyer (clear choices)

1. **Vendor identity:** legal name, form, registration, address,
   notice e-mail, website/support contacts.
2. **Governing law/forum/language:** jurisdiction; courts or
   arbitration; venue; proceedings language; Arabic or English
   prevailing; limitation period; whether French/Turkish EULA texts
   are required before selling in those languages.
3. **License model/metrics:** perpetual vs subscription by edition;
   named vs concurrent users; companies/databases; devices/POS/
   branches; affiliates/external accountants/contractors;
   backup/test/disaster-recovery installations; module bundles.
4. **Activation:** standard binding (dongle / license file /
   hardware / online); reinstall, hardware-change, virtualization
   and transfer policy; lost/damaged dongle replacement and fees;
   grace periods.
5. **Demo:** 50 entries or invoices confirmed by owner 2026-12-30 (replaces 15/100), production-use
   rule, and whether trial check-in/backup upload applies once a
   server exists.
6. **Telemetry/backup:** license condition vs opt-in per market;
   exact categories; hosting country/subprocessors; retention and
   deletion (including after termination); access controls; breach
   notice; data-subject rights; backup key holder and recovery
   consequence; signed-verdict notice/cure/appeal; future
   device-identity agent enablement.
7. **Support/updates:** period, hours, channels, response targets,
   scope/exclusions, update vs upgrade inclusion, end-of-life
   notice/assistance, renewal pricing.
8. **Warranty/refunds:** warranty period and remedy; return/
   satisfaction window; which implementation/training/support/
   dongle/activation fees are non-refundable.
9. **Liability/IP:** cap basis/amount and carve-outs; IP defence/
   fix/replace/refund scope; Licensee indemnity limits.
10. **Termination/data exit:** cure period; immediate-suspension
    grounds; prepaid refunds by fault; read-only/export period;
    post-termination copies; dongle/activation return.
11. **Audit/true-up:** notice, frequency, confidentiality limits,
    true-up price basis, audit-cost threshold.
12. **Commercial boilerplate:** fees/taxes/late payment/suspension/
    price changes; assignment/change of control; partner/reseller
    authority, support and data access; amendment rule protecting
    paid perpetual rights; electronic-notice rule.
13. **Root `LICENSE.txt` (Apache 2.0):** confirm whether it applies
    to the source repository, is a third-party license, or is a
    leftover to be replaced. (Customer-package exclusion and the
    shipped third-party notices schedule are done; see audit note
    above. Lawyer confirms §19 sufficiency.)
14. **Silent deployment:** confirm refusal without `/ACCEPTEULA`
    and what acceptance evidence enterprise deployments must keep.
15. **Lawyer review:** approve the completed Arabic + English text
    in Man's jurisdiction and each sales jurisdiction before any
    customer build; remove the draft banner only in that approved
    text.

## Competitor-name audit of shipped text (owner directive 2026-12-10)

Scope: EULA first, then shipped/user-visible text — language and
error catalogs, shipped configuration, installer script/text, the
bundled user guide/quick start, and user-visible string literals.
Removed/replaced in shipped text:

- Bundled user guide help-governance line naming a compared program
  → generic “proprietary third-party text or screenshots”.
- Disabled accounting-export provider/endpoint in shipped
  configuration naming a compared program → blank (disabled, no
  consumer reads it).
- Quality-alert error message naming a compared program's rule →
  “the ShouTech rule”.
- Barcode-designer font list entry named after a compared program →
  removed from the offered fonts.

Kept deliberately, reported here rather than falsified:

- Spreadsheet/operating-system interoperability names in user text
  (export/import formats, printer/OS references, official learning
  links in the guide): these describe real file formats, the host
  platform and external references; renaming them to ShouTech would
  be false. Owner may still direct plainer wording (for example
  “spreadsheet (.xlsx)”) as a separate wording pass.
- Third-party component licenses/notices and platform/library
  identifiers required for attribution or function.
- Internal research/comparison documents under `docs/` (93 files
  mention compared programs) and source-code/migration comments:
  not user-visible shipped text. Migration comments in particular
  must not be edited — applied migrations are checksum-protected
  history. If Man wants source comments cleaned too, that is a
  separate large pass excluding migrations.

Regression guard: `tests/Kern.Tests/EulaT.cs` fails if compared-
program names return to the shipped text set above, if the Arabic/
English section structure diverges, or if the installer scroll-gate
contract is removed.
