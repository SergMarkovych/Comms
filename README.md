# Comms

A config-driven, multi-channel communications library for .NET 10.

Comms lets an app or agent send a notification or **ask a human a question over a
channel and await the answer**. The hero use-case is human-in-the-loop approval:
a caller asks a yes/no, a human taps confirm or deny, and the answer routes back
to the waiting caller — even if that caller is in another process or the reply
arrives much later.

Comms is built for **N channels × N apps × N purposes** and is **domain-blind**:
it carries opaque requests and never branches on business meaning. Channel #1 is
Telegram. The first consumer is AQueenApp's approval gate.

Design decisions are recorded as ADRs:

- [ADR-0001 — Comms is an in-process library, not a notification platform](docs/adr/0001-comms-layer-shape.md)
- [ADR-0002 — Telegram via Telegram.Bot, inline-keyboard callback correlation](docs/adr/0002-telegram-bot-inline-keyboard-correlation.md)
- [ADR-0003 — Durable-row source of truth with a TaskCompletionSource fast-path](docs/adr/0003-durable-row-tcs-wait-resume.md)

## What Comms is

- An **in-process NuGet client library**. Not a platform, not a separate service
  to stand up at v1, not a module inside any one app. Consumers reference the
  package, add a `Comms` config section, and resolve `ICommsClient`.
- **Config-first.** What channel to use, who owns the inbound stream, where
  pending requests are stored, and how requests time out are all **configuration**,
  not code paths you fork. The same library serves the small day-one load
  (one app, one channel, one machine) and a larger multi-app / multi-node future
  as a config and implementation swap — never a rewrite (see ADR-0001).
- **Domain-blind.** Comms never inspects the meaning of a request. It sends what
  it is given and correlates the reply back; the consumer owns all business
  meaning.

## Config-first contract

Everything Comms does is driven by a `Comms` configuration section, bound via
named `IOptions` with `AddOptionsWithValidateOnStart` (validation runs at
startup, so misconfiguration fails fast). Secrets (bot tokens) come from
environment variables, never from the config file.

```yaml
Comms:
  DefaultChannel: telegram-approvals       # channel id used when a request names none
  InboundOwner: InProcess                  # v1: InProcess | (reserved) SharedService
  Store: Sqlite                            # v1: Sqlite | (reserved) shared store

  Channels:
    telegram-approvals:
      Mode: LongPoll                        # LongPoll (dev) | Webhook (prod)
      BotToken: ${env:COMMS_TELEGRAM_BOT_TOKEN}   # secret, from environment
      ChatId: "123456789"                   # destination chat for this channel
      Webhook:                              # used only when Mode: Webhook
        Url: https://example.com/comms/telegram/telegram-approvals

  Requests:
    DefaultTimeout: 00:05:00                # per-request wait budget
    DefaultOnTimeout: Reject                # fail CLOSED by default
    Policies:                               # per-purpose overrides
      deploy-approval:
        Timeout: 00:30:00
        OnTimeout: Reject                   # destructive -> fail closed
      info-ack:
        Timeout: 00:01:00
        OnTimeout: Approve                  # non-destructive ack may fail open
```

Notes:

- `InboundOwner` and `Store` are **config-selected strategies**. v1 ships
  `InProcess` + `Sqlite`. The reserved upgrade path (shared receiver service,
  then shared store + elected poller) is reached by changing these two values and
  dropping in the matching implementation — the public contract does not change.
  See ADR-0001.
- `Mode` selects the Telegram transport per channel: `LongPoll` for development
  (no public endpoint needed), `Webhook` for production. See ADR-0002.
- **One bot token = one inbound consumer.** Two processes cannot share a bot
  token; **parallel dev sessions each need their own dev bot.** See ADR-0002.
- `DefaultOnTimeout: Reject` means silence is treated as denial. Destructive
  actions must **fail closed**. See ADR-0003.

## The five interface seams

Comms is composed behind five public seams. Consumers normally touch only the
first; the rest are extension and strategy points.

