# ADR 0003 — Durable-row source of truth with a TaskCompletionSource fast-path

- Status: **Accepted**
- Date: 2026-05-28
- Deciders: Serg
- Tracking: AB#228

## Context

The hero use-case (see [ADR-0001](0001-comms-layer-shape.md)) is a caller asking a
human a yes/no via `AskAsync` and *awaiting* the answer. Between the question and
the answer, an arbitrary amount of wall-clock time passes — seconds to hours. The
inbound reply (an inline-keyboard callback, per
[ADR-0002](0002-telegram-bot-inline-keyboard-correlation.md)) must resume the
awaiting caller correctly, exactly once, and must behave sanely in three awkward
situations:

1. **The caller is gone.** The reply arrives after the process or run that called
   `AskAsync` has ended (an AQueenApp run is minutes-long; a reply can be later).
2. **The reply is duplicated or late.** The human taps twice, or a retried
   webhook delivers the same callback again, or two replies race.
3. **The reply arrives before the caller starts waiting.** The send→deliver→tap
   round trip can, in pathological timing, complete before the caller's await is
   registered in memory.

A purely in-memory wait (e.g. a bare `TaskCompletionSource`) handles the happy
path but fails all three: it is lost when the process ends, it has no
single-winner guarantee across processes, and it does not exist yet when an early
reply lands.

## Decision

- **The durable pending-request row is the source of truth.** Before any message
  is sent, Comms persists a pending-request row (status `Pending`) via
  `IPendingRequestStore`. The row — not any in-memory object — is the
  authoritative record of "this request is outstanding" and, once answered, of
  the answer.

- **An in-memory `TaskCompletionSource` is a volatile fast-path only.** When a
  caller is actively awaiting in the same process that owns the inbound stream,
  the inbound handler can complete the caller's `TaskCompletionSource` directly
  for low-latency resume. The TCS is an optimization layered over the durable
  row; it is never the system of record.

- **Idempotency = compare-and-set on row status.** Resuming a request is a
  `Pending → Answered` compare-and-set on the row. **First reply wins.** The
  winning transition records the answer and resumes the caller. Any
  duplicate / late / already-answered reply finds the row no longer `Pending`,
  so the CAS fails and the reply is a **logged no-op**. This gives
  exactly-once resume semantics even across processes, because the store — not
  in-memory state — arbitrates the winner.

- **A timeout sweeper applies a per-request default.** Each request carries a
  timeout and an on-timeout disposition (`Requests.DefaultTimeout`,
  `Requests.DefaultOnTimeout`, with per-purpose overrides in
  `Requests.Policies`). A sweeper scans for `Pending` rows past their deadline
  and resolves them via the same compare-and-set. **Destructive actions
  fail closed** — the default on-timeout disposition for a destructive request is
  **Reject**, so silence is treated as denial, never as approval.

- **The reply-before-wait race is handled by persist-before-send +
  store-on-inbound.** Because the row is written *before* the message is sent, an
  inbound reply always finds a row to compare-and-set against, even if it arrives
  before the caller's await registers. The inbound handler **writes the answer to
  the row whether or not a live TCS exists.** When the caller later goes to wait,
  it first reads the row: if the row is already `Answered`, the caller resolves
  immediately from the row without ever needing the TCS. The TCS fast-path and
  the row-read slow-path converge on the same answer.

## Consequences

- Correctness does not depend on the caller and the inbound receiver sharing a
  process or a lifetime. This is what makes the M3/M5 upgrade path in
  [ADR-0001](0001-comms-layer-shape.md) a config swap rather than a redesign — the
  resume logic already routes through the durable store.
- Every resume path (live TCS, row-read on late wait, timeout sweep) funnels
  through the single `Pending → Answered` compare-and-set, so there is exactly one
  place where "who wins" is decided.
- The store must support an atomic conditional status update; an
  `IPendingRequestStore` implementation that cannot do compare-and-set
  atomically would break first-reply-wins. (The v1 SQLite store does.)
- Fail-closed-on-destructive shifts the safety burden onto correct
  per-request policy configuration: a destructive request that is mis-configured
  as fail-open would auto-approve on timeout. The default is Reject specifically
  so that the *unconfigured* case is safe.
- The TCS is best-effort. If it is lost (process restart), the answer is not lost
  — it is on the row, and the next read recovers it.

## Reversal

The durable-row/CAS core is foundational and effectively irreversible — it is the
correctness substrate for the whole library. The TCS fast-path is freely
removable (it only affects latency, not correctness). The timeout dispositions
and per-request policies are config and fully tunable per consumer.
