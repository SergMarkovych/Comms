# Agent ↔ Telegram Comms — Vagin Idea Pass (AB#342, phase 3)

> Phase 3 of AB#342 = `/vagin-idea-system` (150 ideas → six-filter → bowtie) on the **cheap
> increment** the foresight (phase 2) endorsed. Full 150-idea generation is in the turn log; this
> records the survivors + bowtie that feed the critic (phase 4) and the ADR.

## Survivors (≥40/60 on Pain·Fit·Novelty·Speed·Cost·Leverage) — the cheap-increment design

| Idea | Score | Role |
|---|---|---|
| **Self-describing `ApprovalRequest` envelope**: agent-id + tool + args + declared risk-tier + request-id | 51 | core |
| **3-tier auto / ask / block, color-coded 🟢🟡🔴** (agent declares its tier; Comms never guesses) | 52 | core |
| **Eliminate the per-action ask for whitelisted-safe tools** (the fatigue killer) | 53 | core |
| **request-id inside Telegram `callback_data`** → O(1) reply→request correlation | 50 | core |
| **Show the real command/diff (payload) on 🔴; one-line on 🟢** | 48 | core |
| **sudo-style "recent approval / approve-and-remember" skips re-ask** within a window | 49 | core |
| **Self-test "fake approval" drill** (already used to smoke-test AB#343) | 45 | ops |
| **Async-park the risky action; agent proceeds on safe work** | 44 | **v2** (build when concurrent-blocks observed) |
| **Near-miss tightens all tiers + alerts** (interconnected-alarm) | 43 | **v2** |

**Archived ("when we have money for nonsense"):** learned/ML thresholds (37), biometric top-tier (23),
voice/AR/NFC/blockchain/multi-human-quorum/agent-reputation (<30) — all real, all premature per the
foresight (the human, not Telegram, is the constraint).

## Bowtie

**KNOT:** the **risk-tier ruleset is wrong** → too noisy (you disable the gate) OR too quiet (a
destructive action auto-approves and ships). The single most fatal crack (same one the foresight
flagged).

**Prevention (left wing):**
1. Ship a **conservative default ruleset** — auto = read-only/whitelisted only; unknown → ask;
   destructive patterns → block-with-payload.
2. **Agent declares its own tier**; declared-high is never silently auto-approved (Comms never
   guesses risk).
3. **Log prompts/session + every auto-approve from day 1** (the foresight's 1-week measured test) —
   catch a wrong tier by data, not by incident.

**Plan B (right wing):**
1. **Default-deny on timeout** (`OnTimeout=Reject`, exists) + the gate **fails open to "ask"**
   (AB#343, exists) → a broken ruleset degrades to manual, never to silent-allow.
2. **Panic "deny-everything" mode** — one toggle hard-gates the whole fleet.
3. **Near-miss → auto-tighten all tiers + alert** — one slip narrows tiers and pings you.

**Doc location:** the ADR (`docs/adr/`) + the ruleset (`hooks/approval-rules.json`, exists).

**Sanity:** both wings full → ready. *No heroism on a wrong ruleset: ship conservative, widen on data.*

## Net for the ADR
The cheap increment = **a self-describing, agent-declared-tier, color-coded approval envelope with
whitelist-safe auto-approval, payload-on-high, recent-approval-skip, and callback_data correlation**
— all building on Comms's existing domain-blind request/answer + `OnTimeout=Reject`. Everything heavier
(async-park, near-miss-tighten, then webhook/queue/outbox/multi-bot) is explicitly v2+, gated by the
foresight's trigger signals, not built up front.
