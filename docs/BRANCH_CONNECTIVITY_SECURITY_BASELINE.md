# ShouTech branch connectivity and server security baseline

Status: implementation and deployment gate, 2026-12-27.

## Scope and safety

This baseline separates application behavior from host configuration. Repository changes can provide repeatable checks and operator scripts, but they do not change a customer's Windows Server, VPN appliance, router, or PostgreSQL host. Run the hardening script only during an approved maintenance window, from an elevated PowerShell session, after reviewing its dry-run output and supplying the actual private/VPN CIDR ranges. Do not use public Internet ranges or broad tokens such as Any or LocalSubnet.

The script saves firewall, SMB server/client, and share configuration snapshots before applying changes. It deliberately makes PostgreSQL inbound access local-only unless explicit remote VPN ranges are provided.

## Current code audit

- app/Views/PosSyncWin.cs is an outbound notification outbox viewer. It reads and retries outbound_messages; it is not a branch database replication engine.
- No branch-to-branch replication protocol, durable cross-branch change journal, conflict resolver, or end-to-end synchronization acceptance test was located in the audited source tree.
- Therefore, offline-first operation at each site must not be marketed as cross-branch synchronization until the replication workstream below is implemented and tested.
- The current security documentation records application authentication and backup controls, but it does not establish that the Windows host's SMB, firewall, VPN, or PostgreSQL listener are hardened.

## Required topology

1. Each branch operates against its own local company database. Sales, receipts, inventory posting, and normal ERP workflows must continue when the WAN/VPN is unavailable.
2. PostgreSQL must bind only to loopback or the private VPN interface. Never publish TCP 5432 to the public Internet.
3. Branch-to-branch transport uses a site-to-site VPN or individually authenticated device tunnels. Use unique credentials/certificates per branch and per administrator, MFA for interactive access, rotation/revocation, and logged access. A shared pre-shared key alone is not sufficient.
4. SMB is not the replication protocol. Use it only for explicitly approved file shares, encrypted in transit, and restricted to the branch/VPN address ranges.
5. Backups are encrypted, stored separately from the production host, and restoration is rehearsed.

## Windows SMB baseline

tools/security/Set-BranchServerHardening.ps1 provides a dry-run-first hardening action:

- Disable SMBv1 and retain SMB2/3.
- Require SMB signing on the server and client.
- Enable SMB encryption on the server and each non-special share.
- Restrict enabled inbound TCP 445 rules to the explicit approved remote addresses.
- Save firewall and SMB configuration snapshots before mutation.

Example dry run (replace the sample range with the actual VPN subnet):

    .\tools\security\Set-BranchServerHardening.ps1 -AllowedSmbRemoteAddress @("10.40.0.0/24")

Apply only after confirming the actual VPN subnet and change window:

    .\tools\security\Set-BranchServerHardening.ps1 -AllowedSmbRemoteAddress @("10.40.0.0/24") -AllowedPostgresRemoteAddress @("10.40.0.0/24") -Apply

If PostgreSQL should be local-only, omit AllowedPostgresRemoteAddress; the script disables enabled inbound rules for its configured port. Review existing custom firewall rules and endpoint-security policy first. A restart or client compatibility change may be required by the Windows/SMB environment.

## PostgreSQL baseline

Apply on the PostgreSQL host after confirming the VPN interface and certificate paths:

- listen_addresses must name only localhost and/or the private VPN interface address; never * on an Internet-reachable host.
- Enable TLS with a server certificate and private key protected by operating-system permissions.
- Use hostssl rules in pg_hba.conf, scoped to the actual VPN CIDR, database, and dedicated least-privilege application role.
- Prefer scram-sha-256; remove broad trust, 0.0.0.0/0, and ::/0 rules.
- Restrict the host firewall to the same VPN CIDR and TCP port.
- Rotate database credentials and store them outside the repository, using DPAPI/secret storage or protected environment injection.
- Keep PostgreSQL service administration separate from the ShouTech application login.

Example shape only; replace placeholders with real values and validate with the PostgreSQL version in use:

    # postgresql.conf
    listen_addresses = '127.0.0.1,10.40.0.10'
    ssl = on
    password_encryption = 'scram-sha-256'

    # pg_hba.conf
    hostssl  shoutech_company  shoutech_app  10.40.0.0/24  scram-sha-256

Do not copy the example addresses blindly. A hostssl rule is not a substitute for a firewall rule.

## VPN identity and access

- Separate identity for each branch tunnel; do not reuse employee credentials as tunnel credentials.
- Prefer certificate/device identity plus MFA for interactive remote administration.
- Use unique high-entropy tunnel secrets if the selected VPN protocol requires a PSK; store them in a secret manager, rotate them, and document revocation.
- Restrict routes to the required private subnets and ports. Do not route all branch traffic unless the network design requires it.
- Log authentication, failed attempts, peer identity, and tunnel lifecycle; alert on repeated failures and unexpected source addresses.
- Disable unused VPN accounts and remove credentials immediately when a device or administrator is retired.

## Offline-first replication contract — required implementation

The replication engine is a separate product workstream; an outbound email/SMS queue does not satisfy it.

- Durable per-company/per-branch outbox and inbox with globally unique event IDs, branch ID, sequence, schema version, creation time, and payload hash.
- At-least-once transport with idempotent application. Replaying an event must never duplicate an invoice, receipt, stock movement, or journal posting.
- Acknowledgement only after the receiving branch commits the event and its deduplication record in the same database transaction.
- Explicit conflict policy by entity. Immutable posted financial documents are reversed/corrected through business workflows; never silently overwrite or merge posted ledger rows.
- Material, customer, supplier, account, warehouse, and document identities must be globally unique or namespaced by branch with a controlled mapping.
- Per-branch sequence checkpoints, resumable batches, bounded retries, dead-letter visibility, audit trail, and operator-controlled replay.
- Encryption and peer authentication end-to-end; transport security does not replace event authorization.
- No replication of secrets, password hashes, local session state, or machine-bound license material.
- Company database selection, language, timezone, theme, and RTL/LTR remain company/session scoped and are not overwritten by another branch's UI preferences.
- Reconciliation reports compare source and destination event counts, document totals, inventory movements, and ledger balances.

## Acceptance tests before production

- Disconnect WAN/VPN and prove each branch can create, post, print, and query permitted local documents.
- Restore connectivity and prove event replay resumes without duplicates or lost acknowledgements.
- Interrupt a batch at every boundary; restart and verify idempotent continuation.
- Inject duplicate, delayed, out-of-order, malformed, unauthorized, and schema-version-mismatched events.
- Verify conflicting edits are surfaced for resolution and posted financial documents are never overwritten.
- Scan the public perimeter and prove TCP 445 and 5432 are not reachable from the Internet.
- Verify SMB encryption/signing from supported clients and test legacy-client compatibility.
- Verify PostgreSQL TLS, SCRAM authentication, least-privilege roles, and VPN-only reachability.
- Restore an encrypted backup onto an isolated host and reconcile database integrity and document totals.

## Compatibility and release gate

Use Windows Server security baselines and Microsoft SMB guidance as the host baseline. Compare ERP workflow semantics against Al Ameen ERP v10, Phenix ERP v10, ERPNext, and Odoo, while keeping accounting integrity and auditability as non-negotiable requirements. The hardening script is intentionally conservative; validate compatibility with all file-share clients before enforcing it broadly.

No production network setting is claimed applied by a repository commit. A system owner must supply the real VPN CIDRs, PostgreSQL host/interface, maintenance window, and Windows Server access before live-host execution.
