# License scope setup

The company setup flow separates the location of the ShouTech entitlement from the location of the company database.

## User choices

- **This device**: no network fields are shown. Startup checks the local signed license file, supported dongle evidence, and device binding. The company database remains controlled by the separate SQLite/PostgreSQL selection.
- **Local network**: the dialog offers DNS-SD/mDNS discovery for the ShouTech license service. A discovered service fills the service name, TLS DNS identity, connection address, and port. When multicast discovery is blocked, the user can enter those endpoint fields manually; the TLS DNS identity is kept separate from the address used to connect. The service password remains a ShouTech service credential, never a Wi-Fi password.
- **Server**: the dialog accepts a license-server DNS name or IP address, an optional port (443 by default), and an optional username/password pair. TLS identity verification is mandatory; a discovered or manually entered endpoint is not trusted merely because it resolves.

The PostgreSQL host, database, and database credentials are independent of the license scope. A remote PostgreSQL database must never silently turn a device license into a server license.

## Current implementation

- The wizard exposes license setup independently of the database-provider choice, including when SQLite is selected.
- The license-only dialog shows only the fields for the selected scope. The PostgreSQL editor remains separate.
- `LicensePayload.LicenseScope` is included in the signed entitlement payload and surfaced in the license status window. Older payloads without the claim default to `ThisDevice` for compatibility.
- The common entitlement evaluator accepts only `ThisDevice` today. Signed `LocalNetwork` and `Server` claims still fail closed. A standalone signed-lease verifier now validates the server signature using a public key carried inside the vendor-signed entitlement, exact license/server/challenge binding, UTC issue/expiry bounds, maximum 15-minute lease duration, and seat count. It is not yet wired into the entitlement provider chain or a server transport client, so it cannot grant access by itself. Changing the setup selection cannot grant or broaden an entitlement.
- Local network discovery uses DNS-SD/mDNS service type `_shoutech-license._tcp` through Haukcode.Mdns. It accepts only candidate advertisements carrying the ShouTech product, license service, and protocol-version TXT identity. TXT records and discovered endpoints are untrusted hints; discovery does not authenticate the host and never grants a license.
- Discovery results are filtered to usable unicast addresses. IPv6 link-local addresses are accepted only when their interface scope identifier is retained; an unscoped link-local address is ambiguous and rejected. The UI explicitly reports that a discovered service identity is not yet verified. No license seat is acquired by discovery.
- The dialog retains the discovered service hostname, selected network address, and port separately so a future TLS client can connect to the address while validating the certificate against the advertised host name.
- Company setup persists the selected scope and endpoints in the local company registry. Service passwords are protected with Windows DPAPI CurrentUser protection and are not written in plaintext. The secure settings reader unprotects them only for a caller that needs them. The company-creation service independently validates scope values, requires a service name plus a valid TLS DNS identity, optional connection address, and port for LocalNetwork, validates the Server host/port and paired authentication fields, and stores only the connection fields relevant to the selected scope.
- The dialog provides a TLS verification action for discovered and manually configured servers. It uses the platform certificate chain/name validation and online revocation checking; it never accepts all certificates. A successful TLS probe is transport verification only and does not acquire a license seat or grant an entitlement.
- The native dongle path remains hardware-dependent: a real dongle model, authenticated serial/challenge protocol, and physical-device tests are required before commercial dongle issuance.

## Seat ledger foundation added

- A standalone `svc/LicenseServer` library now provides a durable SQLite seat ledger, separate from every company database.
- Claims run inside an immediate SQLite write transaction: expired leases are reclaimed, active seats are counted, and the new lease is inserted before the transaction commits. Competing claims therefore serialize at the ledger rather than racing on a client-side count. Every opened connection applies a 15-second busy timeout, WAL durability mode, FULL synchronous writes, and foreign-key enforcement.
- Each claim is bound to a license, feature, client installation identity, and idempotency key. Replaying the same key from the same client returns the original active lease; reusing it from another client or after the lease is no longer active is rejected.
- Renewal and release require the same client identity. Leases are capped at 15 minutes; expired leases no longer consume capacity. The ledger persists across process restarts and retains released/expired rows for idempotency and audit history.
- The ledger deliberately accepts a seat limit from its caller; it does not authenticate the entitlement. The host derives this limit only from a vendor-verified grant and never from an untrusted client request. The separate Windows HTTPS/mTLS host, vendor-verified grant registry, signed response endpoints, revocation endpoint, and admin seat inventory are now implemented as a backend foundation. The ERP client transport, client-certificate provisioning, persistent client lease storage, heartbeat/recovery, and offline borrowing are not yet implemented.

## Vendor grant verification added

