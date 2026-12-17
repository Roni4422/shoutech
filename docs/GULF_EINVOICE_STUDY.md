# Gulf e-invoicing study — Saudi ZATCA + UAE, and central tax-system governance

Date: 2026-12-01. Branch: `feat/gulf-einvoicing` (from `reduce`).
Scope per Man's directives: generic per-company templates/systems for
tax/VAT/ZATCA/UAE (not tied to one company), chosen in Tools → Tax
System from the multi-tax systems, governing every window that touches
tax. Sandbox-first; no live submission; no taxpayer credentials in
source.

## Comparison first (benchmarks)

| Benchmark | E-invoicing / tax-system pattern | What ShouTech adopts |
|---|---|---|
| Phenix ERP v10 | Markets ZATCA e-invoicing as a headline feature (Man-supplied evidence, 2026-12-01); invoices/vouchers modelled on Phenix in ShouTech already | ZATCA as a first-class, visible capability on the invoice window (status + send action), not a hidden export |
| Al-Ameen V10 | Country tax definitions maintained centrally; invoices read the company tax setup | One central tax-system choice (Tools → Tax System) that every window reads; no per-window rate tables |
| ERPNext | Country localizations as installable packs (e.g. Saudi ZATCA integration) with per-company settings | Country packs in the existing multi-tax programs (KSA/UAE packs) + per-company e-invoice template settings |
| Odoo | Localization modules per country; e-invoicing configured per company | Same: the chosen tax program's country drives the e-invoice format; each company fills its own VAT/onboarding |

Chosen design: reuse the existing multi-tax programs as the tax
systems. The company's chosen system (the default program) governs
sales/purchase invoices, returns, POS, orders/quotations, posting GL
splits, the tax register and tax reports. E-invoicing is a template
attached to the KSA/UAE systems: each company enables it with its own
VAT registration, structured address and onboarding credentials held
in secure storage, never in source or the database.

## Saudi Arabia — ZATCA Fatoora (primary sources)

Sources (accessed 2026-12-01):

- Electronic Invoice XML Implementation Standard v1.2, 2023-05-19 —
  `https://zatca.gov.sa/ar/E-Invoicing/SystemsDevelopers/Documents/20230519_ZATCA_Electronic_Invoice_XML_Implementation_Standard_%20vF.pdf`
- Security Features Implementation Standards v1.1, 2022-06-24
- E-invoicing Detailed Technical Guidelines v2, Nov 2022; Detailed
  Guidelines for E Invoicing v2, May 2023
- FATOORA Portal User Manual v3, May 2023; Developer Portal Manual
  v3, Nov 2022; SDK download page; Wave 24/25 announcements

Facts coded against:

- Phase 2 documents are UBL 2.1 `Invoice` XML for all types, EN
  16931-based with KSA rules overriding. Type codes: 388 invoice,
  381 credit note; subtype from `InvoiceTypeCode/@name`: `0100000`
  standard, `0200000` simplified. Credit notes follow the original
  invoice's subtype, must reference it (BT-25) and state a reason
  (KSA-10, carried in `cac:PaymentMeans/cbc:InstructionNote`).
- Standard vs simplified: standard when the buyer is a business
  (valid VAT number or commercial registration). Simplified documents
  carry no buyer postal address.
- Seller: name, VAT (15 digits, starts/ends with 3), seller ID
  (BT-29, scheme CRN), structured address (street, 4-digit building,
  district, city, 5-digit postal code, country). Standard buyer:
  name + address; SA buyers need building/postal/district too.
- Totals: BT-109/110/112/115 with at least one VAT breakdown;
  classes restricted to S/Z/E/O with VATEX-SA-* exemption reasons
  for E/Z/O. The exact VATEX-SA code mapping is **unverified** from
  primary sources, so zero-rated Saudi lines are refused locally
  with a clear validation detail instead of emitting an invented
  code (go-live limitation, below).
- KSA technical fields: ICV (digits), PIH (previous invoice hash;
  first = base64 SHA-256 of `"0"`), hash = SHA-256 base64 of the
  C14N-1.1 canonicalized invoice with UBLExtensions, `cac:Signature`
  and the QR reference removed. One ICV/PIH sequence per EGS across
  standard + simplified.
- QR: TLV tags 1–5 (seller, VAT, timestamp, total with VAT, VAT
  amount); phase-2 tags 6 hash, 7 signature, 8 public key, 9 CA
  signature over the stamp public key (simplified only). Tag 9 is
  the certificate's signature value from its DER encoding.
- Signing: ECDSA (secp256k1 per the operational guidance; the
  illustrative certificate profile says P-256 — **unverified**
  conflict, CP/CPS not published in the sources reviewed). XAdES
  B-B enveloped signature: SignedInfo with two references (invoice
  data, SignedProperties), SigningTime, SigningCertificate,
  DataObjectFormat `text/xml`. SignaturePolicyIdentifier exact value
  **unverified** — omitted rather than invented.
