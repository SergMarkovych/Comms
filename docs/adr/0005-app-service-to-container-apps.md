# ADR 0005 — Migrate CommsApp deployment from App Service to Container Apps

- Status: **Accepted**
- Date: 2026-06-06
- Deciders: Serg
- Tracking: AB#326
- Amends deployment topology of: [ADR-0004](0004-m2-to-m3-service-shape.md)
- Load-bearing context: [ADR-0003](0003-durable-row-tcs-wait-resume.md)

## Context

ADR-0004 established that CommsApp is a hosted ASP.NET service. It was silent on
the *compute shape* other than implying a Linux App Service. The subscription
(077f269d-223b-4d96-a8ba-77a83ff497b4 / MyDevSandbox-Prod) has **zero dedicated
App Service VM quota**. The existing B1 App Service plan cannot deploy; the
request fails at ARM capacity allocation. Azure reports a `ManagedEnvironmentCount`
limit of 1 for Container Apps on this subscription — that slot is available.

## Decision

Deploy CommsApp on **Azure Container Apps** instead of Linux App Service.

The image is built and pushed to an Azure Container Registry using `az acr build`
(cloud-side build, no local Docker daemon required). The Container App pulls the
image via a **user-assigned managed identity** (UAMI) holding the `AcrPull` role on
the registry. The same UAMI holds `Key Vault Secrets User` on the Key Vault so
Container Apps can resolve KV-backed secrets at revision start.

### Why user-assigned, not system-assigned identity

A system-assigned identity is created at the same time as the Container App
resource. ARM must therefore deploy the Container App before the identity exists,
which means the `AcrPull` role assignment cannot be created before the identity —
and the Container App's first revision attempts to pull an image before the role is
in effect. This produces a first-revision image-pull failure that resolves only
after a manual re-deploy. A user-assigned identity is created as a separate,
preceding resource; its principalId is known at deployment time, so role assignments
are in place before the Container App's first revision is scheduled.

### Single-replica constraint (load-bearing)

`minReplicas = maxReplicas = 1`. This is a **correctness requirement**, not a cost
optimisation.

The wait/resume engine (ADR-0003) holds pending HITL approval requests in an
in-process `TaskCompletionSource` map keyed by request id. A second replica would
receive a Telegram callback for a TCS held on the first replica and be unable to
resolve it — the caller's long-poll would time out and re-poll, but the answer
would never arrive on the replica holding the TCS. Scale-to-zero (`minReplicas: 0`)
would drop all live waits with no recovery path until the next poll cycle. The
durable SQLite row (ADR-0003) makes **restarts** crash-safe — a restart loses the
volatile TCS but the row survives, and the next poll resolves against the row.
However, **cross-replica resume is not implemented**: the TCS lives in-process, not
in a shared store. Single replica is therefore mandatory until cross-replica resume
is built (which would require moving TCS state to an external store such as Redis or
the durable row itself, and wiring a cross-replica callback).

No KEDA scale rules are applied. The Container App is always-on at exactly one
replica.

## Consequences

- **Image must exist in ACR before the Container App revision can pull it.** The
  deployment order in DEPLOY.md is: provision infra (including ACR) → build and
  push image → deploy/update the Container App.

- **No local Docker daemon required.** `az acr build` runs the build in Azure and
  pushes directly to the registry.

- **Azure Files SMB mount is preserved.** The Container Apps Environment storage
  binding (`Microsoft.App/managedEnvironments/storages`) mounts the same
  `comms-data` share at `/mnt/comms-data`. WAL mode (already implemented in code)
  remains required for SQLite over SMB.

- **Secret injection changes from App Service KV references to Container Apps
  KV-backed secrets.** App setting names are identical (`Comms__SigningKey`,
  `Comms__Channels__telegram__Settings__BotToken`, `Comms__ApiKey`); only the
  injection mechanism changes.

- **Log Analytics workspace is now a required resource.** Container Apps
  Environment requires a Log Analytics backend. Application Insights is upgraded
  from classic to workspace-based.

- **Container image management is a new operational concern.** Tagging, version
  pinning, and re-deploy on image update are now explicit steps rather than a zip
  deploy.

## Alternatives

- **Stay on App Service, request quota increase.** Rejected for this environment.
  The quota limit is a subscription-level constraint; Container Apps is available
  and fits the operational model.

- **Azure Kubernetes Service.** Rejected: disproportionate operational overhead for
  a single-container, single-replica, non-autoscaling workload.

- **Azure Container Instances.** Rejected: no managed environment, no
  ingress/TLS, no Azure Files mount via the managed-environment binding, no
  built-in health probes with traffic management.

## Reversal

Reversible. The App Service template is preserved in git history. Reverting requires
restoring quota on a different subscription or plan tier, reverting `main.bicep` to
the App Service shape, and updating DEPLOY.md and release.yml. Application code is
unchanged — the migration is entirely in the deployment layer.