- The server-side library now verifies the existing v2 envelope using the vendor public trust key: bounded parsing, RSA-PSS/SHA-256 signature validation, AES-GCM payload integrity, module allowlisting, positive signed seat limits, UTC issue/expiry validation, Hardware binding, and equality between the signed payload fingerprint and the signed envelope fingerprint.
- Only vendor-signed `LocalNetwork` or `Server` grants with an RSA-3072-or-stronger **public-only** server signing key, stable non-control-character server identity, and at least three substantive hardware fingerprint components are eligible for server registration. The issuer and verifier reject private PEM material so a server signing private key cannot be embedded in a customer license. A device-scoped grant cannot be registered as a floating-seat grant.
- The vendor issuer now supports `--license-scope LocalNetwork|Server`, `--license-server-public-key <public.pem>`, and `--license-server-identity <stable-id>`. Network/server issuance requires Hardware binding and server trust material. Existing issuance defaults to `ThisDevice`; device-scoped issuance rejects server-only trust fields. The signed `maxUsers` value is the initial per-feature seat cap; client requests cannot override it.
- Security review note: the v2 AES key is derived from the vendor public key and public envelope metadata, so the AES-GCM layer does **not** provide confidentiality against someone who has the license file and public key. Its authenticated-encryption check detects tampering, while RSA-PSS provides vendor authenticity. Do not put secrets or customer business data in the license payload. If confidentiality is required, a future envelope version must wrap a random AES key to a recipient-held private key or use an equivalent standard envelope-encryption design.
- The host is a backend foundation only. It uses Windows certificate-store private keys and mTLS client authorization, but the ERP client transport, client-certificate provisioning, persistent client lease storage, heartbeat/recovery, and offline borrowing remain incomplete. Network/server scopes must remain fail-closed.

## Remaining backend gates before enabling network/server licensing

1. The separate Windows Service now advertises the DNS-SD service using the documented product/service/protocol TXT contract and stable server identity. Validate advertisement behavior on supported LAN adapters; mDNS remains discovery only.
2. The host requires TLS 1.2/1.3, trusted server certificates, mTLS client certificates, and a vendor-signed lease-signing public key. The ERP client still needs to enforce TLS hostname/chain validation and verify every signed lease response; never trust mDNS TXT records, IP addresses, or user-entered names as identity proof.
3. The host now provides authenticated grant registration/revocation and acquire/renew/release endpoints over the atomic seat ledger. The ERP client still needs secure certificate provisioning, persistent lease state, heartbeat/recovery, and clock-rollback defenses. The host re-verifies the vendor-signed grant before each claim/renew operation.
4. Define and implement offline borrow/grace semantics. A lease must have bounded expiry and cannot be extended locally by changing the system clock.
5. Store credentials using a Windows OS-protected credential store (or DPAPI-protected secret store with strict ACLs); never write plaintext secrets to company databases, logs, telemetry, or ordinary application configuration.
6. Keep database and licensing connectivity as separate services, health states, credentials, error messages, and test cases.
7. Add integration tests with a local test server for trusted/untrusted TLS identity, signed lease tampering, seat exhaustion, duplicate claims, lease expiry, restart recovery, network loss, and offline grace.

## Acceptance coverage

- License setup is reachable with SQLite, bundled PostgreSQL, and external PostgreSQL selected.
- PostgreSQL connection editing does not expose or overwrite license scope fields.
- Each scope displays only its own fields and preserves the selected choice when the setup dialog is reopened.
- This device requires no network values.
- Local network discovery finds only advertisements with the ShouTech product/service/protocol metadata; no result is treated as authenticated. It rejects loopback, wildcard, multicast, and unscoped IPv6 link-local addresses while retaining scoped link-local addresses.
- TLS probe rejects an untrusted self-signed certificate and reports success only when the OS validates the chain and host name.
- Local network can be configured manually when mDNS is blocked, with separate TLS DNS identity, connection address, and port validation; service password is never described as a Wi-Fi password.
- Server requires a valid host and port; credentials must be supplied as a pair.
- IPv4, DNS names, bracketed IPv6, default port 443, and explicit valid ports are parsed correctly.
- A remote database endpoint does not alter license scope.
- Unknown scopes, LocalNetwork, and Server claims fail closed in the current evaluator; unsigned or tampered envelopes never grant entitlements.
- Lease verifier tests cover valid signatures, foreign/replayed challenges, untrusted signing keys, weak RSA keys, non-UTC timestamps, oversized envelopes, expired/overlong leases, and seat-limit violations. Seat-ledger tests cover last-seat contention, idempotency, identity binding, persistence across restart, renewal, release, expiry reclamation, and lease-duration limits. These tests have been added but have not yet been confirmed by a successful CI run; server integration, vendor-grant enforcement, TLS/API authentication, and provider-chain enforcement must pass before LocalNetwork or Server licensing can be enabled.
