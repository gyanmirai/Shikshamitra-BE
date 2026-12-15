---
name: shikshamitra-performance
description: >-
  Use when planning, implementing, or reviewing ShikshaMitra backend changes
  that affect API latency, EF Core queries, PostgreSQL, caching,
  or background jobs.
---

# ShikshaMitra Backend Performance

Target **p95 below 1,000 ms** for the complete HTTP response on interactive APIs.

## Plan before implementation

- Identify the affected route, user action, or endpoint. Trace the path through the browser, API, and database as applicable. List what must finish before the user sees useful content or completes the action.
- For a new feature, plan what loads first, which requests depend on each other, and how much data each request can return. For an existing performance issue, capture a baseline and locate the largest delay before choosing a fix.
- Match verification to the change. A small UI edit needs a focused check for added requests or rendering work. A new dashboard, large list, or latency fix needs measurement on representative data.
- Preserve authorization, tenant isolation, UserScope, audit records, transaction guarantees, and existing API contracts.

## Backend latency target

Follow the backend repo's guidance for permissions, persistence, and validation. [Backend AGENTS.md](../../../AGENTS.md) · [Backend engineering practices](../../../docs/best-practices.md)

| Decision | Guidance |
| --- | --- |
| Target | Every new or materially changed interactive read or write should reach **p95 < 1,000 ms**, measured per endpoint under representative steady-state concurrency. |
| Measurement boundary | Measure from the test client sending the HTTP request through receiving the complete response. Use a production-like environment with PostgreSQL, real authentication and scope checks, and representative school data volumes. Record the client location. |
| Workload and results | Report sample count, concurrency or request rate, p50, p95, p99, and error and timeout rates. Include normal cache misses in the steady-state workload. Record cold-start behavior separately. Review latency alongside reliability so fast failures cannot make a result look successful. |
| Diagnostics | Use existing `Server-Timing` values (`app`, `db`, and `db-open`) and EF command counts to investigate query execution, connection waits, application work, or time outside the host. The default slow-request warning starts at 2,000 ms, so its absence cannot verify the one-second target. |
| Longer work | Use existing ABP jobs for large exports, bulk imports, or calculations when the product contract supports asynchronous processing. Set a separate job completion target and preserve progress, failure visibility, auditability, and idempotency. A synchronous operation stays subject to its response-time target until its contract is intentionally changed. |

[API performance diagnostics](../../../docs/common/testing/api-performance-diagnostics.md)

## Backend optimization

- **Database work.** Apply tenant, scope, and business filters before materialization. Project the fields needed by the response, use no-tracking reads where suitable, cap page sizes, and use stable ordering. Replace per-row queries with set-based queries or bounded batches. Preserve counts, ordering, and export semantics. [EF Core efficient querying](https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying)
- **Indexes and query plans.** Use PostgreSQL plans with realistic data to verify expensive filters, joins, and sorts. Evaluate index write cost and migration impact. Use `EXPLAIN (ANALYZE, BUFFERS)` on suitable test queries in a safe environment because it executes the statement. [PostgreSQL query plans](https://www.postgresql.org/docs/current/using-explain.html)
- **Request execution.** Use asynchronous I/O and pass cancellation through where supported. Keep transactions short while preserving atomicity. Batch database operations before considering concurrency. Keep operations on the same EF Core `DbContext` sequential, including repositories sharing the context through an ABP unit of work. [EF Core DbContext guidance](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/)
- **Caching.** Add caching when measurement identifies repeated work and freshness requirements are understood. Define the key, expiry, and invalidation. Include tenant and any permission or user scope that changes the result. Verify behavior after edits and permission changes.

## Definition of done

- For a performance improvement, report comparable before-and-after measurements, the bottleneck, and the change that addressed it.
- For a new performance-sensitive endpoint, use the production-like HTTP measurement above. Check correctness risks such as permission scope, pagination totals, stale results, and query counts that grow with row counts. Trace from the affected client action when the change crosses layers.
- If the target is missed or evidence is unavailable, report the observed result, the remaining bottleneck, and any missing measurement. Record measured improvements separately from whether the endpoint met the target.

### Example

For an employee directory endpoint, apply tenant and UserScope filters before paging. Return the list fields and totals the screen needs. Verify the bounded query count and complete HTTP p95 against representative small and large school datasets.
