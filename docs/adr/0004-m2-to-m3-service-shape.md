# ADR 0004 — Comms is a hosted service + client NuGet (M3), with long-poll wait

- Status: **Accepted**
- Date: 2026-05-28
- Deciders: Serg
- Tracking: AB#232
- Supersedes: [ADR-0001](0001-comms-layer-shape.md)

## Context

[ADR-0001](0001-comms-layer-shape.md) framed Comms (M2) as an **in-process NuGet
library**: each consuming process references the NuGet, owns its own inbound
receiver (`InboundOwner: InProcess`), and persists pending requests to a local
store. The multi-app / shared-receiver future was *reserved* behind the
`InboundOwner` / `Store` config seams as a later milestone (M3/M5), to be reached
by a config + implementation swap rather than a rewrite.

Two facts moved that future from "reserved" to "now":

1. **More than one .NET app needs to both send and receive on Telegram.** The
   agent (AQueenApp) is no longer the only consumer; other apps want the same
   ask/notify hero use-case. Each is a separate process.

2. **One bot token = one inbound consumer** (established in
   [ADR-0002](0002-telegram-bot-inline-keyboard-correlation.md), Consequences).
   Telegram delivers each update for a bot token to exactly one consumer — one
   webhook URL or one long-poll loop. If every consuming process ran its own
   in-process receiver against the *same* bot token, they would fight over
   updates. The M2 `InboundOwner: InProcess` shape only works cleanly when there
   is exactly one process per token; it does not survive multiple send+receive
   apps sharing a single bot.

The in-process library shape cannot satisfy "multiple apps, one bot token, all
sending and receiving" without each app either getting its own bot token (an
operational and UX cost — different bots messaging the same humans) or some
process being elected to own the single inbound stream on behalf of the others.
The latter *is* a service.

## Decision

Comms becomes a **hosted service plus a client NuGet** (M3), not an in-process
library.

- **`CommsApp` (ASP.NET Web API) is the single owner** of the bot connection, the
  inbound stream, the pending-request store, and the wait/resume engine. It holds
  the one bot token and is the one consumer Telegram delivers updates to, so the
  one-token-one-consumer constraint is satisfied by construction.

- **Consumers call `CommsHelper` (a typed HTTP client)** instead of resolving an
  in-process `ICommsClient`. `CommsHelper` implements the same `ICommsClient`
  contract (`NotifyAsync`, `AskAsync`) but talks to `CommsApp` over HTTP. The
  caller-facing API shape is unchanged; what changed is that the implementation
  is a remote call, not in-process work.

- **`await AskAsync(...)` waits via long-poll.** The consumer's `AskAsync` issues
  `GET /requests/{id}/answer?wait=Ns`. `CommsApp` holds the request open
  server-side against a `TaskCompletionSource`: when the answer arrives within the
  window it returns the answer immediately; when the window elapses it returns
  **204 No Content** and the client re-polls. The durable pending-request row (per
  [ADR-0003](0003-durable-row-tcs-wait-resume.md)) makes this crash-safe — a
  dropped connection or a `CommsApp` restart loses only the in-flight hold, not
  the answer, because the next poll reads the row.

- **Simple polling is the fallback.** A consumer that cannot hold a long
  connection (or a degraded path) polls `GET /requests/{id}/answer` without the
  `wait` parameter, getting an immediate 200-with-answer or 204-not-yet. The
  server side is identical; only the hold is dropped.

- **SignalR / webhook push is reserved for UI consumers.** A push transport (the
  server notifying the consumer rather than the consumer polling) is the right
  fit for an interactive UI that wants instant updates, but it adds a persistent
  connection and a delivery-guarantee story that backend-to-backend callers do
  not need. It is reserved, not built, for the UI consumer case.

The wait mechanism rests on the same durable-row source of truth from
[ADR-0003](0003-durable-row-tcs-wait-resume.md): the `TaskCompletionSource` is the
volatile fast-path, the row is the system of record, and resume is a
`Pending → Answered` compare-and-set. M3 moves *where* that engine runs (into
`CommsApp`) without changing the engine.

## Consequences

- **Operability changes from "a SQLite file + a bot token" (M2) to "stand up
  `CommsApp`".** There is now a service to deploy, configure, and keep running —
  the cost ADR-0001 deferred. In exchange, consumers get a trivial dependency: a
  typed HTTP client and a base URL, no bot token, no inbound receiver, no store.

- **The single bot token lives in exactly one place.** Only `CommsApp` holds it,
  so the one-token-one-consumer constraint is no longer a per-consumer concern.
  Adding a new consuming app is "point `CommsHelper` at `CommsApp`," not "issue
  another bot token."

- **Long-poll is crash-safe but not push-instant.** Answer latency is bounded by
  the poll/`wait` window on the slow path; the `TaskCompletionSource` fast-path
  keeps the common case prompt. The 204-re-poll loop trades a little latency and
  some idle HTTP connections for not needing a persistent push channel.

- **The `ICommsClient` contract is preserved across the M2→M3 shift.** Because the
  contract did not change, this is a relocation of *where* the work happens, not a
  redesign of the caller API — the same property ADR-0001 designed the seams to
  protect.

- **`InboundOwner` / `Store` config seams still apply inside `CommsApp`.** The
  `SharedService` inbound owner and a shared store (the old M3/M5 reservations)
  now describe `CommsApp`'s internal configuration, not a per-consumer choice.

## Alternatives

- **Stay in-process (M2), give each app its own bot token.** Rejected: multiple
  bots messaging the same humans is poor UX, and it multiplies token management
  and per-process inbound receivers without removing the fundamental contention —
  it only sidesteps it by fragmenting the channel.

- **Stay in-process, elect one process to own the inbound stream for the
  others.** Rejected: an elected in-process owner that other processes depend on
  for inbound delivery *is* a service in all but name, but without the clean
  deployment boundary, health story, or independent lifetime. Making it an
  explicit `CommsApp` is the honest version of the same thing.

- **SignalR / webhook push instead of long-poll for the wait.** Deferred (not
  rejected) for backend consumers: push is heavier (persistent connection,
  delivery guarantees, reconnection) than backend-to-backend callers need, and
  long-poll over the durable row already gives crash-safe resume. Push is reserved
  for the UI-consumer case where instant updates justify the cost.

- **An off-the-shelf notification platform.** Already rejected in
  [ADR-0001](0001-comms-layer-shape.md) for being outbound-only with no
  inbound-reply correlation; M3 does not change that analysis.

## Reversal

Structural. Standing up `CommsApp` as the bot/inbound/store owner is the
load-bearing M3 commitment; reverting to the M2 in-process shape would re-expose
the one-token-one-consumer contention that drove this decision. Within M3 the
*wait transport* is cheaply reversible — long-poll, simple-poll, and a future
SignalR push all sit behind the `ICommsClient` / HTTP boundary and can be swapped
per consumer without touching the server-side wait/resume engine.
