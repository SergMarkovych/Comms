---
status: active
app: Comms
feature: dev-secret-rotation
created: 2026-06-11
last-updated: 2026-06-11
purpose: rotate local dev credentials and close the secret-leakage gap. Reusable runbook; first run satisfies AB#330.
audience: any developer on the Comms repo
---

# Comms — Dev Secret Rotation & Leak-Prevention

Reusable runbook for rotating the local Telegram dev bot token + HMAC signing key, and
adding the secret-scanning guardrail the repo currently lacks. First execution closes **AB#330**.

## 0. Premise correction (read before acting)

AB#330 was filed (during the AB#327 deploy review, 2026-06-06) on the belief that dev
secrets were committed to git history. **Forensics disproves that** — verified by direct
`git show`, not a survey:

| Claim in AB#330 | Reality (evidence) |
|---|---|
| Secrets in history (commits `3a86d79`, `3356409`) | Those blobs held `"Token": ""` (empty) and `"SigningKey": "dev-only-signing-key-replace-via-secrets"` (a placeholder). No real values. |
| `ab0e9da` untracked a secret-bearing file | `ab0e9da` is a pure `rm --cached` of the **placeholder** file. |
| A real bot token leaked into pushed history | `git log --all -S':AA'` (Telegram tokens carry `:AA…`) returns **nothing**. No token-shaped string was ever committed. |
| Possibly public → scrub history | Repo is **PRIVATE** (`gh repo view`). Even if history had secrets, no public exposure. |

**Net:** there is no git-history leak and **no history rewrite is needed** (no
`git-filter-repo` / BFG / force-push). The only place real secrets exist is the local,
untracked, gitignored `CommsApp/appsettings.Development.json` (and its `bin/` build
copies, also gitignored). They were never tracked and never pushed.

So this runbook is **on-disk-plaintext hygiene + a missing guardrail**, not incident response.

## 1. Decision: do you need to rotate at all?

| If… | Then |
|------|------|
| The dev machine is uncompromised and the local file never left the disk | Rotation is **optional hygiene**. The guardrail work in §4 is the part that actually matters — go there. |
| The machine may be compromised, the file was shared/backed-up/synced anywhere, or you want a clean baseline | **Rotate** — do §2 + §3, then §4. |

Either way, **§4 (recurrence prevention) is unconditional** — it's the real gap.

## 2. Rotate the Telegram bot token

The live token is in the local `CommsApp/appsettings.Development.json` under
`Comms:Channels:approvals:Settings:BotToken`. Do **not** paste it anywhere; you only need
the old token to confirm it's dead.

1. In Telegram, open **@BotFather** → `/revoke` → select the dev bot → it issues a new token.
   (`/revoke` invalidates the old token immediately and returns a replacement.)
2. Put the new token **local-only**. Preferred path — `dotnet user-secrets` (the project
   already declares a `UserSecretsId`):
   ```bash
   cd CommsApp
   dotnet user-secrets set "Comms:Channels:approvals:Settings:BotToken" "<new-token>"
   ```
   Or keep using the gitignored `appsettings.Development.json` (already in `.gitignore`).
3. **Verify the old token is dead:**
   ```bash
   curl -s "https://api.telegram.org/bot<OLD_TOKEN>/getMe"
   # expect: {"ok":false,"error_code":401,...}  Unauthorized
   ```
4. **Verify the new token works:**
   ```bash
   curl -s "https://api.telegram.org/bot<NEW_TOKEN>/getMe"
   # expect: {"ok":true,"result":{...}}
   ```

## 3. Rotate the HMAC signing key

The live `Comms:SigningKey` is in the same local file. It signs Telegram callback
correlation tokens (must be ≤ 64 bytes to fit Telegram's `callback_data`).

1. Generate a fresh key (≥ 32 bytes of entropy, ≤ 64 bytes encoded):
   ```bash
   # bash
   openssl rand -base64 48
   ```
   ```powershell
   # PowerShell
   [Convert]::ToBase64String((1..48 | ForEach-Object { Get-Random -Max 256 }))
   ```
2. Store it local-only (same two options as the token):
   ```bash
   dotnet user-secrets set "Comms:SigningKey" "<new-key>"
   ```
3. Rotating the signing key **invalidates any in-flight correlation tokens** (pending
   approval buttons stop verifying). Acceptable for dev — just restart the app; resend any
   pending approval.

> `Comms:ApiKey` in the local file is the literal `dev-local-comms-key` — a non-sensitive
> dev placeholder, not a credential. No rotation needed. `ChatId` is the approver's chat
> id, not a secret.

## 4. Recurrence prevention (unconditional — the real gap)

The repo has **no** secret scanning today: no `.gitleaks.toml`, no pre-commit hook, no
CI scan step. Close it so a real secret can't be committed in the future.

**4a. Pre-commit (local, catches it before it's ever committed):**
```bash
# install gitleaks (https://github.com/gitleaks/gitleaks), then add a pre-commit hook:
#   .git/hooks/pre-commit  →  gitleaks protect --staged --redact
```
Or wire it via a `.pre-commit-config.yaml` if the team adopts the `pre-commit` framework.

**4b. CI scan (catch-all, server-side):** add a step to
`DevOps/BuildPipelines/azure-pipelines.yml` before build:
```yaml
- script: |
    curl -sSL https://github.com/gitleaks/gitleaks/releases/latest/download/gitleaks_linux_x64.tar.gz | tar -xz
    ./gitleaks detect --source . --redact --exit-code 1
  displayName: 'gitleaks secret scan'
```
(Pin a gitleaks version rather than `latest` for reproducible builds.)

**4c. Remove on-disk plaintext (best fix):** migrate the dev off the gitignored JSON file
entirely and onto `dotnet user-secrets` (done in §2/§3 if you took the user-secrets path).
User-secrets live outside the repo tree, so they can't be staged by accident.

## 5. Validation (AB#330 done-criteria)

- [ ] Old bot token → `getMe` returns **401** (§2.3).
- [ ] New bot token → `getMe` returns **ok:true** (§2.4); approval round-trip works locally.
- [ ] New signing key in place; app restarts clean; a fresh approval button verifies.
- [ ] `git log --all -p -- CommsApp/appsettings.Development.json` shows **no** real secrets
      (already true — placeholders only; re-confirm nothing slipped in).
- [ ] gitleaks runs in CI (and/or pre-commit) and is green on the current tree.
- [ ] (If chosen) dev secrets sourced from `dotnet user-secrets`, not the on-disk JSON.

## 6. Reference

| Item | Value |
|------|-------|
| Local secret file (gitignored) | `CommsApp/appsettings.Development.json` (`.gitignore:39`) |
| Template (placeholders only) | `CommsApp/appsettings.Development.example.json` |
| User-secrets id | declared in `CommsApp/CommsApp.csproj` (`<UserSecretsId>`) |
| Bot token key | `Comms:Channels:approvals:Settings:BotToken` |
| Signing key | `Comms:SigningKey` |
| Repo visibility | PRIVATE (no public exposure) |
| History scrub required? | **No** — no secrets in history |

## 7. Workflow trace

Produced via `/claim-task` (AB#330) → forensic `general-purpose` agent (history sweep) →
direct `git show` verification of the load-bearing claim → this checklist. The premise
correction in §0 supersedes the original AB#330 description; recommend updating the work
item severity (stays moderate; not P1 — repo private, no real leak).
