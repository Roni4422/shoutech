# Trusted Time Architecture

## Current implementation

ShouTech starts a shared trusted-time service with the desktop application. It queries four independently operated public NTP services:

- Cloudflare: `time.cloudflare.com`
- Google: `time.google.com`
- Microsoft: `time.windows.com`
- Apple: `time.apple.com`

A time synchronization is accepted only when at least three distinct providers return valid NTP responses whose estimated UTC values agree within two seconds. Responses with invalid leap state, version, mode, stratum, origin timestamp, excessive round-trip time, or implausible timestamps are rejected.

After synchronization, the service advances its UTC estimate using .NET `TimeProvider` monotonic timestamps. Changing the Windows wall clock while ShouTech is running therefore does not move the trusted timeline. The service retries every ten minutes, so a device that starts offline can establish a quorum after connectivity returns.

## Fail-closed behavior

Group promotions are evaluated only when the trusted-time service has a current synchronized or monotonic holdover estimate. If no trusted estimate exists, group promotions and gifts are not granted; the resolver uses a future sentinel rather than treating the Windows clock as authoritative. Ordinary non-promotion price resolution continues.

A backward jump in a newly obtained quorum relative to the current trusted timeline enters the clock-conflict state and disables time-sensitive promotion eligibility until the conflict is investigated.

## Security boundary and remaining work

The public NTP endpoints currently use standard NTP over UDP. Multi-provider quorum, origin-timestamp validation, response sanity checks, and monotonic holdover protect against a changed local Windows clock and many single-source failures. Standard NTP responses are not cryptographically authenticated, however, and a capable on-path attacker could manipulate multiple responses. Network Time Security (NTS) or an authenticated vendor time endpoint is required for stronger protection against an active network attacker.

The trusted anchor is currently held in process memory. A cold application start without network quorum has no trusted UTC reference, so time-sensitive promotions remain disabled until synchronization succeeds. Persisted, tamper-evident offline continuity and full integration into license/trial expiry, audit timestamps, and other security-sensitive operations remain follow-on work; those paths must not be described as fully protected by this phase.
