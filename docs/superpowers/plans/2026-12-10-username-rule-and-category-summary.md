# API: user name rule, `/users/me` userName and category summary — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Enforce a letters-only user name at registration, return it from `GET /api/users/me`, and add `GET /api/categories/summary`.

**Architecture:** Follows the existing layers: rules in `Inventory.Domain`, use cases in `Inventory.Application` (service plus store interface), EF queries in `Inventory.Infrastructure`, thin controllers in `Inventory.API`. All changes are additive, no migration.

**Tech Stack:** .NET (net10.0), ASP.NET Core controllers, EF Core + PostgreSQL, NUnit (`tests/Inventory.UnitTests`, `tests/Inventory.IntegrationTests`).

**Spec:** `InventoryMobile/docs/superpowers/specs/2026-12-10-post-login-home-and-category-summary-design.md`

## Global Constraints

- Username rule (exact): required, never null/empty, 1 to 80 chars, regex `^[A-Za-z]+( [A-Za-z]+)*$` (letters A-Z/a-z only; single spaces between words; no leading, trailing or double spaces).
- Violation at `POST /api/users` returns 400 with the error under key `username`, same style as the existing null-character check.
- No DB migration and no check constraint; existing accounts keep working.
- `GET /api/users/me` returns `{ "userId": guid, "userName": string }`; 401 if the user row no longer exists.
- `GET /api/categories/summary` returns `{ "activeCount": int, "inactiveCount": int }`, `[Authorize]`, owner-scoped, documented with `EndpointSummary`/`ProducesResponseType` like the other endpoints.
- Counts come from one grouped query, not two list calls. Existing list contract unchanged.
- English text everywhere.

## Review Focus

- Username `José`, `Jo.hn`, `John3`, `" Ana"`, `"Ana "`, `"Ana  Silva"`, 81 letters: 400. `Ana Silva`, `demo`: accepted.
- `/users/me` for a deleted or unknown user id with a valid token: 401, not 500.
- Summary with zero categories: `0/0`. Another owner's categories never counted.
- Summary right after deactivating a category reflects the change.
- Summary without a token: 401 problem+json.

---

### Task 1: Username rule

**Files:**
- Modify: `src/Inventory.Domain/Users/InventoryUser.cs`, `src/Inventory.API/Controllers/UsersController.cs` (Register validation)
- Test: `tests/Inventory.UnitTests/UserNameTests.cs` (new), `tests/Inventory.IntegrationTests/AuthenticationTests.cs`

**Interfaces:**
- Produces: `public const int MaxUsernameLength = 80;` and `public static bool IsValidUsername(string? username)` on `InventoryUser`; the constructor throws `ArgumentException` when invalid. (Callers pass the trimmed name, `UserAccounts.RegisterAsync` already trims.)

- [ ] **Step 1: Failing tests.** Unit `UserNameTests`: `[TestCase]` valid `"demo"`, `"Ana Silva"`; invalid `null`, `""`, `"   "`, `"John3"`, `"Jo.hn"`, `"José"`, `" Ana"`, `"Ana "`, `"Ana  Silva"`, 81 × `"a"`. Assert `InventoryUser.IsValidUsername` and that `new InventoryUser(Guid.NewGuid(), name, "E", "h")` throws `ArgumentException` for the invalid ones. Integration in `AuthenticationTests`: `Registration_rejects_a_username_outside_the_letters_only_rule` posting `John3`, `Jo.hn`, `José`, `"Ana  Silva"` expects 400 with `errors.username` present; and a valid `"Ana Silva"` returns 204.
- [ ] **Step 2: Run** `dotnet test --filter "UserNameTests|Registration_rejects_a_username"`. Expected: FAIL.
- [ ] **Step 3: Implement** `IsValidUsername` with the Global Constraints regex plus length check, guard in the `InventoryUser` constructor, and in `Register` replace the null-character check with `if (!InventoryUser.IsValidUsername(request.Username.Trim()))` adding `ModelState.AddModelError("username", "Username must contain only letters and single spaces between words.")`. Keep the existing null-character test passing (null char is also invalid under the rule; keep its error key `username`).
- [ ] **Step 4: Run** the same filter, then `dotnet test`. Expected: all PASS.
- [ ] **Step 5: Commit** `feat: restrict usernames to letters and single spaces` (after authorization).

### Task 2: `userName` on `GET /api/users/me`