| Seam | Role |
|---|---|
| `ICommsClient` | The consumer-facing entry point: `NotifyAsync` (fire-and-forget message) and `AskAsync` (send a question, await the human's answer). |
| `INotificationChannel` | One implementation per channel (Telegram is #1). Resolved by channel id via **keyed DI** behind `IChannelFactory`. Channel specifics never leak past this seam. |
| `IPendingRequestStore` | Persists pending-request rows — the **source of truth** for outstanding and answered requests. v1 = SQLite. Must support an atomic compare-and-set on row status. |
| `IInboundReceiver` | Owns the inbound stream from a channel (Telegram updates), verifies the correlation token, and resumes the matching request. Config-selected (`InboundOwner`). |
| `ICorrelationTokenService` | Mints and verifies the opaque, **signed** correlation token (≤ 64 bytes) that rides in the channel's reply payload so the inbound reply maps back to the right request. |

## How a consumer asks a yes/no

1. Add the `Comms` config section (above) and register Comms in DI. Options are
   bound and validated at startup.
2. Inject `ICommsClient`.
3. Call `AskAsync` with the question text, the choices (yes/no), and optionally a
   channel id and a policy name (otherwise `DefaultChannel` and the default
   timeout policy apply).

```csharp
public sealed class DeployGate(ICommsClient comms)
{
    public async Task<bool> RequestApprovalAsync(string summary, CancellationToken ct)
    {
        // Sends a Telegram message with inline confirm/deny buttons, then awaits
        // the human's tap. Resolves when the human answers, or applies the
        // policy's OnTimeout (Reject for destructive actions) if the wait expires.
        var request = new ApprovalRequest
        {
            ChannelId  = "telegram-approvals",
            PolicyName = "deploy-approval",
            Question   = $"Approve deploy?\n{summary}",
            Choices    = [YesNo.Confirm, YesNo.Deny],
        };

        var answer = await comms.AskAsync(request, ct);

        return answer.IsConfirmed;
    }
}
```

What happens under the hood (see ADR-0003): Comms **persists a pending row before
sending**, mints a signed correlation token into the inline-keyboard buttons,
and sends the message. When the human taps, the inbound receiver verifies the
token and does a `Pending → Answered` compare-and-set on the row — **first reply
wins**; duplicates and late replies are logged no-ops. The awaiting caller is
resumed via an in-memory `TaskCompletionSource` fast-path when it is live, or by
reading the already-`Answered` row otherwise. If no one answers within the
policy's timeout, the sweeper applies `OnTimeout` (fail closed for destructive
actions).

## How to add a new channel

Comms is built for N channels. Adding one is two steps, no core changes:

1. **Implement `INotificationChannel`** for the new channel and register it in
   keyed DI under the channel id (it is resolved through `IChannelFactory`). The
   implementation owns sending and, for ask-style channels, embedding/extracting
   the `ICorrelationTokenService` token in whatever reply affordance the channel
   provides. Keep all channel specifics inside this implementation — nothing
   channel-specific should leak past the seam.
2. **Add a `Channels.<id>` config entry** for it (and point `DefaultChannel` at it
   if it should be the default). The wait/resume, store, idempotency, and timeout
   behavior are channel-agnostic and apply automatically.

The durable-row source of truth, the compare-and-set idempotency, and the timeout
sweeper are shared across all channels — a new channel inherits them for free.

## API authentication

The Comms HTTP API (`api/comms/*`) is protected by a **fail-closed API-key gate**. The
control plane carries the owner's private goal / answer / control messages, so `Comms:ApiKey`
is **required**: until an operator configures it, every `api/comms/*` request is rejected.

- **Server** — set `Comms:ApiKey` to a non-empty secret. Every request to an `api/comms/*`
  endpoint must then present a matching `X-Comms-Api-Key` header; missing or mismatched keys
  are rejected with `401` before the action runs (the comparison is constant-time). When
  `Comms:ApiKey` is **empty or unset the gate fails closed** — every `api/comms/*` request is
  rejected with `401` (it is never left open). The Telegram webhook and `/health` are exempt
  (see below), so an unconfigured key never breaks liveness probes or inbound Telegram.
- **Client** — set `CommsClient:ApiKey` on the consumer to the same value. The typed
  `ICommsClient` then attaches the `X-Comms-Api-Key` header to every request automatically.

**Local development** — copy `CommsApp/appsettings.Development.example.json` to
`appsettings.Development.json` and keep the committed dev key (`Comms:ApiKey` =
`dev-local-comms-key`); set the consumer's `CommsClient:ApiKey` to the same value. The dev
key is a non-secret local convention so the fail-closed gate stays satisfied out of the box.

**Production** — inject `Comms:ApiKey` as a real secret via env (`Comms__ApiKey`) or Key
Vault; never commit a prod key. See `DevOps/DEPLOY.md` step 7.

`Comms:ApiKey` and `CommsClient:ApiKey` are **secrets** in any non-dev environment: supply
them via user-secrets, environment variables (`Comms__ApiKey`, `CommsClient__ApiKey`), or a
secret store — never a committed config file — and they are never logged.

Two endpoints are intentionally **exempt** from the API key:

- The Telegram webhook (`webhook/telegram/*`) authenticates with its own
  `X-Telegram-Bot-Api-Secret-Token` (Telegram cannot present an app key). See ADR-0002.
- `/health` stays open for liveness probes.

The API key is a simple shared-secret gate, not an identity scheme. The intended
**production upgrade is Entra ID / JWT bearer authentication** on the same `api/comms/*`
surface; the gate is the documented seam for that swap (replace the API-key middleware with
`AddAuthentication(...).AddJwtBearer(...)` + `[Authorize]`, keeping the webhook and health
exemptions and the client header plumbing the same shape). Entra is **not** implemented here.

## Local development secrets

Secrets (the Telegram **bot token** and the Comms **signing key**) must never be
committed. `appsettings.Development.json` is **git-ignored** for this reason.

To set up local dev:

1. Copy `CommsApp/appsettings.Development.example.json` to
   `CommsApp/appsettings.Development.json` (the copy is git-ignored).
2. Fill in your own values: `Comms:SigningKey`,
   `Comms:Channels:approvals:Settings:BotToken`, and `:ChatId`.

Each developer / parallel session needs **its own** dev bot token — one bot token is a
single inbound consumer, so two processes polling the same token fight over updates
(see [ADR-0002](docs/adr/0002-telegram-bot-inline-keyboard-correlation.md)).

Alternatives to the local file, both also out of git:

- **User secrets** (`dotnet user-secrets`), loaded automatically in Development.
- **Environment variables** (loaded in every environment), e.g.
  `Comms__SigningKey` and `Comms__Channels__approvals__Settings__BotToken`.

In production, supply secrets via environment variables or a secret store (e.g. Key
Vault); never via a committed file.

## License

MIT — see [LICENSE](LICENSE).
