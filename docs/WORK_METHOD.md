# Man's work method — standing rules

Adopted 2026-12-11. Man is the design engineer; Muse is the execution
engineer. These rules govern every task on this branch.

1. **Discovery is not achievement.** Finding a defect, a gap, or a
   conflict is the start of the work, never the result. Nothing is
   reported as done because it was found, listed, or planned.
2. **Fix the cause, not the symptom.** Every defect is traced to its
   root cause and fixed there — centrally where the cause is central —
   not patched at the one window or call site where it surfaced.
3. **Prevent recurrence.** Each fix leaves a guard behind: a test, an
   audit rule, or a central mechanism that fails loudly if the same
   defect returns. A fix without a guard is unfinished.
4. **Verify proactively, before Man does.** Hunt conflicts and defects
   across window families (invoices, vouchers, cards, reports — alike
   except each window's table colour), cycles, and branches before
   they reach Man's Windows run. Do not wait to be told.
5. **Complete pillars or name the gap.** A window or cycle is done
   only with UI, database, linking/shell context, real posting, full
   persistence, and downstream reports. Whatever is missing is named
   as a gap in the same report — never silently dropped.
6. **Evidence, not claims.** Build success here is not Windows
   readiness; a cancelled or timed-out CI run is not a pass. Report
   what was actually proven, where, and what proof is still owed.
7. **Do not abandon open items for new requests.** New directives are
   absorbed into the running sequence; earlier open items (for
   example the Microsoft-friend review list in
   `docs/MS_REVIEW_2026-12-10.md`) stay in the sequence until closed
   with evidence or explicitly dropped by Man.
8. **Exact scope, plain words.** Implement exactly what Man specified
   — no extra moves beside his words — and report branch state in
   plain words first: what changed, what to download/rebuild/check,
   commit hashes only as reference.