- Stamping: simplified documents are stamped by the taxpayer's EGS;
  standard documents are stamped by ZATCA during clearance, so
  ShouTech submits standard invoices as generated and signs only
  simplified ones before reporting.
- APIs (Basic auth CSID:secret, `Accept-Version: V2`): production
  `https://gw-fatoora.zatca.gov.sa/e-invoicing/core/...`, simulation
  under `/e-invoicing/simulation/...`; clearance
  `/invoices/clearance/single`, reporting
  `/invoices/reporting/single`, compliance `/compliance`,
  production CSID `/production/csids`. The developer-portal gateway
  base URL and the exact current request/response JSON field names
  (including any `Clearance-Status` header) are **unverified** from
  the official PDFs; responses are parsed defensively and no
  unverified header is sent.
- Onboarding: Fatoora portal OTP → compliance CSID (CSR + OTP) →
  compliance checks → production CSID. CSR subject: CN = asset
  tracking number, organizationIdentifier = VAT, OU = branch, O =
  legal name, C = SA; template `ZATCA-Code-Signing` (simulation:
  `PREZATCACode-Signing`). The EGS-serial / invoice-type / location /
  industry CSR fields' exact encoding is **unverified**; the asset
  serial rides in the CN. Private keys and CSIDs live only in the
  DPAPI secret store.
- Waves: Wave 24 integrated by 30 Jun 2026; Wave 25 (announced
  24 Jul 2026) by 1 Feb 2027.

## UAE — Peppol PINT-AE (primary sources)

Sources (accessed 2026-12-01):

- MoF Electronic Invoicing Guidelines V2.1 (25 Nov 2026) —
  `https://mof.gov.ae/wp-content/uploads/2026/06/UAE-Electronic-Invoicing-Guidelines_V-1.1-01June2026.pdf`
- MoF Mandatory Field Requirements V1.1 (28 Oct 2026) —
  `https://mof.gov.ae/wp-content/uploads/2026/10/UAE-Electronic-Invoice-Mandatory-Field-Requirements.pdf`
- FTA e-invoicing page — `https://tax.gov.ae/en/taxes/Vat/uae.einvoicing.aspx`
- Ministerial Decisions 243/2025, 244/2025 (as amended)

Facts coded against:

- Mandatory phases: revenue ≥ AED 50M by 1 Jan 2027; below that by
  1 Jul 2027; government by 1 Oct 2027. B2C out of scope until a
  ministerial decision. Pilot/voluntary from 1 Jul 2026.
- Format: structured XML, Peppol PINT-AE. CustomizationID
  `urn:peppol:pint:billing-1@ae-1`, ProfileID
  `urn:peppol:bis:billing`. Tax Invoice type 380 (seller
  VAT-registered with taxable supplies); Commercial Invoice 480
  otherwise. Transaction type code BTAE-02 (8 flags, all zero for an
  ordinary domestic supply). Participant ID = scheme `0235` +
  10-digit TIN (first 10 digits of the 15-digit TRN); predefined
  buyer endpoint `0235:9900000098` when the buyer has none.
- Transmission is only through accredited service providers (ASPs)
  in the 5-corner Peppol model — there is no direct business-to-FTA
  submission and no QR/barcode or document signature. ShouTech
  therefore generates, validates and stores the PINT-AE document;
  sending it through the company's ASP is the company's onboarding
  step. Corrections are by credit note.
- **Unverified** from the MoF texts reviewed: PINT-AE release number
  and direct XSD/schematron URLs, the exact PINT-AE credit-note type
  code mapping (381 used, the UBL/Peppol credit-note code), and the
  legal-registration identifier scheme mapping.

## What was built

- Migration 142 (both dialects): `einvoice_config` (per-company
  template: country SA/AE, VAT/TRN, legal name, structured seller
  address, environment sandbox/simulation/production, enabled, CSID
  status, cert reference only), `einvoice_chain` (Saudi ICV/PIH),
  `einvoice_submissions` (one stored record per generation/submission
  with XML, hash, QR, status, HTTP status, authority response).
- Migration 143 (both dialects): `party_addresses.building_no` +
  `district`, so standard Saudi buyers can carry the structured
  address ZATCA requires; entity + repository round-trip included.
- `EinvXml`: Saudi UBL generation (388/381, subtype by business
  buyer, credit-note subtype inherited from the original, billing
  reference + reason, ICV/PIH, delivery date, payment means subset),
  UAE PINT-AE generation (380/480, due date, 0235 endpoints),
  totals reconciliation against the stored posted totals, local
  validation, ZATCA hash, QR TLV (tag 9 = certificate signature,
  simplified only), ECDSA signing with XAdES SignedProperties.
- `EinvSvc`: config load/save, per-document country from the
  document's tax system, generation from real posted sales
  invoices/returns (chain advanced in the same transaction; invalid
  generations still stored, then the first cataloged issue is
  thrown), duplicate cleared/reported refusal, Saudi submission
  (standard → clearance as generated; simplified → sign + report),
  onboarding CSR + compliance/production CSID seams with defensive
  response parsing, DPAPI secret store (keys/CSIDs never in DB or
  source). Error codes EIN-9001…9012 in all four languages.
