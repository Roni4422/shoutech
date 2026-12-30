# Functional gaps vs competitors — traceable ledger (2026-12-25)

Stage: functional gaps only. Every gap named in the 2026-12-25 review
was re-verified against the current `reduce-latest-2026-12-04` code
before any verdict below; the review lagged parallel work in several
places. Benchmarks (Al-Ameen, Phenix v10, ERPNext, Odoo, MS Dynamics)
are functional reference only — ShouTech keeps its own identity, no
copied windows or text.

Status key: **Done now** = built completely in this stage.
**Already present** = verified in code with evidence.
**Remaining** = not built; priority and sale-blocker judgement given.
A "sale blocker" means a general ERP buyer would reasonably refuse
the product without it; vertical modules (restaurant, mobile shop)
block only that vertical's sale, not the general ERP.

## Built in this stage

| Gap | Status | Evidence |
|---|---|---|
| Glossary (Phenix terminology dictionary) | **Done now** | New `GlossaryWin` (`app/Views/GlossWin.cs`): 42 accounting/inventory/sales/purchase/POS/manufacturing terms with plain definitions, multi-part any-order search, Close-only reference window like Help. Term text lives only in the four catalogs (`Glossary.Terms.*` in En/Ar/Fr/Tr.json; Arabic only in Ar.json), re-rendered live on language switch. Ribbon: Help tab → Glossary (`Help.Glossary`, routed in `RibbonNav`), permission `HELP.VIEW`, F1 opens the manual Glossary section. Guard: `tests/Kern.Tests/GlossT.cs` proves window ids == catalog ids in all four languages, non-empty, Western digits, routed. Not a sale blocker; closes a named Phenix gap cheaply and completely. |
| Email/SMS/WhatsApp sending | **Done now** | Migration 213 (SQLite+PostgreSQL): `msg_settings` (SMTP host/port/TLS/user/from, SMS/WhatsApp provider endpoint + auth header + payload template, support email, installment alert channel/days, max attempts — every field consumed in `MsgSvc`), secret **references** only (values DPAPI-protected on device or `SHOUTECH_MSG_SECRET_<REF>` env for svc; never in DB/logs), `msg_audit`, WHATSAPP channel + template/source/attachment columns on the existing `outbound_messages` queue. `MsgWin` (Tools ribbon): settings, secret storage, per-channel configured/not-configured state, test send, send document, installment alerts, queue with retry/send-now; permissions `MSG.VIEW/MANAGE/SEND` seeded. Dispatcher with claim, exponential backoff, numbered localized errors MSG-8801..8807, offline queueing; app loop + svc worker (`svc/OutMWr.cs`) so sending continues with the app closed. Templates Invoice/Voucher/InstallmentDue/ReportReady/SupportTicket/Test in en/ar/fr/tr catalogs. Consumers wired: scheduled-report approve queues delivery with attachment (refuses when unconfigured), support tickets queue to the support desk when configured (local register otherwise, stated in-window), installment due alerts (optional channel, deduped), invoice/voucher send-to-party from DocSearchWin/MsgWin. Proof: `MsgT` fake-transport queue/retry/template/permission/catalog guards. **Not yet proven live**: no real SMTP/SMS/WhatsApp provider has been configured and tested on Windows — Man must configure a real provider and send a test message before claiming live sending. |

## Already present (review lagged parallel work)

