# License scope setup

The company setup flow distinguishes the location of the ShouTech license from the location of the company database.

## User choices

- **This device**: no network credentials are requested. The installation checks locally available license evidence (license file, supported dongle, and device binding). The selected company database remains governed by the separate database-provider choice.
- **Local network**: the form asks for the ShouTech license service name and its service credential. These are not Wi-Fi credentials. Discovery and identity verification must be implemented by the license client before the values can be used to acquire a license.
- **Server**: the form asks for a license-server DNS name or IP address, an optional non-default port, and an optional username/password pair. TLS server identity validation is mandatory for a future network protocol.

The PostgreSQL host, database, and database credentials remain independent of the license scope. A remote PostgreSQL database must never silently turn a device license into a server license.

## Current implementation boundary

The company wizard exposes license setup independently of the database-provider choice, including when SQLite is selected. Its dedicated license-only dialog presents only the fields relevant to the selected scope. The PostgreSQL details dialog is limited to database connection settings and preserves the separately selected license scope. The license-only dialog validates the required network/service name or server endpoint, and the wizard retains the result for the current setup flow.

This UI change does **not** activate network or server licensing. The current entitlement payload has no signed license-scope claim, and the repository does not yet contain a production license-server protocol, DNS-SD/mDNS discovery client, authenticated server identity handshake, concurrent-seat lease manager, or secure credential persistence for these new fields. Do not interpret a selected Local network or Server option as a granted license.

The native dongle path also remains hardware-dependent: a real dongle model, authenticated serial/challenge protocol, and physical-device tests are still required before commercial dongle issuance.

## Required backend work before enabling network/server licensing

1. Add a signed LicenseScope claim to vendor-issued entitlements and enforce it in the common envelope evaluator. Configuration values alone must never grant or broaden scope.
2. Implement DNS-SD/mDNS discovery for Local network, then authenticate the discovered service using a pinned/public identity. Discovery results are untrusted until identity verification succeeds.
3. Implement the Server transport with TLS certificate validation, explicit authentication policy, and protection against endpoint substitution.
4. Implement concurrent-seat leases, heartbeat/renewal, clean release, crash recovery, replay resistance, revocation, clock rollback handling, and a documented offline borrow/grace policy.
5. Store service credentials only through an OS-protected credential store; never write plaintext secrets to company databases, logs, telemetry, or ordinary application configuration.
6. Keep database connectivity and licensing connectivity as separate services, health states, credentials, and error messages.

## Acceptance coverage

- License setup is reachable with SQLite, bundled PostgreSQL, and external PostgreSQL selected.
- PostgreSQL connection editing does not expose or overwrite license scope fields.
- Each scope displays only its own fields and preserves the selected choice when the setup dialog is reopened.
- This device requires no network values.
- Local network requires a service name; its password is never described as a Wi-Fi password.
- Server requires a valid host and port; credentials must be supplied as a pair.
- IPv4, DNS names, bracketed IPv6, default port 443, and explicit valid ports are parsed correctly.
- A remote database endpoint does not alter license scope.
- Unsigned, tampered, foreign, or scope-mismatched server responses never grant entitlements.
- Network loss, seat exhaustion, lease replay, invalid TLS identity, and offline grace behavior are covered by automated tests before release.
