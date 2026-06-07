# Agent ↔ Human (Telegram) Communication Architecture — Research (AB#342, phase 1)

> Phase 1 of AB#342 = the `/internet-research` pass. Phases 2–4 (`/branching-strategic-foresight`,
> `/vagin-idea-system`, `/critic-senior`) refine this into the committed ADR. Treat the recommended
> architecture below as evidence-grounded input, not the final decision.

**TL;DR:** For one human supervising 1–5+ parallel agents through a shared Comms service, the
evidence points to: **one bot token, webhook ingress (not long-poll) behind a fast 200-ack + an
internal queue, idempotent on `update_id`, a durable per-request "waiting-for-human" state (saga),
a shared outbound rate-limiter, agent-identity carried *in every approval message*, replies
correlated by `callback_data`, and risk-tiered approvals with default-DENY on timeout.** This
largely **validates Comms's current design** (domain-blind `ApprovalRequest`/`Answer`, durable
`SqlitePendingRequestStore`, `OnTimeout=Reject`, webhook + long-poll modes) and identifies the
scale upgrades.

## Key findings

### Transport (one bot, webhook vs long-poll)
- Webhook and long-poll are **mutually exclusive at the receive layer** — a set webhook disables `getUpdates` entirely.[^tg-api]
- **Long-poll is single-consumer**: two pollers on one token → `409 Conflict: terminated by other getUpdates request`. Causes: two envs sharing a token, a stale webhook, replicas>1, a manual run beside a service.[^409][^gramio][^grammy]
- **Outbound vs inbound split is the key insight for "one bot, many agents":** *outbound* (agents → user) is plain stateless HTTPS and supports **unlimited concurrent producers** on one token; only *inbound* (`getUpdates`) is single-consumer. So many agents can SEND through one bot freely; only the RECEIVE path must be singular.[^tg-api][^gramio]
- **At scale, prefer webhook → single ingress → 200-ack-fast → internal queue → N stateless consumers** (Telegram "doesn't care how many servers are behind the URL"). Long-poll is fine only for a single 24/7 instance or local dev.[^medium][^grammy]

### Rate limits (per *bot token*, a shared fate)
- ~**1 msg/sec per chat**; **20 msg/min** per group; ~**30 msg/sec** global broadcast (paid broadcasts raise this).[^faq]
- A **429 is per token and blocks all the bot's traffic**, not one request — one shared bot is a single throttle/failure domain.[^faq]
- Correct handling: catch 429, honor `retry_after`, retry; funnel **all** producers through a shared outbound queue + per-chat and global token-bucket limiter.[^tg-api][^faq]