| Gap | Verdict | Evidence |
|---|---|---|
| Permission templates (Phenix) | Already present | `PermTplWin` (731 lines) + `PermTplSvc`: list/create/edit templates, grants, assigned users, system vs company templates, permission `PermissionTemplatesManage`; ribbon OtherTools → Permission Templates. |
| Document audit (Phenix) | Already present | `sau_document_events` (migration 103, hash-chained 179) written inside the caller's transaction at posting/reversal/allocation/denial seams (`DocEvents`); per-document viewer in `DocSearchWin`; `ActivityLogWin` shows security + journal audit with chain verification. |
| Loyalty points as payment (Phenix, "not proven linked") | Already present and proven | Points is a real POS tender (`PosTenderTypes.Points`, migration 136): redeem/earn inside the sale transaction (`InvRepo` loyalty entries `PosRedeem`/`PosEarn`, balance update, insufficient-balance block), points refund on returns, Z-report earned/redeemed totals. Proof: `PosBdT.SplitSale_PointsRedeemAndEarn_InsideSplit`, `PointsTenderSettlesLikeCollectedMoney`, `DefSvT.Loyalty_EarnRedeem_AndInsufficientBalanceBlocked`. |
| Delivery/driver family + driver cash closing (Phenix) | Already present | Drivers definition set + card, delivery requests with assign/status/proof-of-delivery (received-by, signature, vehicle defaulted from driver card), `DeliveryDeskWin`, `CloseDriverCashAsync` settlement (collected − fees = net, Closed) in `DefRp`; ribbon Driver Card / Delivery Prices / Pickup Requests / Close Driver Cash. |
| Manufacturing reposting (Phenix) | Already present | `RepostWin` covers sales, purchase **and manufacturing orders** (ribbon Manufacturing → Repost opens on mfg): stored vs recomputed totals, apply in one transaction with audit record, no-op detection. |
| Automatic report options (Phenix) | Already present; send phase built now | `RptSch` + `RptSchWin` (migration 158): recurring schedules, period modes, formats, run log with missed-run catch-up, generated files into a held outbox with preview/approve/reject and audit. Approving now queues email delivery with the file attached via messaging (migration 213); approval refuses when email is unconfigured. |
| In-app support | Already present; outbound built now | `SupportWin` (Support + Suggestions modes) persists real `support_tickets` rows with numbers/status via OperationsService and lists them. With messaging email + support address configured, tickets also queue to the support desk; otherwise they stay in the local register and the window says so. |
| Data replication | Present; operational proof still owed | Branch sync client + central receiver on the main-branch device (`svc/SyncApi.cs`: `/sync/pos`, `/sync/master`, `/sync/report`, per-branch keys, HMAC/idempotency migration 204, VPN + public-HTTPS routes with public-port warning), down-sync, consolidated report; tests `PosSyncT`, `ReplT`. Remaining proof is operational, not code: real-certificate two-branch run on Windows (already on the readiness list). Not a code gap; do not claim proven until that run. |
| Manufacturing cost/capability reports | Mostly present | `Rpt` queries: order costs, variance (actual vs standard), operations (job cards/work centers), feasibility; windows `MfgOpsRptWin`, `MfgFeasibilityWin`, job cards + work centers. Remaining partial: no capacity-load-over-time (finite scheduling) report — see Remaining. |

## Remaining (not built in this stage — no placeholders)

| # | Gap | Priority | Sale blocker for a general ERP? | Why / next step |
|---|---|---|---|---|
| 1 | Email/SMS/WhatsApp sending | — | Was yes; **closed in this stage** (see Built) | Remaining proof is operational only: configure a real SMTP/SMS/WhatsApp provider on Windows and send live test messages. No code gap remains for the general case; provider-specific quirks (e.g. WhatsApp template-message approval rules of a chosen provider) belong to provider onboarding. |
| 2 | Remote approvals outside LAN | Medium-high | No for LAN/on-prem buyers; yes for multi-branch owners who approve from home | Approval engine is complete locally (`ApprWin`/`ApprSvc`: policies, tiers, delegation, expiry). Remote needs the sync receiver or a small approval API with the same per-branch keys — design exists in branch-sync work; build after messaging or with it. |
| 3 | Server job scheduling | Medium | No | Pieces exist (svc outbox + sync workers, in-app `RptSch`, recurring documents `RecurService`) but no general server-side scheduler running while the desktop app is closed. Move report/recurring generation into `svc` as hosted jobs. |
| 4 | Workshop / maintenance orders | Medium | No (vertical: workshops, service centers) | Adjacent pieces exist (CRM service requests, warranty claims, manufacturing job cards) but no repair-order document with device intake, parts+labor lines, technician assignment and invoicing. A real vertical module; build as its own stage. |
| 5 | Distribution routes / visits / loading | Medium | No (vertical: distribution/van sales) | Route definition exists (`device_routes`: device, rep, area, weekday, visit order, party) but no visit execution, van loading/return, or route settlement document. Own stage, tied to handheld sync. |
| 6 | Restaurant POS | Medium | No (vertical: restaurants/cafes) | Retail POS is complete; no tables, kitchen orders, modifiers, split-by-seat. Own vertical stage on top of POS posting. |
| 7 | Mobile-shop POS Pro | Low-medium | No (vertical: phone shops) | Serial/IMEI tracking exists generally (batch/serial capture at posting, warranty per serial); missing is the phone-shop bundle (IMEI lifecycle, trade-in, installments at POS). Installments exist outside POS. Own small vertical stage. |
| 8 | Shopify / WooCommerce | Medium | No for offline-first buyers; yes for e-commerce sellers | No connector at all. Needs store credentials + product/order/stock sync design; webhook outbox is the natural transport. |
| 9 | External payment devices | Medium | No where cash/transfer dominates; yes for card-heavy retail | Card tender + commission + GL routing exist, but no terminal integration (amount push, approval capture). Depends on the terminal vendor/protocol Man chooses. |
| 10 | Manufacturing capacity-load report | Low | No | Costs/variance/operations/feasibility reports exist; finite capacity load by work center over time does not. Small report stage. |

## Judgement for the end-of-2026 deadline

Messaging (#1) is now built, which also releases scheduled-report
delivery and in-app support sending; its remaining proof is a live
provider test on Windows, not code. None of the other remaining
items blocks selling ShouTech as a general accounting/inventory/POS
ERP to its core buyers. The vertical modules
(restaurant, distribution, workshop, mobile-shop) should be sold as
later add-ons, not allowed to delay the general release or the
27 December testing end. This ledger is the traceable list: future
stages close items against these same names and update this file.
