# ADR 0001 — Comms is an in-process library, not a notification platform

- Status: **Superseded by [ADR-0004](0004-m2-to-m3-service-shape.md)**
- Date: 2026-05-28
- Deciders: Serg
- Tracking: AB#228

> **Superseded (2026-05-28, AB#232).** The in-process library shape (M2) decided
> here was superseded by [ADR-0004](0004-m2-to-m3-service-shape.md), which moves
> Comms to a hosted service (`CommsApp`) + client NuGet (`CommsHelper`) (M3). The
> trigger was multiple .NET apps needing to both send and receive on Telegram
> under the one-token-one-consumer constraint (see ADR-0002) — which the
> in-process shape cannot satisfy without fragmenting the bot token. The
> rejected-alternatives analysis below (vs. a notification platform, vs. embedding
> in AQueenApp) still holds; only the library-vs-service conclusion is replaced.
> The `InboundOwner` / `Store` config seams designed here survive — they now
> describe `CommsApp`'s internal configuration rather than a per-consumer choice.

## Context

Comms is a config-driven, multi-channel communications library for .NET 10.
Channel #1 is Telegram. The hero use-case is **human-in-the-loop approval**: an
app or agent asks a human a yes/no question over a channel, and the answer routes
back to the waiting caller. The library is built for N channels × N apps ×
N purposes, and is **domain-blind** — it carries opaque requests and never
branches on business meaning. The first consumer is AQueenApp's approval gate.

The shape question is: what *kind* of thing is Comms? Three candidates were
weighed during the 2026-05-28 decision pass (internet research +
branching-strategic-foresight + a vagin bowtie risk pass):

1. An off-the-shelf notification platform (Novu, Notifo, or similar).
2. A communications layer built *inside* AQueenApp.
3. A standalone, in-process NuGet client library.

Two cross-cutting facts shaped the candidates. First, the inbound reply has to be
correlated back to a caller that may be waiting in a *different* process or that
may not even be alive at reply time — so something must **own the inbound stream**
and **own the pending-request store**. Second, the load on day one is small (one
app, one channel, one dev) but the design must not foreclose the multi-app,
multi-session future.

## Decision

Comms ships as an **in-process NuGet client library**, not a platform and not a
module inside AQueenApp.

The inbound-owner and the pending-store are **config-selected strategies**, not
hard-coded choices. This is the load-bearing decision: it lets the same library
serve the small day-one load and the larger future load as a **config/impl swap,
not a rewrite**.

- **v1 (M2):** `InboundOwner: InProcess` + `Store: Sqlite`. The consuming process
  owns the inbound receiver and persists pending requests to a local SQLite file.
  Single app, single bot token, single machine.
- **Reserved upgrade path:**
  - **M3** — a shared receiver service: the inbound stream moves out of the
    consuming process into a dedicated receiver, selected by
    `InboundOwner: SharedService`. Callers in many processes resume against the
    same pending store.
  - **M5** — a shared store + elected poller: the pending store moves to a shared
    backing store and a single elected node polls/dispatches, for the
    multi-app / multi-node case.

Each step is reached by changing `InboundOwner` and `Store` config plus dropping
in the corresponding implementation behind the existing seams
(`IInboundReceiver`, `IPendingRequestStore`). The public contract
(`ICommsClient`) does not change.

## Why not a notification platform (Novu / Notifo)

- **Outbound-only.** These platforms model fan-out delivery (send a notification
  to many subscribers across channels). They have **no inbound-reply story** —
  no first-class concept of "ask a question and route the human's answer back to
  a specific waiting caller." The hero use-case is exactly that, so the platform
  would solve the easy half and leave the hard half to us anyway.
- **Ops-heavy.** Self-hosting these is a multi-VM deployment (API + worker +
  store + broker, on the order of 3 VMs) before a single message is sent. That is
  disproportionate to a library whose day-one load is one app asking one yes/no.
- **Domain mismatch.** They are subscriber/notification-centric; Comms is
  request/reply-correlation-centric and domain-blind.

## Why not inside AQueenApp

- **The receiver must outlive any single agent run.** An AQueenApp agent run is
  minutes-long and ephemeral; an approval reply can arrive after the run that
  asked for it has ended. An inbound receiver embedded in the run's lifetime
  would miss late replies. The receiver and the pending store must live at a
  longer-lived scope than a run.
- **Many apps will consume it.** Comms is built for N apps. Embedding it in
  AQueenApp would make every other consumer depend on AQueenApp, inverting the
  dependency direction. AQueenApp is the *first* consumer, not the *owner*.
- **Domain-blindness is easier to keep honest as a separate library.** A library
  that has no reference to AQueenApp cannot accidentally branch on AQueenApp's
  business meaning.

## Consequences

- Comms is a clean dependency: consumers reference the NuGet, configure a `Comms`
  section, and resolve `ICommsClient`. No shared service to stand up at v1.
- The config-selected-strategy seams (`IInboundReceiver`, `IPendingRequestStore`)
  must be designed *now*, even though only the InProcess + Sqlite pair ships at
  v1 — otherwise the M3/M5 path becomes a rewrite instead of a swap.
- Day-one operability is trivial: a SQLite file and a bot token. There is no
  broker, no extra process, no election.
- The multi-app / multi-node future is **reserved, not built**. We pay the design
  cost of the seams up front and defer the implementation cost until the load
  justifies it.

## Reversal

Cheap in the small (the InProcess/Sqlite pair is the simplest possible thing and
can be replaced behind the seams), structural in the large (abandoning the
library shape for a platform would discard the inbound-correlation design, which
is the whole point). The reserved M3/M5 path is the intended evolution, not a
reversal.
