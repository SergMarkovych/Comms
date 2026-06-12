# ADR-0008 — Comms HTTP API auth composition: Entra ID alongside the interim API key

- **Status:** Proposed (AB#252, scope item 5)
- **Date:** 2026-06-11
- **Deciders:** Comms owner
- **Supersedes / relates:** formalizes the "production upgrade" seam documented in
  `CommsApp/Middleware/ApiKeyAuthenticationMiddleware.cs:16-18`, `CommsApp/Startup.cs:49-52`, and
  `CommsApp/Controllers/CommsController.cs:7-10`. Builds on the shipped opt-in API-key gate
  (commits `400cf2c` add, `c40b567` fail-closed-when-unset). Pairs with the prod-deploy work
  (AB#327) and the Bicep UAMI + Key Vault wiring (`DevOps/Bicep/main.bicep`).

## Context
The Comms HTTP API (`/api/comms/*`) is guarded today by a single **fail-closed shared-secret gate**: a
custom `ApiKeyAuthenticationMiddleware` mounted via `UseWhen` over `/api/comms`, constant-time
`X-Comms-Api-Key` compare, 401-before-action; an **unset** `Comms:ApiKey` **rejects** every
`/api/comms` request (AB#472/457 — the control plane carries private owner messages). `AddAuthorization()`
+ `UseAuthorization()` are wired but, with **no scheme and no `[Authorize]`**, are currently a no-op —
the API key middleware is the only real gate, and only over `/api/comms` (so `/api/sample` is open).
12/12 auth tests green (verified 2026-06-11).

Consumers are few and all service-to-service: AQueenApp's `CommsApprovalGate` via the `CommsHelper`
NuGet (which attaches the key as a default header, `CommsClientServiceCollectionExtensions.cs:25-30`),
the `.claude` `comms-approval-gate.ps1` hook, and any future app on `CommsHelper`. No human calls the
API directly. The shared key is explicitly **interim** — prod needs a real identity scheme.

The question is **how Entra ID / JWT bearer coexists with the API key during migration** without:
(a) a security-weakening "accept either, forever" that leaves the weak secret live indefinitely,
(b) a big-bang cutover that breaks every `CommsHelper` consumer at once, or
(c) two parallel auth mechanisms (middleware + scheme) racing on the same surface.

### Scope & timing (proportionality)
Comms is **not yet deployed to prod** and its Entra end state is gated on the deploy (AB#327), which
is in turn gated on a billing decision (PAYG, AB#2/AB#5). The shared API key sourced from Key Vault
over an internal Container Apps boundary is **adequate for the current footprint** (localhost + one
internal .NET consumer). So this ADR is the **design-of-record**, and the work splits by gate:
- **Buildable + unit-testable now** (this iteration): the server-side handler + scheme + policy +
  `Mode` selector + fail-closed startup validation. Testable with `Mode=ApiKey` (back-compat) and
  `Mode=Entra/Both` using a self-signed test JWT — **no real Entra tenant required**.
- **Deploy-gated** (defer to AB#327-adjacent): `CommsHelper` acquiring *real* Entra tokens
  (Azure.Identity/MSAL) + live end-to-end verify against a real tenant. The threat that makes Entra
  necessary (external/multi-tenant consumers) does not exist until Comms is publicly deployed —
  keep the seam, build the client half then.

### Consumers (per-consumer auth posture)
| Consumer | Transport | Posture |
|---|---|---|
| AQueenApp `CommsApprovalGate` (`CommsHelper`) | HTTP, deployed .NET | → Entra (client-credentials / managed identity) when deployed; `Mode=ApiKey` until then |
| `.claude` `comms-approval-gate.ps1` | HTTP, **local PowerShell** (`localhost:5001`) | **Stays API-key / local — never Entra** (no clean MSAL path; local-only) |
| Future apps on `CommsHelper` | HTTP, .NET | → Entra at onboarding |

The PowerShell hook is the reason `Mode=Both` must remain reachable for local/hybrid setups, and why
the API-key scheme is **not** removed at `Mode=Entra` cutover until that consumer is retired or moved.

## Decision
**Unify on the ASP.NET authentication-scheme pipeline and select the active scheme(s) by config.**

1. **Convert the API-key check from a `UseWhen` middleware into a proper `AuthenticationHandler`**
   (scheme `"ApiKey"`), preserving its exact contract (constant-time compare, 401, empty-key ⇒
   fail-closed). The behavioral assertions in
   `ApiKeyAuthenticationMiddlewareTests` migrate to handler tests unchanged in meaning.
2. **Register JWT bearer** (`AddJwtBearer`, scheme `"Bearer"`) reading
   `Comms:Auth:Entra:Authority` + `Comms:Auth:Entra:Audience` from config (Key Vault in prod).
3. **Guard the API with one authorization policy** `"CommsApi"`, applied as a **fallback policy**
   (`AuthorizationOptions.FallbackPolicy = RequireAuthenticatedUser`) — every endpoint is
   **closed-by-default** unless explicitly `[AllowAnonymous]`. This **replaces** the `UseWhen` mount
   and is the design the webhook comment already anticipated ("even if `[Authorize]` is wired globally
   later", `TelegramWebhookController.cs:13`). A config selector decides which scheme(s) satisfy it:
   - `Comms:Auth:Mode = ApiKey` — **default**; today's behavior for configured keys, no consumer change.
   - `Comms:Auth:Mode = Entra` — JWT-only; the production end state.
   - `Comms:Auth:Mode = Both` — **migration window**: accept either, **log a warning** each startup
     that it is transitional (so it can't silently become permanent).

   **Empty-key / unconfigured behavior — fail closed (aligns with AB#472/457):** `master` already
   decided an unset `Comms:ApiKey` must **reject** every `/api/comms` request (the control plane carries
   the owner's private goal/answer/control messages, so an unconfigured gate must never pass them
   through). The fallback-policy model preserves that intent **more strictly**: the ApiKey handler
   returns `NoResult` when the key is unset ⇒ no scheme authenticates ⇒ the fallback policy 401s every
   gated route, in **every** environment (dev included). There is **no dev-open path** — local dev
   simply sets `Comms:ApiKey` (the Development config already does). This replaced an earlier draft that
   wrongly preserved the pre-AB#472 "unconfigured ⇒ open" pass-through.
4. **Explicit per-route posture (fallback closes everything; exceptions are explicit):**
   - `/health`, `/webhook/telegram/*` → `[AllowAnonymous]` (webhook keeps its own constant-time
     `X-Telegram-Bot-Api-Secret-Token` gate, verified before body read, `TelegramWebhookController.cs:27-39`).
   - `/api/sample/*` → **unauthenticated today** (confirmed: `SampleController.cs:7` TODO, no attribute,
     routed outside the mount) and exposes GET/POST/**DELETE** openly. The fallback policy **closes it
     automatically**; keep the scaffolding only if a consumer needs it, else delete. This is a **live
     exposure fix**, not cosmetic.

   **Impl details (load-bearing):** add `app.UseAuthentication()` **between** `UseRouting`
   (`Startup.cs:77`) and `UseAuthorization` (`:88`) — absent today; forgetting it silently 401s. For
   `Mode=Both` multi-scheme composition, the ApiKey handler must return `AuthenticateResult.NoResult()`
   (not `Fail()`) when the header is absent so the Bearer scheme still gets evaluated. Pin JWT
   `TokenValidationParameters`: single-tenant `ValidIssuer` (v2.0), `ValidAudience`, `ValidateIssuer`/
   `ValidateAudience`/`ValidateLifetime = true`.
5. **Entra token model = machine-to-machine.** Comms is a *resource* API: register an Entra App
   Registration exposing an app-id-uri / app role; consumers acquire tokens via **client credentials**
   (client-id+secret, or — preferred — managed identity / workload-identity federation) with
   `audience = Comms's app-id-uri`. JWT bearer validates issuer (tenant authority) + audience +
   expiry. No interactive/user flow. **`CommsHelper` must learn to acquire a bearer token**
   (Azure.Identity / MSAL) and send `Authorization: Bearer` — a client-side change in scope for the
   build task (or a paired client sub-task).

### Fail-closed (non-negotiable)
Two complementary mechanisms; the choice between startup-throw and runtime-401 follows whether the
misconfig can fail *safely* at runtime:
- **Startup throw** (a half-configured identity scheme cannot fail safe): `Mode = Entra` or `Both`
  with `Authority`/`Audience` empty ⇒ **throw at startup**; unknown `Mode` ⇒ **throw**. Never silently
  fall back to open or to ApiKey.
- **Runtime fail-closed** (the safe direction needs no crash): `Mode = ApiKey` with an empty
  `Comms:ApiKey` ⇒ the handler authenticates nobody ⇒ the fallback policy **401s every gated request**,
  in every environment. This matches `master`'s AB#472/457 decision — no startup throw, no dev-open.
  Prod supplies the key from Key Vault (`main.bicep` seed); an operator who forgets gets uniform 401s,
  never an open gate.

### Migration sequence (the deprecation path)
1. Ship the handler/scheme/policy model, `Mode = ApiKey` — zero behavior change.
2. Stand up the Entra app registration; set `Authority`/`Audience` in prod Key Vault.
3. Update `CommsHelper` consumers to acquire tokens; deploy them (still `Mode = ApiKey`, so both old
   and new clients work because the key still guards).
4. Flip `Mode = Both`; verify JWT calls flow; monitor.
5. Once every consumer is on JWT, flip `Mode = Entra`; remove the API-key config + `ApiKey` scheme in
   a later cleanup task.

## Consequences
- (+) One idiomatic auth pipeline; `[Authorize]` policy replaces the bespoke mount; every route's
  posture is explicit (closes the implicit-open `/api/sample` gap).
- (+) A clean Entra-only end state is reachable **without** an OR-forever; `Both` is explicitly
  transitional and logged.
- (+) Back-compat: `Mode = ApiKey` default preserves today's behavior and the existing test contract.
- (−) Converting middleware → `AuthenticationHandler` is more work than a bare `AddJwtBearer` drop-in;
  the middleware and its tests are refactored (meaning preserved, shape changed).
- (−) `CommsHelper` gains an Entra-token dependency (Azure.Identity/MSAL) — new client surface + a
  secret/identity to provision per consumer.
- (−) `Mode = Both` weakens posture for the migration window (accepted; time-boxed + logged).
- (−) **IaC/config surface grows:** `Comms:Auth:Mode` + `Comms:Auth:Entra:{Authority,Audience}` must
  be added to `appsettings.json`, the prod param file, and Bicep + Key Vault (alongside the existing
  `Comms--ApiKey` seed, `main.bicep:171`). Couples to the pipeline/IaC task (AB#252 item 2 / AB#327).

## Bowtie (load-bearing risk)
**Knot:** the gate fails **open** — a misconfiguration leaves `/api/comms` reachable with no valid
credential in prod. **Prevention:** startup validation (throw on Entra/Both-without-
authority, on unknown Mode) + runtime fail-closed (empty ApiKey ⇒ handler authenticates nobody ⇒
fallback 401); the **fallback authorization policy** makes every new route closed-by-default (no
reliance on remembering `[Authorize]` — the exact failure that left `/api/sample` open); a unit test
asserting an unauthenticated call is 401 under each Mode. **Plan B:** the webhook's independent secret-token gate is
unaffected; a deploy that fails startup validation never serves traffic (fail-closed = no-serve, the
safe direction).

## Validation / cheapest invalidating experiment
Test style follows the repo convention — drive the handler/validation units directly with a
`DefaultHttpContext` (as `ApiKeyAuthenticationMiddlewareTests.cs:8-10` does), **not** a `TestServer`/
`WebApplicationFactory` (the project has none). JWT scheme behavior is unit-tested with a self-signed
token + a test `TokenValidationParameters`; no live tenant.
- `Mode = ApiKey`: the behavioral contracts hold — NoResult (⇒ 401) on no-header, Fail (⇒ 401) on
  wrong-key, Success on correct-key, **NoResult (⇒ 401) when unconfigured (fail-closed, every env)**,
  only non-anonymous routes gated via the fallback policy.
- `Mode = Entra`: a valid signed test JWT (matching audience+issuer) ⇒ 200; wrong audience / wrong
  issuer / expired ⇒ 401; **API key alone ⇒ 401**.
- `Mode = Both`: either credential passes; **neither ⇒ 401**; a transitional warning is logged at startup.
- **Closed-by-default:** a route with no `[Authorize]`/`[AllowAnonymous]` (e.g. `/api/sample`) is 401
  under the fallback policy without a valid credential.
- **Fail-closed:** `Mode = Entra`/`Both` with empty Authority/Audience ⇒ validator **throws** (assert);
  unknown `Mode` ⇒ throws; `Mode = ApiKey` with empty key ⇒ validator does **not** throw but the
  handler returns NoResult (runtime fail-closed, asserted in the handler tests).
- **Live (post-deploy, AB#327-adjacent — deferred):** AQueenApp acquires a client-credentials token
  and calls `/api/comms/notify` successfully under `Mode = Both`; then flip `Mode = Entra` and confirm
  an API-key-only call now 401s.

## Alternatives considered
- **Accept API key OR JWT, permanently (OR-forever)** — REJECTED. Leaves the weaker shared secret
  exploitable indefinitely with no forcing function to finish the migration. (This was the naive
  default in the AB#252 decomposition draft; explicitly rejected here.) `Mode = Both` captures the
  *only* legitimate use of "either" — a logged, time-boxed cutover window.
- **Big-bang replace (JWT-only, rip the key now)** — REJECTED for now: breaks every `CommsHelper`
  consumer at once, no migration window. It *is* the end state (`Mode = Entra`), reached via `Both`.
- **Keep the API-key middleware, add JWT as a separate scheme additively (two mechanisms)** —
  REJECTED: two gates on one surface, ordering-sensitive (middleware runs before authorization),
  inconsistent `[AllowAnonymous]` semantics; harder to reason about which gate fired. Unifying on
  schemes is cleaner and is what the in-code seam comments already anticipate.
- **Per-route mixed trust (some routes key, some JWT)** — REJECTED: the whole `/api/comms` surface
  shares one trust model; per-route divergence adds config with no benefit.
