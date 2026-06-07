# Bidirectional Agent Control Plane over Telegram — Research (phase 1)

> Phase 1 (`/internet-research`, 22 sources via 3 parallel agents) of the new "you → agent" requirement
> (command/converse with running agents + spawn new ones from Telegram, when away). Feeds a
> foresight + Vagin + critic pass, then implementation tasks. The existing one-way HITL gate
> (agent → human approval, ADR-0006) is the *reverse* of this.

**TL;DR:** This is mostly a **buy/adopt, not build** problem — **Anthropic ships an official remote-control
path** (claude.ai/code + mobile app + **Channels** for Telegram/Discord/iMessage), and there are
**multiple mature community tools** (cc-connect ~11.7k★, vibe-remote, claude-code-telegram ~2.7k★) that
already do Telegram↔Claude-Code with multi-project routing. The genuinely hard/dangerous part is **not**
the plumbing — it's the **security surface**: a chat channel that can spawn or steer a shell-wielding
agent is a direct **remote-code-execution** primitive, and one-shot prompt injection bypasses
human-in-the-loop entirely.

## Key findings

### Direction 1 — Send input INTO an already-running agent (steer mid-task)
- **The sanctioned way for Claude specifically is streaming-input mode** (Agent SDK `ClaudeSDKClient` / CLI `--input-format stream-json`): stdin stays open, you yield more user messages over time, with **queued messages + mid-task interruption**. A *running* session accepts input this way.[^stream] One-shot `claude -p` does **not** — its "continuity" is faked by reloading state into a *new* process via `--continue`/`--resume`.[^stream][^headless] (The CLI's input NDJSON format is under-documented — issue #24594 closed "not planned"; prefer the SDK.[^issue])
- **For any pty-owning interactive agent, `tmux send-keys -t <pane> 'text' Enter` is the de-facto mechanism** — the tmux server injects keystrokes into the pane's pseudo-terminal as if typed, works detached/over-SSH.[^tmux][^tmuxkeys] **This is what the user's wmux `terminal_send` already does.** Bare FIFO/pipe→stdin does **not** reliably steer interactive programs (tty-mode/EOF/desync issues).[^pty][^fifo]
- **MCP and A2A are *indirect*:** MCP servers can push notifications to a connected agent but it's not a "drop a new instruction in the task queue" bus;[^mcp] A2A delivers `message/send` to an agent that *implements an A2A server*, with an `input-required` state for mid-task input + SSE streaming/push.[^a2a] Neither works on an arbitrary CLI process the way tmux does.

### Direction 2 — Spawn a NEW agent/task from a chat command
- **`claude -p "<task>"` (headless) is the spawn primitive;** the **Agent SDK** embeds the same loop (structured output, `session_id`, cost in JSON) for a server to spawn without shelling out.[^headless]
- **Managed triggers exist:** Claude **Routines** run saved configs on Anthropic's cloud via **Scheduled (cron, ≥1h)**, **API (bearer-token HTTP POST)**, or **GitHub** events; **GitHub Actions** is the self-hosted `cron → claude -p` alternative.[^routines][^headless]
- **`--bare` is a security-relevant default for scripted spawns** — it skips auto-loading hooks/skills/MCP/CLAUDE.md so ambient host config can't silently run; pair with `--allowedTools` + `--permission-mode`.[^headless]

### Direction 3 — Existing chat-control-plane tools (the "don't build" evidence)
- **Anthropic official:** **Remote Control** bridges a *local* session to claude.ai/code + the mobile app (CLI polls **outbound-only — no inbound ports**); **server mode runs up to 32 concurrent sessions** addressable by title. **Channels** explicitly turns Telegram/Discord/iMessage into an event source into a local session. Plus **Slack** (`@Claude`, cloud), **Dispatch** (mobile→spawn), **Routines**.[^remote]
- **Community (Telegram-first):** **cc-connect** (~11.7k★, "one process, multiple projects", `/switch`, Telegram long-poll + Slack/Discord);[^ccconnect] **vibe-remote** ("AI agent army", each chat scope = isolated workspace, `AgentName:` switch);[^vibe] **claude-code-telegram** (~2.7k★, whitelist auth, dir sandboxing, permission approvals, optional project↔forum-topic binding).[^cctg]

### Direction 4 — Routing a reply to the RIGHT agent of many
- **The field converged on "native thread/topic primitive = session key":** Telegram **`message_thread_id`** (forum topics) / `callback_data` for correlation; Slack `thread_ts`; Discord per-channel+thread keys — *no separate registry needed*.[^tgapi][^openclaw]
- **Per-channel binding + per-thread isolation** is the low-complexity default; **`/switch`/`AgentName:` prefix** is the manual override; **mention-gating (`requireMention`)** is the load-bearing trick that stops bots answering every message in a shared thread.[^vibe][^openclaw] One-bot-many-agents = addressing complexity (routing bugs strand replies[^openclawissue]); one-bot-per-agent = ops overhead.

### Direction 5 — Security (the load-bearing risk)
- **chat → agent → shell is an RCE surface; one-shot prompt injection bypasses HITL** (executes in a single message, no approval step).[^tob]
- **Allow-listing commands is "fundamentally a losing battle"** — allowlisted `find`/`git`/`go test` carry flags that re-enable execution; **sandboxing is the primary control** (containers/WASM/OS sandbox), plus a **facade** (validated handlers, `--` before user input, `shell=False`).[^tob]
- **ChatOps authz musts:** verify the chat-platform request signature + **reject replays >5 min** (Slack HMAC pattern);[^slack] **per-user identity → deny-by-default RBAC, not a shared bot credential** (the classic StackStorm flaw);[^nzlosh][^rundeck] scope command *visibility* per user (don't leak `help`);[^sshelp] **audit everything**.[^rundeck][^sre]

## Recommended architecture (for THIS setup: Comms + wmux + AQueenApp, solo, localhost)
1. **Adopt, don't rebuild the transport.** The strongest fit is **Anthropic Remote Control + Channels** (official, outbound-only, mobile app, 32-session server mode) — or a community bridge (**cc-connect**/**vibe-remote**) if you want Telegram-native multi-project now. Reserve custom build for the *glue*, not the plumbing.
2. **Steer running sessions via what you already have:** **wmux `terminal_send`** (= tmux send-keys) is the injection lever for live panes; the **Claude streaming-input SDK** is the clean path if you run sessions via the SDK.
3. **Spawn via `claude -p --bare --allowedTools …`** behind the Comms broker (it already owns the Telegram side + the single-chat allowlist = your ChatId).
4. **Address by Telegram forum topics** (`message_thread_id`) — one topic per agent/project; `callback_data` already carries correlation (Comms does this).
5. **Security is the build, not the plumbing:** sandbox the executor, `--bare` + minimal `--allowedTools`, the single-ChatId allowlist as authz, audit every spawn/inject. Treat the chat as an untrusted RCE entry point.

## Caveats
- **Security claims are strong and recent** (Trail of Bits, 2025-10) — they *constrain* the recommendation: do **not** ship Telegram→spawn-with-shell without a sandbox + minimal tool surface. This is the load-bearing risk, not a footnote.
- **Streaming-input CLI format is under-documented** (#24594 not-planned) — prefer the SDK; the raw NDJSON is reverse-engineered.[^issue]
- **★ counts / product features** are from repo/doc pages at one date — re-verify before committing (fast-moving; some community tools may rot).
- **Anthropic's Remote Control / Channels feature set** is from its docs page; verify availability on your plan.

## Recommendation
**Lead with adopt + a thin secure glue, not a from-scratch build.** The plumbing is solved (official + ~12k★ community). The *only* thing worth building yourself is the **secure spawn/steer glue** that fits your existing Comms broker + wmux + single-chat authz — and its hard part is **sandboxing + least-privilege**, because chat→agent→shell is RCE. Concretely: (1) evaluate Anthropic Remote Control/Channels first; (2) if Telegram-native multi-project is needed now, trial cc-connect or vibe-remote; (3) only then consider extending Comms into a bidirectional broker — and if you do, the spawn path must be sandboxed + `--bare` + ChatId-allowlisted + audited. Foresight + Vagin + critic should weigh **build-vs-adopt** and **the RCE blast-radius** as the two decisions that matter.

## Sources
[^stream]: Claude Agent SDK — streaming vs single input mode (queued msgs, interrupt) — https://code.claude.com/docs/en/agent-sdk/streaming-vs-single-mode (2026-06)
[^headless]: Claude Code headless (`claude -p`, `--bare`, `--allowedTools`, `--permission-mode`, output formats) — https://code.claude.com/docs/en/headless (2026-06)
[^issue]: claude-code #24594 — `--input-format stream-json` undocumented, closed not-planned — https://github.com/anthropics/claude-code/issues/24594 (2026-06)
[^tmux]: tmux(1) man page — send-keys, -t, control mode — https://www.man7.org/linux/man-pages/man1/tmux.1.html (2026-06)
[^tmuxkeys]: tmux send-keys usage/quirks — https://tmuxai.dev/tmux-send-keys/ (2026-06)
[^pty]: pty vs pipes, expect/pdip — http://www.rkoucha.fr/tech_corner/pty_pdip.html (2026-06)
[^fifo]: FIFO reliability pitfalls — https://blog.afoolishmanifesto.com/posts/i-avoid-named-pipes/ (2026-06)
[^mcp]: MCP architecture — bidirectional transport, server→client notifications — https://modelcontextprotocol.io/docs/learn/architecture (2026-06)
[^a2a]: A2A spec — message/send, Task lifecycle (input-required), streaming + push — https://a2a-protocol.org/v0.2.5/specification/ (2026-06)
[^routines]: Claude Code Routines — scheduled/API(bearer)/GitHub triggers — https://www.builder.io/blog/claude-code-routines (2026-06)
[^remote]: Anthropic — Remote Control, Channels, Slack, Dispatch, Routines, server capacity 32 — https://code.claude.com/docs/en/remote-control (2026-06)
[^ccconnect]: cc-connect — multi-platform/multi-project bridge, `/switch` — https://github.com/chenhg5/cc-connect (2026-06)
[^vibe]: vibe-remote — chat-scope-as-workspace, per-channel binding, `AgentName:` switch — https://github.com/cyhhao/vibe-remote (2026-06)
[^cctg]: claude-code-telegram — whitelist auth, dir sandbox, permission approvals, project-thread topics — https://github.com/RichardAtCT/claude-code-telegram (2026-06)
[^tgapi]: Telegram Bot API — `message_thread_id` forum topics, `callback_data`/`answerCallbackQuery` — https://core.telegram.org/bots/api (2026-06)
[^openclaw]: OpenClaw multi-agent — binding ladder, thread-key formats, mention-gating — https://docs.openclaw.ai/concepts/multi-agent (2026-06)
[^openclawissue]: OpenClaw #15836 — real-world one-bot-many routing failure — https://github.com/openclaw/openclaw/issues/15836 (2026-06)
[^tob]: Trail of Bits — prompt-injection→RCE, sandbox-first, facade, why allowlists fail — https://blog.trailofbits.com/2025/10/22/prompt-injection-to-rce-in-ai-agents/ (2025-10-22)
[^slack]: Slack — verify request signature, 5-min replay window, constant-time compare — https://docs.slack.dev/authentication/verifying-requests-from-slack/ (2026-06)
[^nzlosh]: ChatOps authN/RBAC — per-user token vs shared bot credential — https://medium.com/@nzlosh/chatops-authentication-and-role-based-access-control-for-err-stackstorm-7f7f57032ade (2026-06)
[^rundeck]: Rundeck — deny-by-default aclpolicy, per-action authz, audit log — https://docs.rundeck.com/docs/administration/security/authorization.html (2026-06)
[^sshelp]: hubot-stackstorm #195 — `help` visibility leak / per-user command scoping — https://github.com/StackStorm/hubot-stackstorm/issues/195 (2026-06)
[^sre]: ChatOps in DevSecOps — RBAC + audit + retention — https://sreschool.com/blog/comprehensive-tutorial-on-chatops-in-devsecops/ (2026-06)
[^stackstorm]: StackStorm ChatOps — chat as thin front-end to RBAC job engine — https://docs.stackstorm.com/chatops/chatops.html (2026-06)
