# Large-Database Performance Standard

## Purpose

ShouTech is designed for companies whose operational history grows continuously. Performance must be validated against realistic data volumes, not only empty or demonstration databases. The targets below are engineering acceptance goals; they are not claims about measured production performance.

## Data-volume test profiles

| Profile | Target rows | Intended use |
|---|---:|---|
| Small | 10,000 | Developer smoke test |
| Medium | 100,000 | Pull-request benchmark |
| Large | 1,000,000 | Release candidate benchmark |
| Heavy | 5,000,000 | Scheduled stress benchmark |
| Extended | 10,000,000+ | Capacity and endurance qualification |

The current PerfHarness creates a disposable, migrated SQLite database and seeds synthetic journal headers and two balanced lines per header. It measures a recent-ledger page and a date-range ledger summary using the production composite index, and asserts that SQLite selects that index for the company-scoped ledger page. The fixture is isolated from customer databases. Production migration 168 adds the company/date journal index to both SQLite and PostgreSQL.

Run it on Windows:

```powershell
dotnet build tools/PerfT/PerfHarness.csproj -c Release
dotnet run --project tools/PerfT/PerfHarness.csproj -c Release --no-build -- --rows 100000
dotnet run --project tools/PerfT/PerfHarness.csproj -c Release --no-build -- --rows 1000000
```

The harness accepts 10,000 through 10,000,000 rows. Set `SHOUTECH_PERF_ROWS` to select a default. It reports p50 and p95 query latency; seed time is deliberately separate from query timings. Benchmark output must be retained with the tested commit, OS, CPU, RAM, storage type, provider, and database size before comparing releases.

## Runtime rules

1. Database I/O must be asynchronous on UI workflows. A method returning `Task` must not perform synchronous connection open, command execution, or reader iteration before returning.
2. Never materialize an unbounded table into a WPF collection. Use server-side filtering, stable ordering, and bounded pages.
3. WPF grids must retain row and column virtualization. The shared GridEngine enables recycling virtualization; report and lookup windows must not disable it or bind millions of rows at once.
4. Search, filter, sort, and aggregate at the database when the result set is large. Client-side sorting is only for the bounded page already loaded.
5. Use keyset pagination for deep navigation where a stable unique ordering key is available. Offset pagination is acceptable for shallow pages but must be benchmarked at deep offsets.
6. Avoid N+1 queries. Batch related lookups or use joins/aggregates with indexes that match the actual predicates.
7. Keep queries sargable: do not wrap indexed date/key columns in functions in the WHERE clause. Bind parameters and select only required columns.
8. Index design follows measured query patterns. Keep indexes narrow and composite keys ordered by equality predicates before range/order columns. Review write amplification, storage, and index usage before adding indexes.
9. Long-running reports, exports, backups, and maintenance run outside the UI thread with cancellation, progress, and clear completion/failure state.
10. Cache only data with a defined invalidation contract. Posting, reversal, deletion, period close, and company switching must invalidate affected cached results. Financial balances must never be served from stale cache without an explicit as-of/snapshot contract.
11. Preserve transaction isolation, company boundaries, permission filters, audit history, and accounting reconciliation under load. A faster but incomplete or cross-company result is a correctness defect.
12. SQLite and PostgreSQL use the same business semantics but provider-specific query plans and indexes must be benchmarked independently.

## Initial acceptance goals

These are targets for representative supported hardware and a warm database cache. Cold-cache measurements must also be recorded.

| Interaction | Initial goal |
|---|---:|
| Open a normal list/report shell | under 1 second |
| Render the first bounded page | under 1 second after query completion |
| Search within a loaded page | under 300 ms |
| Simple indexed lookup | under 300 ms |
| Typical report on 100k rows | under 2 seconds |
| Large report | background execution with progress; no UI freeze |
| UI responsiveness during database work | no synchronous database work on the dispatcher |

Do not treat these values as universal SLAs. Record p50/p95/p99, not just a single best run. A release must not regress p95 materially without an explained and accepted trade-off.

## Required workload coverage

- Master data: material, customer, supplier, account, barcode and code/name lookup.
- Sales and purchasing: document lists, date ranges, line details, returns and source navigation.
- Inventory: material/warehouse balances, movement history, valuation and negative-stock checks.
- Accounting: general ledger, trial balance, journal lookup, aging and reconciliation.
- POS: barcode lookup and repeated sale/commit cycles under concurrent background activity.
- Audit: long-running audit history and recycle-bin filtering.
- Exports: bounded memory use while producing large Excel/PDF outputs.
- Concurrency: simultaneous readers with posting, reversal, and permitted writers.

## Provider and platform verification

For SQLite, measure file size, WAL growth/checkpoint behavior, busy/locked retries, transaction duration, and query plans. Do not enable unsafe durability settings to improve benchmark numbers.

For PostgreSQL, measure query plans, buffer reads, connection-pool saturation, lock waits, and concurrent reader/writer latency. Run ANALYZE after large synthetic loads.

The Windows CI performance gate seeds 100,000 journal headers and 200,000 balanced lines. The one-million-row and larger profiles are release/stress runs and should be executed on a documented Windows test machine. CI timing is a regression signal, not a universal hardware guarantee.

## Competitive comparison checklist

- Microsoft SQL Server / Dynamics patterns: query-store-style observation, evidence-led indexing, bounded result sets, and explicit attention to index write overhead.
- ERPNext / Frappe: background prepared reports for long-running ledger/report workloads.
- Odoo: evaluate list-view pagination, server-side domain filtering, and grouped aggregation behavior using the same ShouTech workload.
- Al Ameen ERP v10 and Phenix ERP v10: run the same operational scenarios on equivalent hardware and equivalent data volume; compare time-to-first-result, deep-page latency, lookup response, posting throughput, and correctness. Do not infer performance from screenshots or vendor claims.

## Current implementation notes

- Shared GridEngine already enables row and column virtualization with recycling. This is a required invariant for every standard grid.
- Dashboard DataServ previously returned completed Tasks after synchronous database work. It now opens connections, executes commands, and reads result sets asynchronously for customer/product/pending counts and recent-document queries.
- The shared grid search precomputes visible bound-column paths once per filter pass and collects match rows during the same CollectionView refresh, avoiding repeated column discovery and a second full scan.
- Unified report refreshes cancel superseded database requests and cancel outstanding work when the report window closes; the report query runner now opens connections and reads rows asynchronously.
- The material catalogue report now filters in SQL and selects only its five displayed fields. It no longer loads every full material card and filters the full object graph in memory.
- General-ledger report execution uses asynchronous connection/reader operations. Account-statement opening balance is calculated once in a CTE, and journal-list line totals are aggregated only for the selected company and date range.
- POS invoice lookup now debounces text entry, performs asynchronous database I/O, uses an index-friendly date range and invoice-number prefix search, and retrieves 100 rows per page with an explicit Load more action instead of loading every POS invoice into the UI thread.
- Forward-only migration 168 adds `ix_journal_entries_company_date` on `(company_id, entry_date DESC, journal_entry_id DESC)` for company-scoped journal browsing and date-range ledger reads on both providers.
- Forward-only migration 169 adds a partial POS invoice lookup index on `(company_id, created_at DESC, doc_id DESC)` for active POS session documents. The POS invoice lookup uses keyset pagination on `(created_at, doc_id)` instead of deep `OFFSET` scans, retaining a bounded page size and cancellable refresh.
- The scale benchmark is isolated to a disposable migrated database and verifies that the production journal index is selected by SQLite's query planner.
- No customer database is seeded, rebuilt, vacuumed, or modified by the performance harness.
