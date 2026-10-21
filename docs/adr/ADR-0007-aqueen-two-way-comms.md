# ADR-0007 — Two-way human ↔ AQueenApp communication over Telegram

- **Status:** Proposed (Story AB#362)
- **Date:** 2026-06-07
- **Deciders:** Comms / AQueenApp owner
- **Inputs (in-repo):** `docs/agent-control-plane-research.md` (research, 22 sources),
  `docs/agent-control-plane-foresight.md` (foresight), `docs/agent-control-plane-vagin.md`
  (idea pass + bowtie).
- **Relates:** extends ADR-0006 (one-way HITL approval, agent→human) with the reverse direction
  (human→AQueen) for AQueenApp specifically. Builds on Comms's `ApprovalRequest`/`Answer`,
  `callback_data` correlation, durable pending store.

## Context
The owner needs to **communicate with AQueenApp from Telegram, away from home, free/localhost** — send
it goals, answer its clarifying questions, and stop/pause it; receive its status, questions, and results.
Today AQueen only talks *outbound* through Comms (approvals via `AskAsync`, notifications via
`NotifyAsync`). The gap is the **inbound** path plus a **dialogue** richer than yes/no.

The research surfaced two decisions:
1. **Adopt, don't build, for Claude Code.** Anthropic ships official **Remote Control / Channels**
   (Telegram→a local Claude session, mobile app, outbound-only, 32-session server mode); community
   bridges exist. There is no reason to rebuild that transport.
2. **AQueenApp is the only piece worth building** — no off-the-shelf tool controls a custom .NET
   runtime. And it is **safe** to build because AQueen's actions are **bounded by its
   `ExecutionContract`** (Read/Edit/RunTests/List, each approval-gated), *not* an arbitrary shell — so
   the **RCE blast-radius** that makes "spawn `claude -p` from chat" dangerous **does not exist here**.

## Decision
**Build a thin two-way conversation channel for AQueenApp, on the existing Comms broker — and nothing
else.** Adopt Anthropic Remote Control for the Claude-Code half; do not build a general control plane.

### The channel (all on Comms; no new transport)
1. **`AskInput` request** — a free-text / named-slot question type alongside `ApprovalRequest` (choices).
   **Slot-fill is preferred over free-text** (most answers are a choice or a value); free-text is the
   fallback. Reuses `Answer` + `callback_data` correlation.
2. **Comms `/inbox`** — AQueen **long-polls** it for pending owner messages (mirrors the existing
   `GET /requests/{id}/answer` long-poll). The Telegram receiver enqueues owner messages here.
3. **Per-run addressing** — one Telegram **forum topic** (`message_thread_id`) per AQueen run = its
   conversation; a reply in a topic routes to that `runId`.
4. **Three message kinds only:** `/goal <text>` (start/launch a run), `/answer <slot|text>` (answer the
   open question), `/control <stop|pause|resume|status>`. *(AB#840 amendment:)* outside a forum topic,
   `/answer <shortId> <text>` names the run by a case-insensitive prefix of its ULID (6-26 Crockford
   base32 chars, first char 0-7). Comms reports the token as a hint in `InboundMessage.RunShortId`
   (upper-cased) and leaves `Text` exactly as typed, so a false positive (`/answer 123456 is the PIN`)
   or a consumer that ignores the hint never loses part of the answer. Comms keeps no run registry, so
   the consumer resolves the prefix among the runs bound to the message's channel, strips it from the
   text only on a match, and replies when it is ambiguous or unknown. An in-topic `/answer` is
   unchanged.
5. **AQueen consumer:** long-poll `/inbox` → `/goal` starts an observe-decide-act run; an open decision
   emits an `AskInput` and **PAUSES** until answered; the answer resumes; `/control` controls the run —
   **all inside the `ExecutionContract`.**

### Security model (the load-bearing part — bowtie)
**Knot:** free-text from Telegram becomes an instruction AQueen acts on → a malformed / misunderstood /
(if Telegram is compromised) malicious message drives a wrong action.
- **Free-text sets a GOAL, never a raw shell command.** Every action runs inside the `ExecutionContract`
  (bounded verbs, approval-gated). **No RCE surface.**
- **ChatId-only authz** — Comms accepts inbound only from the owner's chat.
- **Risky verbs (`/goal`, `/control stop`) route through the existing approval gate** — even a command
  "you sent" gets a confirm; slot-fill bounds what a reply can even be.
- **Per-question deadline → safe PAUSE**, never guess-and-act; re-ask on resume.
- **The whole conversation is the audit trail** (per-run topic + Comms pending store); a wrong action is
  traceable + revertable; `/control stop` is a panic-halt.

## Consequences
- (+) The owner can drive AQueen from their phone, away, free/localhost; bounded + auditable.
- (+) Reuses Comms entirely (no new transport, no new bot, no public URL — long-poll stays outbound).
- (+) No RCE: the dangerous "shell-spawn-from-chat" path is explicitly **not** built; goals feed a
  constrained runtime.
- (−) New inbound surface on Comms (mitigated by ChatId-only + ExecutionContract + deadline→pause).
- (−) The AQueenApp consumer lives in a separate, currently sibling-active repo — coordinate / worktree.
- (−) Per-run topic addressing adds Telegram-forum-topic handling.

## Alternatives considered
- **Build a custom general bidirectional control plane (all agents)** — REJECTED (foresight): reinvents
  Anthropic's free Remote Control + makes us the owner of an RCE surface.
- **Adopt a community bridge for AQueen** — N/A: community tools target Claude/CLI agents, not a custom
  .NET runtime; they also carry rot + supply-chain risk on a shell-reaching bot.
- **Shell-spawn agents from chat (`claude -p` from Telegram)** — REJECTED: RCE primitive; one-shot
  prompt injection bypasses HITL. Out of scope; for the Claude half, adopt Anthropic Remote Control.

## Validation
Smallest test: `/goal` a trivial run from Telegram → AQueen starts → it `AskInput`s a slot question →
answer from the phone → it resumes inside the contract → `/control stop`. Plus: a non-owner ChatId is
rejected; an unanswered question pauses (does not act). Tracked: AB#363 (Comms inbound), AB#364 (Telegram
UX), AB#365 (AQueen consumer).
