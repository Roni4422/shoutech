# ShouTech license server host

## Implemented host surface

The Windows Service host is a separate ASP.NET Core process and uses the standalone svc/LicenseServer library. It does not connect to or modify a company database.

- HTTPS only, TLS 1.2 or TLS 1.3, with a server certificate loaded from LocalMachine\\My.
- Mutual TLS is mandatory. Client certificates must chain to a Windows-trusted CA, pass revocation validation, and match an explicit SHA-256 certificate thumbprint allowlist.
- Admin client certificates and normal ERP client certificates have separate allowlists. Grant registration and revocation require an admin certificate.
- The lease-signing private key is loaded from a separate RSA-3072-or-stronger certificate in LocalMachine\\My. Its private key must be ACL-restricted to the Windows service identity. The TLS and lease-signing certificates must be different.
- The vendor public key is loaded from a public PEM file. The vendor-signed grant is validated before registration; its server identity and public signing key must match this host.
- Claim requests derive the client identity from the authenticated client certificate SHA-256 thumbprint. The API does not accept a client identity or seat limit from the request.
- Optional mDNS advertisement uses _shoutech-license._tcp with product=shoutech-erp, service=license, protocol=1, and a non-secret server-id TXT property. Advertisement starts only after Kestrel has started and is disabled with LicenseServer:EnableMdnsAdvertisement=false. TXT data is discovery metadata, never authentication.
- Feature codes must be present in the signed grant. The seat limit is read from signed maxUsers; the seat ledger atomically enforces it for each feature code.
- Claim and renew responses are signed using RSA-PSS/SHA-256 and include the client challenge nonce and the exact feature code, preventing a valid lease response from being replayed against another module. Challenges and idempotency keys must each be 32 random bytes encoded as Base64.
- Replayed identical vendor envelopes are idempotent. A revoked grant cannot be reactivated by replaying the same envelope; a later vendor-issued grant is required. Revocation blocks new claims and renewals immediately; already-issued signed leases remain valid only until their bounded expiry (at most 15 minutes).
- Health is exposed at /healthz; Kestrel still requires a client certificate at the TLS handshake.

## API

| Method | Route | Client certificate role | Purpose |
|---|---|---|---|
| GET | /healthz | Any allowed certificate at TLS handshake | Process health |
| POST | /v1/admin/grants | Admin | Register a vendor-signed license envelope |
| POST | /v1/admin/grants/{licenseId}/revoke | Admin | Revoke a registered grant |
| GET | /v1/admin/grants/{licenseId}/seats | Admin | Inspect active leases grouped by feature |
| POST | /v1/leases/claim | Client | Atomically claim one feature seat |
| POST | /v1/leases/renew | Client | Renew a lease owned by that certificate |
| POST | /v1/leases/release | Client | Release a lease owned by that certificate |

No plaintext HTTP listener is created. Unknown client certificates are rejected during the TLS handshake. The service does not trust mDNS metadata, DNS resolution, IP addresses, or user-entered server names as authentication.

## Windows deployment preparation

Deployment is intentionally not automated against any server in this repository task. Before installation, an administrator must:

1. Provision a dedicated Windows service identity (prefer a gMSA in a managed domain, otherwise a dedicated virtual service account).
2. Install the HTTPS server certificate and the separate RSA-3072-or-stronger lease-signing certificate into LocalMachine\\My. The HTTPS certificate must have a valid DNS/IP SAN for the client endpoint. Both certificates must chain to trusted authorities and be in date.
3. Grant the service identity read access to the TLS private key and read/sign access to the lease-signing private key using the certificate private-key ACL UI or enterprise certificate management. Do not export or place private keys in the repository or application settings.
4. Install the vendor public PEM and runtime configuration from appsettings.example.json into a directory writable only by administrators and readable by the service identity. Replace every placeholder before startup.
5. Create C:\\ProgramData\\ShouTech\\LicenseServer and grant modify access only to the service identity and administrators. The SQLite database is independent of all company databases.
6. Configure Windows Firewall to permit the selected TCP port only from the approved LAN/VPN client ranges. Do not expose the service directly to the public Internet without a reviewed edge security design.
7. Install the published host as the ShouTech License Server Windows Service under the dedicated identity, then verify the TLS certificate, mTLS client trust, revocation reachability, and /healthz using an approved client certificate.
8. Register a vendor-signed grant using an admin certificate. Verify the grant's server identity and signing public key match the installed host before enabling client configuration.

The application has not been installed or hardened on a live host by this change. No server address, VPN range, firewall rule, service account, certificate, or customer grant is assumed or modified.

## Current integration boundary

The host and API are now present as a backend foundation. The ERP also has a client transport in `app/SvcApp/LicenseServerLeaseClient.cs`: it requires an explicit client-authentication certificate, uses the operating-system TLS trust chain and revocation checking, enforces HTTPS-only endpoint parsing, bounds response size, and verifies the signed lease against the license ID, server identity, feature code, and one-time challenge. Claim, renew, and release calls are available through this transport. The transport is not yet wired into the entitlement refresh/provider lifecycle. LocalNetwork and Server must remain fail-closed in the ERP until client-certificate provisioning, durable lease persistence, heartbeat/recovery, safe release on shutdown, revocation handling, and offline behavior are integrated and tested.

The current v2 license envelope also does not provide confidentiality: its AES key is derivable from public envelope metadata and the vendor public key. The payload must contain no secrets. A future envelope version is required if confidentiality is needed.

## Test gates

The library now has tests for grant persistence, wrong-server rejection, idempotent registration, revocation replay rejection, signed lease response generation and feature-code binding, and active lease inventory. The host exposes an admin-only seat inventory endpoint grouped by feature. The host project is included in build/ShouTech.sln, so the Windows CI solution build compiles it. No host integration test or successful CI result is claimed until the current workflow finishes. The next tests must exercise the actual Kestrel host with trusted and untrusted client certificates, wrong host identities, bad vendor grants, capacity exhaustion, renew/release ownership, revocation, and process restart.