### Security (webhook)
- **`secret_token`** on `setWebhook` → sent as header `X-Telegram-Bot-Api-Secret-Token` on every call; verify it server-side to reject forged updates. **HTTPS mandatory** (ports 443/80/88/8443, TLS 1.2+, full chain).[^tg-api][^webhooks][^ptb]
- Defense-in-depth: Telegram source ranges `149.154.160.0/20` + `91.108.4.0/22` (subject to change), plus `ip_address` pin and `max_connections`.[^webhooks]
- *(Comms already wires `WebhookSecretToken` end-to-end per the AB#327 work; this confirms it as the correct primary auth, not optional.)*

### Delivery, idempotency, persistence
- **Exactly-once delivery is a myth**; target **at-least-once + idempotent processing**.[^edd]
- Dedup on **`update_id`** (monotonic); Telegram **re-sends** an update if the webhook isn't 200-acked fast (grammY default 10s) → duplicates are expected, so an **idempotent inbox** (`processed_events` unique constraint) is required.[^tg-api][^grammy][^edd]
- **Transactional Outbox**: write domain change + "send prompt" intent in one DB tx; a relay publishes after (at-least-once, preserves order, avoids 2PC).[^outbox]
- The **"waiting for human" state must be durable** (survives restart), with a **saga-level timeout** (not an HTTP timeout) and an active decision on expiry. *(Comms's `SqlitePendingRequestStore` + `OnTimeout=Reject` already embody this.)*[^saga][^aws-saga]

### Multi-agent identity, correlation, HITL
- Every agent framework (LangGraph `interrupt`/`Command`, OpenAI Agents `RunState`/interruptions, Claude `canUseTool`, AutoGen, CrewAI) shares one shape: **pause → ask human → resume the persisted run with a typed approve/edit/reject decision.** The **host app — not the framework — owns the (chat message ↔ pending request) mapping.**[^langgraph][^openai][^claude][^autogen][^crewai]
- For one chat serving many agents: **carry agent-id + tool + args + reasoning + request-id in the message**, and correlate the reply by an **explicit business id** (Telegram `callback_data`; Slack `thread_ts`) — *never* an engine-internal id.[^letta][^slack][^nservicebus]
- Guard the pending row with **optimistic concurrency (version/etag)** so a double-tap / re-delivery can't double-resolve.[^nservicebus]

### UX / approval fatigue (a real security failure mode)
- Past ~**10 prompts**, humans rubber-stamp "Approve" unread. Fix is **risk-tiering, not an AI reviewer**: auto-approve low-risk, batch medium-risk, interrupt only high-risk; plus contextual risk scoring and grouping.[^molten][^ddigest]
- **Always set a timeout with a SAFE default (deny/skip — never auto-approve sensitive)**, an offline backlog/queue when the human is away, and **escalation** to an alternate approver.[^letta]

## Recommended architecture (input to the ADR)
1. **One bot token**, **webhook** ingress (secret_token + IP allowlist + HTTPS), 200-ack immediately, push to a durable internal **queue**; N stateless consumers; dedup on `update_id` via an idempotent inbox. Keep long-poll only for local/single-instance.
2. **Shared outbound limiter** (per-chat 1/s, global ~30/s, honor `retry_after`) — all agents send through it.
3. **Durable saga per pending approval** (Comms already has the store) with a **business correlation id** in `callback_data`, optimistic concurrency, saga-level timeout → **default-deny + escalate**.
4. **Identity in the message** (which agent, tool, args, reasoning) so one human can supervise the fleet and reply unambiguously.
5. **Risk-tiered approvals** to prevent fatigue: auto/batch/interrupt by blast radius.
6. **Observability:** stamp a correlation id (≠ trace id) on every log line; W3C trace-context across the async hop for a one-query audit trail of requested → delivered → decided → acted.[^last9][^otel]
7. **One bot vs many:** one bot = ops-simple but shared-fate (a 429 or 409 hits everyone); many bots = rate-limit isolation + per-agent identity but N tokens/pollers/ops. **For 1–5 agents / one human, one bot + webhook + queue + in-message identity is right;** revisit many-bots only if isolation or per-tenant identity is needed.[^faq][^409]

## How this maps to Comms today
- **Confirmed correct:** domain-blind request/answer, `WebhookSecretToken` auth, durable pending store, `OnTimeout=Reject` (= the recommended default-deny), webhook **and** long-poll both supported.
- **Scale gaps to design:** webhook→queue→stateless-consumers (today LongPoll, single-consumer); a shared outbound rate-limiter; idempotent inbox on `update_id`; agent-identity + risk-tier carried in the `ApprovalRequest` (today `Severity` exists — extend with agent-id/tool/tier); inline `callback_data` correlation; transactional outbox for the send.

## Caveats
- Rate limits / security / API mechanics are from **official Telegram docs** (authoritative). The **webhook→queue scale pattern**, the exact 409 wording, and the **one-vs-many-bots rate-isolation** claims lean on practitioner/library sources — verify against the chosen library and re-check the IP ranges before firewalling (Telegram reserves the right to change them).[^medium][^409][^faq]
- HITL framework specifics are from each project's **primary docs**; the multi-agent correlation glue (message↔pending map) is the host's responsibility in all of them — it's the part Comms must own.
- This is phase-1 research only. Foresight (scale/time horizons), Vagin (idea generation + bowtie risk), and a critic pass still gate the final ADR.

## Recommendation
Adopt the recommended architecture as the **target**, but **stage it**: Comms already satisfies the single-instance core (LongPoll + durable store + Reject-on-timeout). The first scale increment that earns its keep is **agent-identity + risk-tier in the `ApprovalRequest` + `callback_data` correlation** (directly enables 1-human-many-agents and feeds Task B's hook). Defer webhook→queue + outbox + multi-bot until concurrency/volume justifies them (they're the foresight/critic phases' job to time). Do **not** add an AI "approval reviewer" — risk-tiering is the evidence-backed fatigue fix.

## Sources
[^tg-api]: Telegram Bot API reference (getUpdates, setWebhook, secret_token, retry_after, update_id) — https://core.telegram.org/bots/api (2026-06-06)
[^faq]: Telegram Bot FAQ — rate limits (1/sec chat, 20/min group, ~30/sec broadcast, paid broadcasts) — https://core.telegram.org/bots/faq (2026-06-06)
[^webhooks]: Telegram webhook guide — HTTPS/ports/IP ranges 149.154.160.0/20 & 91.108.4.0/22 — https://core.telegram.org/bots/webhooks (2026-06-06)
[^grammy]: grammY deployment types — long-poll vs webhook, sequential delivery, webhook-timeout redelivery — https://grammy.dev/guide/deployment-types (2026-06-06)
[^gramio]: GramIO webhook docs — 409 single-consumer, ack-to-advance, LB scaling — https://gramio.dev/updates/webhook (2026-06-06)
[^409]: node-telegram-bot-api issue #550 — real-world 409 "terminated by other getUpdates request" — https://github.com/yagop/node-telegram-bot-api/issues/550 (2024)
[^ptb]: python-telegram-bot Webhooks wiki — secret_token rationale, certs, ports — https://github.com/python-telegram-bot/python-telegram-bot/wiki/Webhooks (2026-06-06)
[^medium]: Architecting highly scalable serverless Telegram bots — webhook→queue→stateless consumers (practitioner) — https://medium.com/@erdavtyan/architecting-highly-scalable-serverless-telegram-bots-5da2bb8fab61 (2026-06-06)
[^langgraph]: LangChain/LangGraph human-in-the-loop — interrupt/Command resume — https://docs.langchain.com/oss/python/deepagents/human-in-the-loop (2026-06-06)
[^openai]: OpenAI Agents SDK human-in-the-loop — needsApproval, RunState interruptions — https://openai.github.io/openai-agents-js/guides/human-in-the-loop/ (2026-06-06)
[^claude]: Anthropic Claude Agent SDK — canUseTool, permission modes — https://code.claude.com/docs/en/agent-sdk/user-input (2026-06-06)
[^autogen]: Microsoft AutoGen human-in-the-loop — UserProxyAgent vs HandoffTermination — https://microsoft.github.io/autogen/stable/user-guide/agentchat-user-guide/tutorial/human-in-the-loop.html (2026-06-06)
[^crewai]: CrewAI human feedback in Flows — human_input / @human_feedback, structured outcomes — https://docs.crewai.com/en/learn/human-feedback-in-flows (2026-06-06)
[^letta]: lettabot tiered-approval design (issue #671) — identity-in-message, timeout, offline queue, escalation — https://github.com/letta-ai/lettabot/issues/671 (2026-06-06)
[^slack]: Slack agent docs — thread_ts as correlation key — https://docs.slack.dev/ai/developing-agents/ (2026-06-06)
[^molten]: Agent approval fatigue — >10 prompts = rubber-stamping, risk-tiering/batching — https://molten.bot/blog/agent-approval-fatigue/ (2026-06-06)
[^ddigest]: Approval fatigue / agent security — https://www.developersdigest.tech/blog/approval-fatigue-agent-security-bug (2026-06-06)
[^outbox]: Transactional Outbox pattern — at-least-once, idempotent consumer, ordering — https://microservices.io/patterns/data/transactional-outbox.html (2024)
[^edd]: Outbox/Inbox & delivery guarantees — exactly-once myth, idempotent inbox dedup — https://event-driven.io/en/outbox_inbox_patterns_and_delivery_guarantees_explained/ (2024)
[^nservicebus]: NServiceBus sagas — correlate by business property not internal id, optimistic concurrency, timeouts — https://docs.particular.net/nservicebus/sagas/ (2026)
[^saga]: Saga orchestration vs choreography — durable pending state, saga-level timeouts, default-deny/compensate — https://aloknecessary.github.io/blogs/saga-orchestration-vs-choreography/ (2025)
[^aws-saga]: AWS saga orchestration pattern — orchestrator owns per-instance persistent state + recovery — https://docs.aws.amazon.com/prescriptive-guidance/latest/cloud-design-patterns/saga-orchestration.html (2025)
[^last9]: Correlation id vs trace id — carry correlation id across async payloads — https://last9.io/blog/correlation-id-vs-trace-id/ (2025)
[^otel]: Structuring logs in OpenTelemetry — trace/correlation id on every line — https://oneuptime.com/blog/post/2025-08-28-how-to-structure-logs-properly-in-opentelemetry/view (2025)
