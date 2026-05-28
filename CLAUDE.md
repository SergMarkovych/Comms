# CommsApp

Project-specific instructions live next to this file. Add your conventions, architecture notes, and feature documentation as needed.

## Architecture (scaffolded baseline)

- **CommsApp** — Web API: controllers, facades (business logic), repositories (data access), DbContext.
- **CommsAppTest** — MSTest tests using real DI (no mocks). See `CommsAppTest/TestBase/`.
- **CommsTypes** (assembly `CommsMessages`) — DTOs, Messages, Enums, Configurations shared across projects.
- **CommsHelper** — typed HTTP client for other apps to consume this API.
- **CommsNuGet** — packages Helper + Types as a NuGet for downstream consumers.
- **CommsTester** — console app for manual smoke tests against the Helper.

## House conventions baked into this scaffold

- **C# 12 primary constructors** for DI: `public class FooFacade(IBarRepository repo, ILogger<FooFacade> logger) : IFooFacade { ... }`
- **`async Task<T>` for I/O**, `.ConfigureAwait(false)` in library code, no `async void` except event handlers.
- **DI registration** via partial-class extensions in `CommsApp/DependencyInjection/` — one file per concern (Facade, Repository, Caching, etc.).
- **Tests use real services** via `ServiceHelper.GetRequiredService<T>()` — no mocks. EF Core InMemory provider for fast iteration.
- **Result returned from facades** uses a simple `Result<T>` pattern. Adjust to your project's preferred result/error model.
- **Auth placeholder:** `[Authorize]` on controllers. Wire your real auth (Entra ID, JWT, custom attribute) in `ServiceExtensions.AddAuthentication`.

## Getting started

See `README.md` in this folder.
