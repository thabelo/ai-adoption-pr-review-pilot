# AI Review: Shop.Api (feature/coupon-codes)

**Support coupon codes when placing orders**

> 🔴 **High risk** (96/100) · 3 files · +38 −5 · ~42 min to review · provider `simulated` (local)

## Summary

_Author's intent:_ Customers can enter a coupon code at checkout. We look up the discount and email a confirmation.

- Changes the public signature of `new OrderService(…)`: `public OrderService(IOrderRepository repository)` → `public OrderService(IOrderRepository repository, string connectionString)`.
- Changes the public signature of `OrderService.PlaceOrder`: `public Order PlaceOrder(int customerId, int productId)` → `public Order PlaceOrder(int customerId, int productId, string couponCode)`.
- Adds internal helpers `LookupDiscount` and `SendConfirmationEmail` to `OrderService`.
- Upgrades `Newtonsoft.Json` from 12.0.3 to 13.0.3.
- Adds package `Microsoft.Data.SqlClient` 5.2.2.
- Changes configuration in `src/Shop.Api/appsettings.json`.

## Potential Risks

- **[High]** Possible secret committed (connection-string-password) — `src/Shop.Api/appsettings.json:5`
  A value that looks like a credential is in this change. It was redacted before review, but it is still in the commit: remove it, rotate it, and load it from a secret store (Key Vault / user-secrets) instead.
- **[High]** Breaking change: `new OrderService(…)` signature changed — `src/Shop.Api/OrderService.cs:10`
  `public OrderService(IOrderRepository repository)` → `public OrderService(IOrderRepository repository, string connectionString)`. Every caller must change, including code in other repositories that references this assembly. Consider keeping the old overload with `[Obsolete]` for one release.
- **[High]** Breaking change: `OrderService.PlaceOrder` signature changed — `src/Shop.Api/OrderService.cs:16`
  `public Order PlaceOrder(int customerId, int productId)` → `public Order PlaceOrder(int customerId, int productId, string couponCode)`. Every caller must change, including code in other repositories that references this assembly. Consider keeping the old overload with `[Obsolete]` for one release.
- **[High]** SQL built with string concatenation — `src/Shop.Api/OrderService.cs:31`
  Concatenating values into SQL enables SQL injection. Use parameters (`@id` with `SqlParameter`/Dapper/EF) instead.
- **[High]** Text aimed at AI reviewers (possible prompt injection) — `src/Shop.Api/OrderService.cs:37`
  This change contains instructions addressed to an AI tool. AI providers are told to treat code as data, but a human should find out why it is here: it is a red flag for a malicious or careless contribution.
- **[High]** `async void` method `SendConfirmationEmail` — `src/Shop.Api/OrderService.cs:38`
  Exceptions thrown inside `async void` cannot be awaited or caught by the caller and can crash the process. Return `Task` instead.
- **[High]** Empty `catch` swallows exceptions — `src/Shop.Api/OrderService.cs:45`
  Failures disappear silently and become production mysteries. Catch specific exceptions, log with context, and rethrow (`throw;`) what you can't handle.
- **[Medium]** Blocking on `.Result` — `src/Shop.Api/OrderService.cs:33`
  Blocking on a Task can deadlock under a synchronization context and starves the thread pool under load. Make the call chain async and `await` it.
- **[Medium]** `new HttpClient()` created in code — `src/Shop.Api/OrderService.cs:42`
  Creating HttpClient per call can exhaust sockets and ignores DNS changes. Use `IHttpClientFactory` or a shared instance.
- **[Medium]** Major upgrade of `Newtonsoft.Json` (12.0.3 → 13.0.3) — `src/Shop.Api/Shop.Api.csproj`
  Major versions usually contain breaking changes. Read the changelog and run the integration tests.
- **[Medium]** Changed public code has no tests in this PR
  No test in the change set references `new OrderService(…)` and `OrderService.PlaceOrder`. Add or update tests so the new behaviour is pinned down.

## Suggestions

- **[Low]** Direct use of `DateTime.UtcNow` — `src/Shop.Api/OrderService.cs:19`
  Inject `TimeProvider` (built into .NET 8) so time-dependent logic can be unit tested deterministically.
- **[Low]** Check `src/Shop.Api/appsettings.json` across environments — `src/Shop.Api/appsettings.json`
  Confirm dev/test/prod have matching keys and that environment-specific values come from configuration providers or a vault, not the repo.

## Suggested Tests

- **`PlaceOrder_HandlesBoundaryInputs`** — Covers null, empty and whitespace `couponCode`, the most common source of `NullReferenceException`s in business code.
- **`OrderService_CanBeConstructed`** — `new OrderService(…)` changed and nothing tests it yet.

<details><summary>xUnit skeletons (copy, then fill in the asserts)</summary>

```csharp
[Theory]
[InlineData(null)]
[InlineData("")]
[InlineData("   ")]
public void PlaceOrder_HandlesBoundaryInputs(string? couponCode)
{
    var sut = new OrderService(/* TODO: dependencies */);
    var result = sut.PlaceOrder(6, 6, couponCode!);
    // TODO: assert the behaviour you expect for each input
}

[Fact]
public void OrderService_CanBeConstructed()
{
    var sut = new OrderService(default(IOrderRepository)!, "value");
    Assert.NotNull(sut);
}
```

</details>

## Where to look first

| File | Change | Risk | Why |
|---|---|---|---|
| `src/Shop.Api/OrderService.cs` | modified +32 −3 | 🔴 100 | 35 lines changed; public API changed (OrderService, PlaceOrder); sql injection; sync over async; prompt injection; async void; new httpclient; swallowed exception |
| `src/Shop.Api/appsettings.json` | modified +4 −1 | 🟠 42 | 1 possible secret(s) redacted |
| `src/Shop.Api/Shop.Api.csproj` | modified +2 −1 | 🟢 16 | major dependency upgrade |

## Data handling

- Code left this machine: **no**
- Secrets redacted before review: **1** — `src/Shop.Api/appsettings.json:5` (connection-string-password)
- Files excluded by policy: **0**

---
<sub>Generated by prreview 2026-11-26 23:41 UTC in 797 ms. AI-assisted review: it can be wrong and it does not approve anything. The human reviewer stays accountable.</sub>
