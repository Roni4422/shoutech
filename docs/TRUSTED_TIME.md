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

## Offline-first operation

Internet access is not a prerequisite for opening ShouTech or continuing ordinary ERP work. Startup attempts a best-effort time synchronization; failure leaves the process free to continue using the existing offline entitlement and rollback policies. A new local trial can now initialize offline using the local UTC clock, and its signed device-bound last-seen value is merged monotonically on subsequent evaluations. When connectivity returns, the normal synchronization path can establish a network-derived timeline.

This is an availability-first compromise, not proof of elapsed time while the computer is powered off. On a cold offline start the application cannot know whether the machine was off for hours or weeks without a trusted hardware clock or a fresh external time assertion. The local wall clock is therefore a continuity estimate only. A user who can alter the Windows clock and restore old local state may still attack a purely offline desktop trial; DPAPI and local signatures do not prevent restoration of an older valid backup. Stronger resistance requires a server-signed monotonic lease or a hardware-backed anti-rollback counter, neither of which should be represented as already implemented.

A dedicated Settings/Security directory is now defined for security-state files, and the trial's protected copy is stored there. Existing application data remains accessible under the established read-only licensing behavior when an entitlement expires or cannot be validated.
