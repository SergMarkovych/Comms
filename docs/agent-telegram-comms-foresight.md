# Agent ↔ Telegram Comms — Strategic Foresight (AB#342, phase 2)

> Phase 2 of AB#342 = the `/branching-strategic-foresight` (Deep Mode) pass on the staged
> architecture from phase 1 (`agent-telegram-comms-architecture-research.md`). Feeds the Vagin
> idea pass (phase 3) and the critic (phase 4), then the ADR.

## The decision under analysis
Stage the architecture: ship the **cheap human-scaling increment** now (agent-identity + tool +
args + risk-tier in the `ApprovalRequest`; `callback_data` reply correlation; inline approve/deny;
default-deny on timeout; risk-tiering), and **defer the heavy transport infra** (webhook→200-ack→
queue→N stateless consumers; shared outbound rate-limiter; idempotent inbox on `update_id`;
transactional outbox; one-vs-many bots) until volume/concurrency justifies it.

## Headline finding (the load-bearing reframe)
**The binding constraint is the HUMAN, not Telegram.** The phase-1 "scale upgrades" all solve
*Telegram throughput* — a problem the internal 1-human / 1–5-agent use case **may never have**
(outbound is unlimited-concurrent on one bot; only inbound `getUpdates` is single-consumer, and
only Comms polls it). What actually breaks first is **approval fatigue** (rubber-stamping past
~10 prompts → a wrong action ships) and **human-as-bottleneck** (N agents blocking on one human).
So the cheap increment is **most likely the whole thing**, and the heavy infra is a **separate
product bet** (Comms-as-a-service), triggered by 429/burst/2nd-human/multi-tenant — *never* by
"we added a 4th agent."

## What breaks first, by horizon
- **1d–1w (1–3 agents, human-paced):** nothing structural. Risk = ruleset wrong (too noisy → you
  disable it; too quiet → a bad action slips ungated).
- **1m (3–5 agents):** approval fatigue is the dominant risk; rubber-stamping begins. The only
  409 risk is running **two Comms instances** on one bot (local dev + a hosted run) — a single-
  instance invariant kills it.
- **3m (5+ / busy):** human-as-bottleneck is the wall. Telegram rate limits bite only on a
  notify-storm (→ shared outbound limiter), not on human-paced approvals.

## Top counter-moves (full table in the turn log / to fold into the ADR)
- Fatigue → blind tap: **risk-tier (auto/ask/block), auto-approve low, show the REAL payload on
  high-risk** (don't paraphrase destructive ops), gate-off only with a logged reason.
- Human offline → stall: **default-deny on timeout (Comms has it)** + async-park the risky action
  while the agent proceeds on safe work (build this lever only when concurrent-blocks observed).
- 409 (2 Comms instances): single-instance invariant + `getWebhookInfo`/poller-health check + a
  loud log on 409.
- 429 notify-storm: shared outbound limiter honoring `retry_after` (build when notify volume rises).
- Misleading-summary → wrong Confirm: full command/diff on high-risk tiers; typed-confirm for the
  top tier.

## Smallest strategic test (1 week, measured)
Turn the AB#343 gate on for one agent with a 3-tier ruleset; add agent-identity + risk-tier to the
`ApprovalRequest`; run 2 agents; **log prompts/session + concurrent-blocks + timeout-denies.**
- **Success:** gate stays ON all week; <10 prompts/session; zero wrong actions.
- **Failure:** you disable it / rubber-stamp / an undiagnosable stall.
- **Kill heavy infra:** volume stays human-paced + single-human → webhook/queue/outbox/multi-bot
  stays unbuilt indefinitely.
- **Pivot to heavy infra:** a 429, sustained >30 notifies/sec burst, a 2nd human approver, or
  Comms-as-a-product.

## Recommendation
**Continue** the cheap increment (+ risk-tiering); **Test-as-MVP** the 1-week measured run;
**Pause/Kill** the heavy infra, gated on a *product pivot*, not fleet growth.
**Flips to "build heavy infra" iff:** machine-burst approval volume (sustained >30/s or a 429),
a second human approver, or multi-tenant Comms. Absent those, heavy infra is over-engineering.