- Invoice window: e-invoice status beside the document status and a
  send action for sales invoices/returns; onboarding/signing
  refusals shown as information with the cataloged message.
- Tools → Tax System opens Tax Programs: choose the company system
  (country packs incl. KSA/ZATCA and UAE; the Default program is the
  company system the invoice tax field defaults to) and, for SA/AE
  systems, enable/configure the e-invoicing template (VAT/TRN, legal
  name, structured address, environment, CSID status).

## Central tax-system governance (coverage)

The chosen system is the default tax program; `TaxSvc` resolves
rates/codes inside a named system or the company default, material
tax codes resolve inside the document's system, and repositories
normalize every document's program + line codes at save/posting
(returns inherit the original invoice's system and line codes).

| Window / path | Follows the chosen system | Proven how |
|---|---|---|
| InvoiceWin (sales/purchase invoices, returns, stock docs) | Tax field defaults to company system; switching re-resolves line codes/rates in the new system; material fill sets code+rate+mode | Code + TaxProgHarness C/D; EinvHarness |
| InvRepo SaveDraft/Post (all invoice kinds) | Program normalized (return → original's system; empty → company default); taxed lines must carry a code of that system; GL tax legs rule → program → generic; register rows program-stamped with the real journal number | TaxProgHarness B–F; EinvHarness |
| SalesReturnWin / PurchaseReturnWin / SrtRepo (RMA) | Stamp the original invoice's tax program + line codes | Code; InvRepo normalization backstop |
| POS (PosWin, PosPosting, PosReturnWin, PosRepository) | Cart lines resolve code/rate/mode in the company system (inclusive handled); sale doc stamped with program; returns copy original program + line codes; exchange sale uses current system | Code; EinvHarness POS-path check |
| OrdWin (orders, quotations, supplier invoices) | Document program = company default or snapshot's; lines carry codes; supplier-invoice capture resolves codes in the order's program | Code |
| OrderDocumentRepository (chain: receipts, invoices, returns, PO amendments) | Drafts normalized to an active system; conversions carry the source program; register + GL tax legs written for sales and purchases with program accounts and real journal numbers | Code; harness chain checks |
| CommercialDocumentRepository (sales documents) | Same normalization; posting writes OUTPUT register + GL groups; legacy empty program resolves to company default | Code |
| SalesChainService (conversions, consolidation) | Lines copy tax codes; consolidated invoice refuses mixed tax systems | Code |
| OrderService / SupplierQuotationEntryWin | Quotation drafts carry the RFQ's tax system; lines resolve codes by rate in it | Code |
| CrmOppWin / CrmRepository (opportunity → quotation) | New items default to the company system's rate; quotation creation stamps program + line codes, refusing rates with no code in the system | Code |
| Vouchers (CshWin, JrnWin, PayRecWin, ChqWin) | Compute no tax — they settle posted documents or post manual GL lines, so they cannot bypass the tax system; invoice posting remains the tax-register source | Code inspection (no tax-rate/code computation found) |
| Tax reports (TaxReportingSvc, TaxReportWin) | Period/register reports group by the register's program code, which posting now stamps correctly on every path | TaxProgHarness F |

## Proof and limits

- `tools/EinvHarness` proves, on template data clearly marked as
  template: Saudi standard + simplified generation and local
  validation, ICV/PIH chain advance, hash stability, QR payload,
  submission through a fake transport with a template certificate
  (everything up to the sandbox call), duplicate refusal, credit-note
  inheritance, invalid-configuration refusal with a stored record,
  UAE 380/480 generation + validation, and the tax-system coverage
  paths (per-document choice, return inheritance, POS stamp).
- A real ZATCA sandbox clearance still needs a real company's
  onboarding: Fatoora portal OTP, compliance CSID, compliance
  checks, production CSID. No sandbox call with real credentials was
  made; no live submission exists in this build.

## Go-live checklist for a real company

1. Tools → Tax System: pick the KSA or UAE system as the company
   default; review the pack's starter rates (locked until reviewed).
2. Fill the e-invoicing template: VAT/TRN, legal name, structured
   address (building 4 digits, postal 5 digits for Saudi).
3. Ensure the company card carries its commercial registration and
   each standard buyer carries VAT/CR + structured address
   (building/district on the party address).
4. Saudi onboarding: Fatoora OTP → CSR (built by the app; private
   key stays in secure storage) → compliance CSID → compliance
   checks → production CSID; then set environment to production.
5. UAE: appoint an ASP via EmaraTax and exchange the generated
   PINT-AE documents through it; collect buyer participant IDs.
6. Zero-rated Saudi supplies: agree the VATEX-SA exemption-reason
   mapping from the current ZATCA data dictionary before issuing
   zero-rated e-invoices (currently refused locally with a clear
   message).
