# Two-way Human <-> AQueenApp Comms over Telegram — Vagin Pass (phase 3)

> Phase 3 (`/vagin-idea-system`: 150 ideas -> six-filter -> bowtie) scoped to two-way comms with
> AQueenApp through the existing Comms broker. Survivors + bowtie feed the implementation tasks.

## Survivors (>=40/60) — the design
| Idea | Role |
|---|---|
| **`AskInput` request type** (free-text answer) alongside `ApprovalRequest` (choices) | core — the real gap (dialogue, not just yes/no) |
| **AQueen long-polls a Comms `/inbox`** for the human's messages (pull, not push) | core — the inbound path |
| **One Telegram forum topic per run = its conversation** (`message_thread_id`) | addressing one of N runs |
| **Reuse `callback_data`/correlation** so a reply routes to the right run | already exists in Comms |
| **`/goal <text>` = remote START/launch of an AQueen run** | remote launch |
| **Slot-fill answers (menu/value) before free-text** — most answers are a choice/value | fatigue + safety |
| **Plan/preview -> human approves/edits -> AQueen acts** | clearance + preview |
| **Per-question deadline -> safe PAUSE (never act) on timeout** | safety core |
| **3 explicit message kinds only: goal / answer / control (`/stop /pause /status`)** | scope discipline |
| **Policy presets** ("always the smaller diff") so AQueen asks less | v2 |

Archived: voice-note answers, AQueen-learns-to-stop-asking (ML-ish) — later.

## Bowtie
**KNOT:** free-text from Telegram becomes an instruction AQueen acts on -> a malformed / misunderstood /
(if Telegram compromised) malicious message drives a wrong or harmful action.

**Prevention (left):**
1. Slot-fill > free-text: AQueen asks for a specific choice/value, not an open essay.
2. Echo-and-confirm + every action stays INSIDE the ExecutionContract (Read/Edit/RunTests/List,
   approval-gated) -> free-text sets a GOAL, never a raw shell command -> no RCE surface.
3. ChatId-only authz + risky verbs (goal/redirect/stop) route through the existing approval gate.

**Plan B (right):**
1. Per-question deadline -> safe PAUSE, never guess-and-act; re-ask on resume.
2. `/stop` + panic-kill halts a run (or all) instantly.
3. The whole conversation = audit (per-run topic + Comms pending store) -> traceable + revertable.

**Sanity:** both wings full. Free-text is for goals + slot-answers, never raw commands; ExecutionContract
+ ChatId + deadline-to-pause are the guardrails.

## Net for the tasks
Build, on Comms: (1) an `AskInput` request (free-text/slot answer) + the human-reply path; (2) a Comms
`/inbox` AQueen long-polls for goals/answers/controls; (3) per-run Telegram topic addressing; (4) the
3-verb vocabulary (`/goal /answer /control`); (5) ChatId-only authz + deadline->safe-pause; (6) AQueen
consumes it (start-on-/goal, pause-on-question, resume-on-answer) inside its ExecutionContract. Everything
heavier (policy presets, voice, learning, multi-human) is v2+.
