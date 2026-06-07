# Agent Control Plane — Strategic Foresight (phase 2)

> Phase 2 (`/branching-strategic-foresight`, Deep Mode) on the build-vs-adopt fork from phase 1
> (`agent-control-plane-research.md`). Feeds the Vagin pass + critic + implementation tasks.

## The fork
(A) Adopt Anthropic Remote Control/Channels · (B) Adopt a community bridge (cc-connect/vibe-remote) ·
(C) Build a custom bidirectional Comms control plane · (D) Minimal glue on what we have (wmux
terminal_send + a tiny ChatId-gated claude -p / AQueenApp command) · (E) phone SSH + wmux.

## Load-bearing finding
**The danger was never the plumbing — "spawn a shell-wielding agent from my phone" is a remote-code-
execution primitive.** Prompt-injection->RCE bypasses HITL; allow-listing is "a losing battle". So the
design rule is **steer/command, don't shell-spawn-from-chat** unless it is sandboxed + `--bare` +
minimal `--allowedTools` + single-ChatId authz + routed through the existing approval gate. Build almost
nothing; adopt the transport; spend the engineering on the **blast radius**.

## SPLIT recommendation (per branch)
- **Claude Code remote control -> ADOPT (Continue / Test-as-MVP `A`).** 30-min test of Anthropic Remote
  Control from the mobile app; do NOT rebuild what Anthropic ships free + maintains + secured.
- **Steer a running session -> use what we have (`E`/`D`):** wmux `terminal_send` (= tmux send-keys, we
  own it) + a phone SSH client. Zero build.
- **AQueenApp remote command -> MINIMAL glue (`D`, Test-as-MVP):** a tiny ChatId-gated Comms endpoint
  that feeds our OWN runtime a goal (no shell spawn). The only justified build, because no product
  controls a custom runtime.
- **Custom bidirectional control plane (`C`) -> KILL.** Rationalization: reinvents free prior art +
  makes us the owner of an RCE surface.

## Smallest test (zero/near-zero code)
48h: (1) enable Anthropic Remote Control, drive a Claude session from the phone; (2) phone SSH + wmux ->
`terminal_send` into a pane + `claude -p` a new task. 1-week: only if still needed, a single ChatId-gated
Comms `/command -> AQueenApp goal` endpoint (no shell). Kill the custom build if A+SSH cover it (they
likely do). Pivot to a thin bridge only if Anthropic Remote Control is unavailable AND community tools
don not fit AND SSH+wmux is too clumsy for daily away-use.

## Counter-moves (top)
- RCE via spawn-from-chat: sandbox executor + `--bare` + minimal tools + single-ChatId + route spawns
  through the approval gate; audit every spawn; panic-stop / token-revoke.
- Build-as-rationalization: adopt A; cap custom to AQueenApp glue; if you are writing Telegram routing
  code, stop.
- Vendor lock-in (adopt is a preview): keep the dependency thin; SSH+wmux is the no-vendor floor.

## Flips to "build more" only if
Anthropic Remote Control is NOT on the plan AND community tools do not fit AND SSH+wmux is too clumsy —
then a thin, sandboxed, ChatId-gated Comms bridge is justified. Otherwise building the transport pays
twice for a bigger attack surface.
