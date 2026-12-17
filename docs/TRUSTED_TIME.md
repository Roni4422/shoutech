# Trusted Time Architecture

## Current implementation

ShouTech starts a shared trusted-time service with the desktop application. It queries four independently operated time providers: Cloudflare, Google, Microsoft, and Apple. For each provider it checks both a public NTP endpoint and an HTTPS endpoint's server `Date` header. When both paths respond, they must agree within two seconds; otherwise that provider is rejected. HTTPS dates are authenticated by normal TLS certificate validation, while NTP remains available as a bootstrap/fallback when a severely incorrect Windows clock prevents TLS validation.

A synchronization is accepted only when at least three distinct providers return valid, mutually agreeing estimates within two seconds. NTP responses with invalid leap state, version, mode, stratum, origin timestamp, excessive round-trip time, or implausible timestamps are rejected.

After synchronization, the service advances its UTC estimate using .NET `TimeProvider` monotonic timestamps. Changing the Windows wall clock while ShouTech is running therefore does not move the trusted timeline. The service retries every ten minutes, so a device that starts offline can establish a quorum after connectivity returns.

## Fail-closed behavior

Group promotions are evaluated only when the trusted-time service has a current synchronized or monotonic holdover estimate. If no trusted estimate exists, group promotions and gifts are not granted; the resolver uses a future sentinel rather than treating the Windows clock as authoritative. Ordinary non-promotion price resolution continues.

A backward jump in a newly obtained quorum relative to the current trusted timeline enters the clock-conflict state and disables time-sensitive promotion eligibility until the conflict is investigated.

## Security boundary and remaining work

HTTPS samples are authenticated by TLS when certificate validation succeeds. NTP fallback uses standard NTP over UDP and is not cryptographically authenticated; multi-provider quorum, origin-timestamp validation, response sanity checks, and HTTPS cross-checks reduce risk but do not defeat a capable on-path attacker who can manipulate multiple NTP responses. Network Time Security (NTS) or a signed vendor time endpoint remains necessary for stronger protection against an active network attacker.

The trusted anchor is currently held in process memory. A cold application start without network quorum has no trusted UTC reference, so time-sensitive promotions remain disabled until synchronization succeeds. License-file expiry uses the network-derived UTC estimate when available and retains the existing last-seen rollback guard for offline continuation; without either a trusted sample or a prior last-seen record, a license cannot grant write access. Online license claims also fail closed when trusted time is unavailable. Promotion audit timestamps use the trusted estimate when available.

Persisted, tamper-evident offline continuity, trial-expiry integration, and broader audit/document timestamp integration remain follow-on work. A machine reboot while offline cannot safely reconstruct elapsed trusted time from a process-only anchor; the application must not pretend otherwise.
