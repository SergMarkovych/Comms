# ADR 0006 — Fleet agent→human (Telegram) HITL: one shared bot, central Comms ingress, per-agent correlation

- Status: **Proposed** (design only — feeds AB#343 [Claude Code→Telegram hook] and AB#344 [AQueenApp live verify])
- Date: 2026-06-07
- Deciders: Serg
- Tracking: AB#342 (research + design), under Story AB#341
- Relates to: [ADR-0001](0001-comms-layer-shape.md) (layer shape), [ADR-0002](0002-telegram-bot-inline-keyboard-correlation.md) (signed-token correlation, webhook/long-poll, one-token-one-consumer), [ADR-0003](0003-durable-row-tcs-wait-resume.md) (durable wait/resume, CAS, fail-closed timeout), [ADR-0004](0004-m2-to-m3-service-shape.md) (Comms as a service)

## Context

A fleet of **1–5+ parallel autonomous agents** — AQueenApp `observe→decide→act→verify` loops plus Claude Code CLI sessions — needs to ask a human for yes/no approvals (and send notifications) over Telegram, and resume on the answer. The **single-agent** mechanism is already decided: signed opaque correlation token in `callback_data` (ADR-0002), durable-row source of truth with first-reply-wins CAS and fail-closed-on-destructive timeout (ADR-0003), Comms as a standalone service (ADR-0004).

This ADR decides only the **fleet dimension** the prior ADRs leave open: multi-agent identity, inbound routing/correlation across many producers, approval concurrency/queueing, security at scale, and UX under load. The binding constraint is from ADR-0002's consequences: **one bot token = exactly one inbound consumer** — a single webhook URL or a single `getUpdates` long-poll loop; two processes on one token collide (HTTP 409). So "every agent talks to Telegram directly" is structurally impossible on one token, and N tokens carries its own costs.

Methodology (per AB#342): internet-research (12+ sources, below) → strategic foresight (1d/1w/1m/3m) → option generation + bowtie risk → critic pressure-test.

## Decision

**One shared bot + the central Comms service as the single Telegram ingress; agents are pure Comms clients and never touch Telegram. Inbound callbacks route to the originating agent by the existing signed correlation token resolved against the durable pending-request store. Multi-agent identity is a first-class field on every request, surfaced as an attribution header on the Telegram card.**

1. **Single shared Comms instance owns the one bot token.** The whole fleet points at **one** Comms service (ADR-0004), which is the sole inbound consumer — webhook in prod, long-poll in dev (ADR-0002, config-selected). This sidesteps the 409/one-consumer trap entirely: agents call `AskAsync`/`NotifyAsync` over HTTP; Comms is the only thing polling/receiving Telegram. **Rejected: embedding a per-agent Comms or per-agent bot** — that reintroduces the token fight (see Alternatives A/B).

2. **Inbound is a thin router over the durable store.** The webhook/long-poll handler verifies the Telegram `secret_token` header (fail-closed if absent — see Security), verifies the signed `callback_data` token (ADR-0002), extracts the request id + chosen answer, and resolves via the ADR-0003 `Pending→Answered` CAS. No agent-routing table beyond what the pending-request row already provides: the row records which caller/agent is waiting, so resolving the row *is* the routing. Ack Telegram fast (2xx) then resolve; dedupe on Telegram's `update_id` so retries/double-taps are safe (reinforces ADR-0003's idempotency).

3. **Agent identity is a request field, not inferred.** Each request carries `AgentId` + `SessionId` + a human-readable `Origin` (e.g. repo/branch/task). Comms renders an **attribution header** on every card — `agent · task · action summary · risk` — so a human triaging five parallel agents never guesses who is asking. Concurrency needs no new machinery: each request is an independent durable row + one Telegram card; the human works the queue of cards; CAS guarantees exactly-once resume per row.

4. **Gate on reversibility; batch the rest.** Block-and-wait only for irreversible/destructive actions (already fail-closed in ADR-0003); auto-proceed reads and reversible/version-controlled writes; batch soft-reversible notifications into a digest to fight approval fatigue (a security concern, not just UX — flooding a reviewer is an attack). Prefer **plan-level approval** (approve a run's intent once) over per-step gates where the action surface allows.

5. **Two-layer inbound trust.** `secret_token` authenticates the *transport* (request really came via our webhook); the signed `callback_data` token authenticates the *payload* (this exact button for this exact request), with timestamp+TTL+nonce so a legitimately-issued tap can't be replayed. Keep both — neither alone is sufficient.

## Foresight (1d / 1w / 1m / 3m)

- **1 day (1–2 agents):** trivial. One Comms instance, dev long-poll, occasional approvals. Works today (CommsApprovalGate already wired in AQueenApp, AB#226).
- **1 week (3–5 agents):** approval queue grows; the attribution header earns its keep. Telegram rate limits (≈30 msg/s/bot, 1/s/chat) are nowhere near binding at approval cadence — no action needed beyond honoring 429 `retry_after`.
- **1 month (5+ agents + Claude Code hook, AB#343):** volume rises; introduce grouping/digest for notifies, escalation-before-timeout (remind/re-route, never auto-approve), and observability (pending count, resume latency, timeout rate). Near-simultaneous asks are independent rows — no collision.
- **3 months (fleet + possibly multiple approvers/chats):** single-bot-central-Comms still scales (webhook fans in cleanly behind one ingress); add approver allowlist and per-chat routing. Only if sustained volume approached 30 msg/s would per-agent tokens or paid broadcast be revisited — not foreseeable for an approval workload.

**Counter-moves to what breaks:** Comms is a single point of failure for all approvals → the durable store makes answers survive Comms restarts and fail-closed timeout makes silence safe. Confirmation fatigue → reversibility-gating + batching + evidence-rich cards. `callback_data` 64-byte ceiling → opaque signed reference, state server-side (ADR-0002). Webhook spoofing → secret_token fail-closed.

## Option space considered (filtered)

- **A — one bot per agent (N tokens).** Per-bot rate budgets, true identity isolation. **Rejected for now:** N webhook secrets + chat-list clutter + BotFather per-account cap, and the rate advantage is irrelevant at approval cadence. Earns its place only if hard per-agent identity isolation becomes a real requirement (YAGNI until then).
- **B — one bot, long-poll, single consumer process, agents embed Comms.** **Rejected:** long-poll is single-consumer (409); forces every agent through one process, defeating the fleet.
- **C — one bot, webhook/long-poll, single shared Comms service as ingress; agents are HTTP clients (CHOSEN).** Resolves the one-consumer constraint, reuses ADR-0002/0003 wholesale, and matches the ADR-0004 service shape. The fleet dimension reduces to "one more request field (identity) + an attribution header."
- **D — one bot, multiple independent ingresses.** **Rejected:** Telegram allows one webhook URL per token; multiple ingresses can't share a token.

**Bowtie on C.** Top threat: a destructive action proceeds without genuine human approval. Preventive barriers — signed token + secret_token (anti-spoof), fail-closed timeout (anti-silence), reversibility-gating + evidence card + approver allowlist (anti-fatigue/anti-wrong-tap). Recovery barriers — append-only audit of every decision, idempotent CAS (no double-execute), dedupe on `update_id`. Top opportunity: one human safely supervises a 5-agent fleet from a phone — enabled by attribution cards, batching, and low-latency TCS resume.

## Critic pressure-test

- **Load-bearing assumption:** *all fleet agents share one Comms instance.* If a Claude Code session (AB#343) embeds its own Comms or bot, the token fight returns. **This ADR therefore mandates: fleet agents are Comms clients of one shared service; they do not embed Comms or own a bot token.** AB#343's hook must call the shared Comms over HTTP, not run its own poller.
- **Strongest disconfirming evidence:** ADR-0002's own consequence — "parallel dev sessions each need their own dev bot token." That is true *only if each session is its own inbound consumer*. Under decision C they are not; they share one Comms ingress. Dev resolution: point all local agents at one shared dev Comms (long-poll), or, for isolated single-session testing, accept a per-session dev token. Prod is unambiguously one shared Comms + webhook.
- **Premortem (why this failed in 6 months):** (a) a session spun its own bot and they collided → mitigated by the mandate above + making the Comms client the only sanctioned path; (b) the human rubber-stamped under flood → mitigated by reversibility-gating, batching, and treating approval spikes as an anomaly signal; (c) Comms downtime blocked all agents → mitigated by durable store + fail-closed, and Comms availability becomes the one thing to monitor.

## Consequences

- The fleet story is **additive**: one identity field + an attribution header + an approver allowlist on top of the shipped ADR-0002/0003 mechanics. No change to the correlation/wait/resume substrate.
- **Comms becomes fleet-critical infrastructure** — its availability and the durable store's integrity gate every agent's ability to act on approval-bound steps. This is the deliberate trade for a single coherent inbound path.
- Identity is **declared by the caller**, so a misconfigured agent could mislabel itself; the attribution header is a UX/audit aid, not a security boundary (the security boundary is the signed token + secret_token + allowlist).
- The design holds for both consumers in scope (AQueenApp loops and the AB#343 Claude Code hook) because both are just Comms clients.

## Open questions (resolve in AB#343/AB#344 or a follow-up)

- **Approver model:** single approver vs an allowlist vs role-routing for a backup approver on escalation. Recommend: allowlist now, escalation-to-backup when volume justifies it.
- **Grouping/digest mechanics** for notifies (per-agent vs per-time-window). Recommend: defer until the 1-month volume actually appears.
- **Dev token strategy** for genuinely-isolated parallel session testing (shared dev Comms vs per-session token) — decide in AB#344's live verification.
- **Observability surface** (pending count, resume latency, timeout/deny rates) — minimal counters first; dashboard later.

## Sources (research phase, 12)

Telegram official: Bot API, webhooks, FAQ (rate limits, secret_token, IP ranges, one-consumer/409) — L1. grammy.dev / gramio.dev (flood, webhook, callback) — L2. LangChain/LangGraph HITL `interrupt`/checkpoint docs; Anthropic "framework for safe agents" (plan-level approval, zero-trust tiers) — L1. n8n / mastra / changkun.de / agentsyncx (notify-vs-approve, fatigue-as-attack, reversibility tiering, attribution) — L2. Telegram secret_token hardening + the missing-secret-accepted CVE class; Invicti webhook best-practice (nonce/expiry) — L1/L2.