**Files:**
- Modify: `src/Inventory.Application/Users/UserAccounts.cs` (add `FindByIdAsync` to `IUserStore`, `GetProfileAsync` to `UserAccounts`), `src/Inventory.Infrastructure/Persistence/Users/PostgresUserStore.cs`, `src/Inventory.API/Controllers/UsersController.cs` (`Me`, `CurrentUserResponse`), any `IUserStore` fake in `tests/Inventory.UnitTests/UserAccountsTests.cs`
- Test: `tests/Inventory.IntegrationTests/AuthenticationTests.cs`, `tests/Inventory.UnitTests/UserAccountsTests.cs`

**Interfaces:**
- Consumes: `InventoryUser` from Task 1.
- Produces:
  - `Task<InventoryUser?> IUserStore.FindByIdAsync(Guid id, CancellationToken cancellationToken)`
  - `Task<string?> UserAccounts.GetUserNameAsync(Guid id, CancellationToken cancellationToken)` (null when missing)
  - `public sealed record CurrentUserResponse(Guid UserId, string UserName);` and `Me` becomes `async Task<ActionResult<CurrentUserResponse>> Me(CancellationToken)`, 401 problem+json with `WWW-Authenticate: Bearer` when the name is null.

- [ ] **Step 1: Failing tests.** Unit: `GetUserNameAsync_ReturnsNameOrNull` with a fake store. Integration: register `"Ana Silva"`, log in, call `/api/users/me`, expect `userId` and `userName == "Ana Silva"`; and a validly signed token for an unknown id (existing `CreateToken("valid", id)` helper) expects 401. Update the existing `Protected_identity_route_accepts_a_correctly_signed_token` so it registers the user first, since a token alone no longer suffices.
- [ ] **Step 2: Run** `dotnet test --filter "GetUserNameAsync|users_me|Protected_identity"`. Expected: FAIL.
- [ ] **Step 3: Implement** per the Interfaces block; `FindByIdAsync` is `AsNoTracking().SingleOrDefaultAsync(u => u.Id == id)`. Update the OpenAPI summary to "Get the authenticated user" and keep the OpenAPI test green.
- [ ] **Step 4: Run** `dotnet test`. Expected: all PASS.
- [ ] **Step 5: Commit** `feat: return userName from users/me` (after authorization).

### Task 3: `GET /api/categories/summary`

**Files:**
- Modify: `src/Inventory.Application/Categories/CategoryService.cs` (`ICategoryStore`, `CategoryService`, `CategorySummary` record), `src/Inventory.Infrastructure/Persistence/Categories/PostgresCategoryStore.cs`, `src/Inventory.API/Controllers/CategoriesController.cs`, fake `PagingStore` in `tests/Inventory.UnitTests/CategoryPagingTests.cs` (throw `NotSupportedException` for the new method)
- Test: `tests/Inventory.IntegrationTests/CategoriesTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record CategorySummary(int ActiveCount, int InactiveCount);` (JSON camelCase `activeCount`, `inactiveCount`)
  - `Task<CategorySummary> ICategoryStore.GetSummaryAsync(Guid ownerId, CancellationToken cancellationToken)` and `Task<CategorySummary> CategoryService.GetSummaryAsync(Guid ownerId, CancellationToken)`
  - Route `[HttpGet("summary")]` declared so it is not shadowed by `{id:guid}`.

- [ ] **Step 1: Failing integration tests** in `CategoriesTests` (follow the file's existing helpers): `Summary_with_no_categories_is_zero`, `Summary_counts_active_and_inactive_after_a_status_change`, `Summary_is_scoped_to_the_owner` (second user's categories not counted), `Summary_requires_authentication` (401 problem+json). Add `/api/categories/summary` to the OpenAPI-description test if it enumerates paths.
- [ ] **Step 2: Run** `dotnet test --filter Summary`. Expected: FAIL (404).
- [ ] **Step 3: Implement** the store query as one `GroupBy(c => c.IsActive)` projection over the owner's rows, mapping missing groups to 0; wire service and controller with `EndpointSummary("Count the caller's categories by status")`, `ProducesResponseType<CategorySummary>(200)` and 401.
- [ ] **Step 4: Run** `dotnet test`. Expected: all PASS.
- [ ] **Step 5: Commit** `feat: add category summary endpoint` (after authorization).

### Task 4: Docs

**Files:** Modify the API docs that describe endpoints (`docs/authentication.md` for `/users/me` and the username rule; the README or backend-readiness doc where categories endpoints are listed).

- [ ] **Step 1:** Document the username rule, the new `userName` field and the summary endpoint with a sample response.
- [ ] **Step 2: Commit** `docs: document username rule and summary endpoint` (after authorization).
