# ADR-0006 — Agent ↔ Human (Telegram) HITL communication architecture

- **Status:** Proposed (AB#342)
- **Date:** 2026-06-07
- **Deciders:** Comms owner
- **Supersedes / relates:** builds on Comms's domain-blind `ApprovalRequest`/`Answer`,
  `SqlitePendingRequestStore`, `OnTimeout=Reject`, webhook+long-poll; pairs with the Claude Code
  approval gate (AB#343) and AQueenApp's `CommsApprovalGate` (AB#226).
- **Inputs (in-repo):** `docs/agent-telegram-comms-architecture-research.md` (research, 22 sources),
  `docs/agent-telegram-comms-foresight.md` (foresight), `docs/agent-telegram-comms-vagin-ideas.md`
  (idea pass + bowtie), and the `/critic-senior` pass (turn log).

## Context
One human supervises 1–5+ parallel autonomous agents (the AQueenApp .NET runtime + parallel Claude
Code coding agents) that funnel approval/notification requests through one shared Comms service over
one Telegram bot (long-poll today). The question: how to architect this as the fleet and approval
volume grow.

Two evidence-backed findings reframed the problem:
1. **The binding constraint is the human, not Telegram.** Outbound sends are unlimited-concurrent on
   one bot; only inbound `getUpdates` is single-consumer (and only Comms polls it). The rate limits
   (~1/s per chat, ~30/s global) bite only on a notify-storm, not on human-paced approvals. So the
   transport "scale upgrades" solve a problem the internal use case may never have. What breaks first
   is **approval fatigue** (rubber-stamping past ~10 prompts → a wrong action ships) and
   **human-as-bottleneck**.
2. **The gate must classify risk — never the agent.** (Critic, BLOCKING.) The gate exists to interpose
   a human between an *untrusted* agent and a consequential action; letting that agent self-declare
   `low` to skip the human hands the keys to the party being guarded. A buggy agent does it by
   accident; a prompt-injected one on purpose.

## Decision
**Stage the architecture. Ship the cheap human-throughput increment; defer the transport scale-infra
indefinitely (gated on a product pivot, not fleet growth); but treat 409/single-instance safety as
non-deferrable.**

### Build now (the cheap increment)
1. **Self-describing `ApprovalRequest` envelope** — carry agent-id, tool, resolved args, request-id,
   and the **gate-computed risk-tier**. The agent MAY include a declared tier, but it is
   **escalate-only**: it can *raise* risk (force a human) and can **never lower** the gate's
   classification.
2. **The GATE classifies risk on the resolved tool+command** (the model AB#343's
   `comms-approval-gate.ps1` + `approval-rules.json` already implement), into 3 tiers:
   - 🟢 **auto-approve** — ONLY provably non-mutating / non-exfiltrating actions, evaluated on the
     *actual arguments* (no shell metacharacters, path traversal, or network pipe). Whitelisting by
     tool *name* is forbidden (arg-smuggling).
   - 🟡 **ask** — the **default for anything not provably safe**; human taps Confirm/Deny in Telegram.
   - 🔴 **block / ask-with-full-payload** — destructive patterns; show the *real* command/diff, never a
     paraphrase; consider typed-confirm for the top tier.
3. **`callback_data` carries the request-id** → O(1) reply→request correlation; guard the pending row
   with optimistic concurrency so a double-tap can't double-resolve.
4. **Fatigue reduction comes from fast asks + batching + glanceable identity/colour — never from
   widening auto-approval into anything risky.** (Critic: asymmetric stakes.)
5. **`recent-approval-skip`** scoped tightly to *same agent + same tool + same args* within a short
   window (minutes) — never "approved anything from this agent → skip."
6. **409 / single-Comms-instance safety (non-deferrable):** a single-instance invariant, a
   `getWebhookInfo`/poller-health check before polling, and a **loud** alert on 409 (silent
   receive-death is the trap). Fail directions stay safe: gate fails **open to "ask"** (→ manual,
   never silent-allow); receive-death sends high-tier to timeout→**deny** (stall = annoying but safe).

### Defer (gated on a product pivot, not fleet growth)
Webhook→200-ack→internal queue→N stateless consumers; shared outbound token-bucket limiter; idempotent
inbox on `update_id`; transactional outbox; one-vs-many bots. **Keep the seams** (don't foreclose them)
so "defer" never becomes "can't." Build trigger: a 429 / sustained >30 notifies/sec, a **second human
approver**, or Comms-as-a-product / multi-tenant.

## Consequences
- (+) One human can supervise the fleet from Telegram with low fatigue; routine ops flow, risky ops
  gate, destructive ops show their payload.
- (+) Auto-approval cannot be gamed by a misbehaving/injected agent (gate classifies; agent escalate-only).
- (+) Reuses everything Comms already has (durable store, Reject-on-timeout, the AB#343 hook's
  server-side classification); minimal new surface.
- (−) Every consequential action waits on a human (latency) — accepted; it's the point.
- (−) The risk-tier ruleset is the load-bearing component (see bowtie) — must ship conservative and
  widen only on logged data.
- (−) Long-poll single-instance constraint persists; mitigated by the 409 safety above, not removed.

## Bowtie (load-bearing risk)
**Knot:** the risk-tier ruleset is wrong → too noisy (gate disabled) or too quiet (destructive
auto-approves). **Prevention:** conservative defaults (unknown→ask, destructive→block-with-payload);
gate-classified (agent escalate-only); log prompts/session + every auto-approve from day 1.
**Plan B:** `OnTimeout=Reject` (exists) + fail-open-to-ask (AB#343, exists) + a panic "deny-everything"
toggle + near-miss → auto-tighten all tiers + alert.

## Validation / cheapest invalidating experiment
Unit test: feed the gate `{tool: Bash, command: "rm -rf /x", declared_tier: "low"}` → it must NOT
auto-approve (gate classification overrides the label). Then a 1-week measured run (AB#344-adjacent):
gate on for 1–2 agents, **log prompts/session + concurrent-blocks + timeout-denies.**
- **Success:** gate stays ON all week; <10 prompts/session; zero wrong actions.
- **Kill heavy infra:** volume stays human-paced + single-human.
- **Pivot to heavy infra:** 429 / sustained burst / 2nd human / multi-tenant.

## Alternatives considered
- **Agent-declared tiers gate auto-approval** — REJECTED (critic BLOCKING): self-defeating; trusts the
  guarded party to grade itself.
- **Build the full transport infra now** — REJECTED: solves Telegram throughput, which the internal
  case may never hit; premature per the foresight. Re-open on the build triggers above.
- **Do nothing (raw request/answer)** — REJECTED: the blind-tap → wrong-action risk is live at any
  volume; no fatigue control.
