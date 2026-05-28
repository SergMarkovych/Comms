# ADR 0002 — Telegram via Telegram.Bot, inline-keyboard callback correlation

- Status: **Accepted**
- Date: 2026-05-28
- Deciders: Serg
- Tracking: AB#228

## Context

Channel #1 for Comms (see [ADR-0001](0001-comms-layer-shape.md)) is Telegram. The
hero use-case is a yes/no approval: send a human a question, capture their
confirm/deny, and route that answer back to the waiting caller. This requires
three things from the channel:

1. A way to send a message with discrete confirm/deny affordances.
2. A way to receive the human's choice as a structured event, not free text.
3. A way to **correlate** that choice back to the exact pending request that
   triggered it — across processes, and even if the original caller is no longer
   live (the wait/resume mechanics are covered in
   [ADR-0003](0003-durable-row-tcs-wait-resume.md)).

Telegram's Bot API supports inline keyboards: buttons attached to a message,
where each button carries a `callback_data` payload that Telegram echoes back to
the bot when the human taps it. That `callback_data` is the natural correlation
carrier, but it has constraints — it is **at most 64 bytes** and it is
client-controllable in transit, so it must not be trusted blindly.

## Decision

- **Client library: `Telegram.Bot`** (the Bot API client). MIT-licensed,
  net10-compatible, the de-facto standard .NET Telegram client. Comms wraps it
  behind `INotificationChannel` (keyed by channel id) so Telegram specifics never
  leak past the channel seam.

- **Confirm/deny = inline-keyboard callback buttons.** An `AskAsync` request is
  sent as a Telegram message with an inline keyboard whose buttons map to the
  request's choices (yes/no at minimum). The human taps a button; Telegram
  delivers a `callback_query` to the bot.

- **An opaque, signed correlation token rides in `callback_data`.** When the
  request is sent, Comms mints a correlation token via `ICorrelationTokenService`
  and embeds it in each button's `callback_data`. The token is:
  - **opaque** — it carries no business meaning, only an identifier the
    pending store can resolve;
  - **signed** — verified on the way back so a forged or tampered
    `callback_data` is rejected before it can resume any request;
  - **≤ 64 bytes** — to fit Telegram's `callback_data` limit. The signing scheme
    must stay within that budget.

  On the inbound path the handler verifies the signature, extracts the request
  identifier, and hands off to the wait/resume mechanism. An invalid or
  unverifiable token is a logged no-op.

- **Webhook (prod) / long-poll (dev) is config-selected.** The transport for
  receiving updates is chosen by `Channels.<id>.Mode`:
  - `Webhook` — Telegram pushes updates to a public HTTPS endpoint; used in
    production where an inbound URL is reachable.
  - `LongPoll` — the bot pulls updates via `getUpdates`; used in development
    where there is no public endpoint.
  Both feed the same inbound handler and the same correlation/verify path. The
  choice is config, not code.

## Consequences

- **One bot token = one inbound consumer.** Telegram delivers each update to
  exactly one consumer of a given bot token (a webhook URL or a single
  long-poll loop). Two processes polling the same token will fight over updates.
  Therefore **parallel dev sessions each need their own dev bot token** — this is
  a direct, expected consequence of the Telegram delivery model, not a bug.
- The signed-token requirement constrains the signing scheme to ≤ 64 bytes total
  inside `callback_data`; the token service owns that budget.
- Telegram coupling is contained to one `INotificationChannel` implementation;
  adding a second channel (see the README "add a new channel" section) does not
  touch this ADR.
- Inbound correlation depends on the token surviving the round trip unchanged
  except for the human's choice; the choice (which button) is carried alongside
  the token in `callback_data`, so the inbound handler learns both *which
  request* and *which answer* from a single verified payload.

## Reversal

Switching Telegram clients (away from `Telegram.Bot`) is contained behind
`INotificationChannel`. Switching the correlation mechanism (away from
signed-token-in-`callback_data`) would touch both the send and inbound paths of
the Telegram channel but nothing above the channel seam. The webhook/long-poll
choice is reversible per environment by config alone.
