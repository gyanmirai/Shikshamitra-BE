# Agent / contributor guide

**ShikshaMitra** is a multi-tenant **school management / CRM backend** built with **ABP Framework** and **.NET 10**.

## Secure development

Before planning, implementing, or reviewing application code, read and apply the [Shikshamitra secure development skill](.agents/skills/shikshamitra-secure-development/SKILL.md) and follow its verification guidance before handoff. Apply it alongside the applicable repository-local security review skills, canonical module contracts, and existing contributor rules.

## Superpowers integration

Use the installed Superpowers skills for applicable planning, debugging, implementation, review, and verification.
Within project guidance, this guide, applicable nested `AGENTS.md` files, and the canonical engineering and module documentation take precedence over generic Superpowers procedures and examples.

- Read the affected module documentation and trace existing source behavior before planning changes. Resolve unclear workflow, money, permission, or business rules with the user before changing that behavior.
- Carry the applicable domain invariants, tenant/user-scope boundaries, API contracts, permission rules, and validation commands into implementation plans, delegated task prompts, and review checklists.
- For work involving the frontend, also read `../Shikshamitra-FE/AGENTS.md` and strictly follow the applicable sections of `../Shikshamitra-FE/DESIGN.md` and its required project skills. Keep frontend/client behavior aligned with backend contracts and permissions.
- Keep temporary designs and implementation plans in the conversation or session artifacts. Do not use Superpowers' default `docs/superpowers/` location or commit temporary plans into maintained module documentation. Follow this guide's documentation practice for durable changes.
- Preserve unrelated local changes and existing implementation. Do not delete existing code to retrofit a test-first workflow. Follow the existing Git hygiene, worktree tooling, publishing approval, and main-only GitHub Actions rules.
- Verify changes using the pinned SDK and relevant local builds, focused tests, and documentation checks. Report source checks, automated tests, local runtime results, and unverified states separately; Superpowers review alone is not proof of completion.

## ECC integration

Use these repository-local adaptations of ECC (Everything Claude Code) as supplemental guidance for the relevant task. Existing ShikshaMitra rules, nested `AGENTS.md` files, canonical engineering and module documentation, and installed Superpowers and backend skills take precedence. The ECC review and verification checklist fits within the existing Superpowers workflow.

| Task | Local ECC skill |
| --- | --- |
| HTTP API and ABP contract review | [ECC API design](.agents/skills/ecc-be-api-design/SKILL.md) |
| EF Core and PostgreSQL migration review | [ECC database migrations](.agents/skills/ecc-be-database-migrations/SKILL.md) |
| xUnit, ABP, and API test quality | [ECC C# testing](.agents/skills/ecc-be-csharp-testing/SKILL.md) |
| Backend security and tenant/UserScope review | [ECC security review](.agents/skills/ecc-be-security-review/SKILL.md) |
| Code review and verification | [ECC review and verification](.agents/skills/ecc-be-review-verification/SKILL.md) |

These skills contain reviewed local adaptations with pinned upstream sources. Keep automatic hooks, external MCP servers, and global ECC configuration outside this integration.

## Publishing approval

Commits and feature-branch pushes for authorized work do not require a separate permission request.
Always obtain explicit user approval before merging a pull request into `main`.
Approval to push is not approval to merge; do not bypass this requirement with a direct push to `main`.
Approval applies only to the specific pull requests and scope the user approved.

## Pull request titles

Use `[Module] [Type] Short action summary` for every PR, including drafts.
Check the title against the final diff before opening the PR and again if the scope changes.

- Use the owning module, such as `[HR]`, `[Finance]` or `[Transport]`, based on the behavior changed.
- Name both modules when they share the change, as in `[HR + Finance]`.
- Use `[All]` for product changes shared across the application and `[General]` for repository-wide tooling, CI or maintenance.
- Choose one primary type.
  Use `[Feature]` to add a capability, `[Fix]` to correct a defect or `[Enhancement]` to improve existing behavior, performance or maintainability.
- Start the summary with a verb and replace any old prefix instead of stacking labels.

Examples include `[HR] [Fix] Keep leave tabs visible`, `[Finance] [Feature] Add fee refunds` and `[All] [Enhancement] Speed up school sign-in`.

### GitHub Actions run titles

For an approved merge to `main`, use the final PR title as the merge or squash commit subject and retain the PR number once, as in `[HR] [Fix] Keep leave tabs visible (#1892)`.
If the merge tool takes a commit title, set it explicitly.
Where rebase merging is enabled, check the final commit subject before merging.
The [Actions run name](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax#run-name) for a push comes from the commit on `main`.
Renaming the PR later leaves existing runs unchanged.

## GitHub Actions policy

GitHub Actions jobs must run only for `refs/heads/main` to conserve credits.
Pushes to `main` start validation.
Staging deployment requires a manual run of `.github/workflows/deploy.yml` on `main`.
Do not add pull-request, feature-branch, tag, scheduled, or other manual-dispatch triggers.
Every job, including reusable workflow callers and called jobs, must have `if: github.ref == 'refs/heads/main'` to reject calls from every other ref.
Keep optional validation workflows reusable-only; do not add standalone triggers.
Run the Security Regression and HR release checks locally before merging feature work; the deployment workflow does not run them.
Do not restore PR build requirements or broaden workflow triggers without explicit user authorization.

## Start here

Before changing permissions, navigation guards, identity, scope, or security-related seeders, read [the canonical security standard](docs/common/security/permission-consistency.md).
Follow its mandatory checklist and run security checks locally before merge.
The reusable Security Regression workflow stays restricted to `main`.
Routine backend deployment requires the Release build.
Run the startup regression tests (`OpenIddictCertificateStore_Tests`) locally before merging.
Never restore revoked grants through reseeding or treat screenshots as security sign-off.
Use the .NET 10 SDK selected by `global.json` for local, CI, and deployment builds.
Do not remove the SDK selection to make a missing installation pass; install the matching SDK instead.
Keep `Enumerable.Contains` explicit for captured arrays inside EF expression trees so newer span overloads cannot change query behavior.

1. **[docs/README.md](docs/README.md)** -- documentation map and folder taxonomy.
2. **[docs/best-practices.md](docs/best-practices.md)** -- canonical engineering rules (DDD layers, folders, permissions). Prefer linking here instead of duplicating standards.

---

## Performance

Before planning, implementing, or reviewing a change that affects API latency, database access, caching, or background jobs, read and apply the [backend performance skill](.agents/skills/shikshamitra-performance/SKILL.md).
For new or materially changed interactive APIs, target **p95 below 1,000 ms** per endpoint for the complete HTTP response under representative steady-state load.

## Agentic documentation practice

- Trace source code before changing module docs.
- Backend docs own product behavior, API contracts, permissions, errors, domain invariants, data integrity, and backend validation.
- Frontend docs own routes, screen folders, client wiring, cache behavior, UI workflows, browser checks, and frontend validation.
- Link to sibling frontend docs instead of copying frontend route or client details.
- Use `references/` only for active deep notes.
- Do not add placeholder reference pages, old plans, generated exports, or phase notes.
- Use `.agents/skills/shikshamitra-module-docs/SKILL.md` for repeatable module-doc updates.
- Run docs validators before handing off docs changes.

---

## Tech stack

| Component | Technology |
|-----------|-----------|
| Runtime | .NET 10, C# 14, file-scoped namespaces, primary constructors |
| Framework | ABP Framework (DDD template), OpenIddict for auth |
| ORM | Entity Framework Core (code-first migrations) |
| Database | PostgreSQL/Npgsql (multi-tenant, per-tenant data isolation via ABP filters) |
| Validation | FluentValidation (primary), DataAnnotations (secondary) |
| PDF generation | QuestPDF |
| Excel export | ClosedXML |
| Blob storage | ABP BlobStoring (database provider) |
| Analyzers | Roslynator (code analysis + formatting) |
| Test framework | xUnit + ABP test infrastructure (in-memory DB) + WebApplicationFactory (API tests) |
| CI/CD | GitHub Actions → Azure Web App |

---

## Solution structure (DDD layers)

```
src/
  ShikshaMitra.Domain.Shared     → Enums, consts, ETOs, error codes (no deps)
  ShikshaMitra.Domain            → Aggregates, entities, value objects, domain services, repo interfaces
  ShikshaMitra.Application.Contracts → DTOs, app service interfaces, permission definitions, validators
  ShikshaMitra.Application       → App service implementations, Mapperly mappings, event handlers
  ShikshaMitra.EntityFrameworkCore → DbContext, entity configs, repo implementations, migrations
  ShikshaMitra.HttpApi           → REST controllers (thin delegation only), contract mappers
  ShikshaMitra.HttpApi.Host      → Hosting, middleware, OpenIddict config, startup
  ShikshaMitra.DbMigrator        → Console app for running EF migrations + data seeding

test/
  ShikshaMitra.Application.Tests       → App service integration tests
  ShikshaMitra.HttpApi.Tests           → HTTP API endpoint tests (tiered: Critical/Important/Extended/Smoke)
  ShikshaMitra.Domain.Tests            → Domain logic unit tests
  ShikshaMitra.EntityFrameworkCore.Tests → Repository / query tests
  ShikshaMitra.TestBase                → Shared test infrastructure & seeders
```

**Rule**: Never reference Application or EntityFrameworkCore from Domain. Domain is the dependency root.

---

## Build & run

Run commands from the `Shikshamitra-BE` repo root. If you opened the wrapper checkout at `C:\Repo\ShikshaMitra`, `git` will fail there because the wrapper itself is not the repository.

```bash
# Restore + build
dotnet restore
dotnet build

# Windows fallback when a running host locks shared outputs
dotnet build --artifacts-path .artifacts/local-build

# Run database migrations (requires ConnectionStrings__Default)
cd src/ShikshaMitra.DbMigrator && dotnet run

# Run the API host
cd src/ShikshaMitra.HttpApi.Host && dotnet run

# Run tests
dotnet test
```

## Publish / branch sync checks

- Start from `C:\Repo\ShikshaMitra\Shikshamitra-BE` and confirm the current branch and dirty state with `git status --short --branch`.
- Confirm GitHub CLI auth with `gh auth status` before relying on PR commands.
- When syncing `main` while preserving tracked local edits, use `git pull --autostash origin main`.
- After merge-based syncs, run `git diff --name-only --diff-filter=U` to prove no unresolved files remain.
- Run `git diff --check` before commit or PR creation to catch whitespace errors and conflict markers.
- If local runtime log noise appears, prove it is ignored with `git check-ignore -v Logs/logs.txt` instead of guessing.

### Required environment / secrets

| Variable | Purpose |
|----------|---------|
| `ConnectionStrings__Default` | PostgreSQL connection string |
| `DB_CONNECTION_STRING` | Same, used in CI pipeline |

---

## Module map

| Module | Domain entities | Key app services |
|--------|----------------|------------------|
| **HR** | Employee, EmployeeLeave, LeaveType, LeavePolicy, Event, Holiday, Payroll, SalarySlip | EmployeePersonalInfoAppService, LeaveManagementAppService, SalarySlipAppService |
| **Students** | Student, StudentEnrollment, StudentAttendance, StudentLeave, StudentDocument | StudentRegistrationAppService, StudentAdmissionAppService, StudentAttendanceAppService |
| **Academic** | Subject, SubjectAssignment, Exam, Assignment, HomeworkType, ClassTeacher | SubjectAppService, ExamAppService, AssignmentAppService |
| **Finance** | Charge, Expense, Income, FeeStructure, ConcessionRequest | ChargeAppService, FeeStructureAppService, ConcessionRequestAppService |
| **Library** | Book, BookCopy, BookIssue, LibraryMember, LibraryCharge | BookAppService, BookIssueAppService, LibraryMemberAppService |
| **TenantSettings** | AcademicYear, Standard, Division, EducationBoard, Room, Building | AcademicYearAppService, StandardAppService, RoomAppService |
| **Security** | UserScopeAssignment | UserScopeAppService, ShikshaMitraPermissionAppService |
| **Groups** | Group, GroupMember | GroupAppService |
| **Communication** | AnnouncementType | AnnouncementTypeAppService |

---

## Multi-tenancy & user scope

- Every tenant-scoped entity implements `IMultiTenant`.
- Keep ABP tenant filters enabled and validate tenant ownership at authorization boundaries.
  Explicit tenant predicates are appropriate in focused authorization projections and must agree with the current server tenant.
- Scope hierarchy: **Board → Medium → Stage → Class → Division**.
- A null dimension within an authorized scope assignment is a wildcard only within that assignment's boundaries.
  Missing assignments, missing identity, or database failures must never grant unrestricted access.
- Entities needing hierarchical filtering implement `IUserScopedEntity`.

---

## Key conventions (quick reference)

| Rule | Detail |
|------|--------|
| Aggregate roots | `FullAuditedAggregateRoot<Guid>` + `IMultiTenant`, `private set` properties, named mutation methods |
| Folder template | `{SubModule}/Aggregates/`, `Entities/`, `ValueObjects/`, `Managers/`, `Services/`, `Repositories/`, `Exceptions/` |
| Max nesting depth | `{Module}/{SubModule}/{NestedConcern}/` — never a 4th level |
| App services | Thin orchestration only; no business logic; target ~200 lines max |
| Error handling | `BusinessException` with codes from `Domain.Shared` (e.g., `"HR:Employee:010001"`). **Never** `UserFriendlyException`. |
| Permissions | Coarse-grained `[Authorize]` attribute + fine-grained IDOR checks in method body |
| Namespace root | `ShikshaMitra` — mirrors folder paths |
| Controllers | Thin delegation, `[Area("app")]`, `[RemoteService(Name = "Default")]` |
| Contract mappers | Static classes in `HttpApi/Mappers/` — **not** in Application.Contracts |
| Code style | Tabs, file-scoped namespaces, primary constructors for DI, nullable reference types enabled |

---

## Known tech debt (do not extend)

| Item | Status | Notes |
|------|--------|-------|
| `EmployeeAppService` (monolithic) | `[Obsolete]` | Use focused services: `EmployeePersonalInfoAppService`, `EmployeeDocumentAppService`, etc. |
| `HR/EventAndHolidays/` duplicate sub-module | Pending deletion | Use `HR/Calendar/Events/` instead. Delete after data migration. |
| `Students/Attendance/` vs `Students/Attendances/` | Needs consolidation | Two folders modelling the same concept |
| `FilterableCrudAppService.cs` | Fully commented out | Delete or implement |
| `ClassTeacherAssignmentAppService_Fixed.cs` | Dead file | Delete after verifying original works |
| Flat `Students/` root | Violates folder template | Needs `Aggregates/`, `Entities/`, `ValueObjects/` separation |

---

## Testing

- App-service test classes: `{AppService}_Tests` (e.g., `EmployeeAppService_Tests`).
- API test classes: `{Controller}Api_Tests` (e.g., `EarningComponentApi_Tests`).
- Seeders: `ShikshaMitraSeederContributor` → module-specific seeders.
- **Current coverage**: HR module has focused app-service and API tests.
- Other module coverage changes quickly, so inspect the relevant `test/` folder before claiming a gap.

```bash
# App service tests
dotnet test --filter "Project=ShikshaMitra.Application.Tests"

# Windows fallback when test/build outputs are locked by another local host
dotnet test test/ShikshaMitra.HttpApi.Tests --filter "Tier=Critical" --artifacts-path .artifacts/test-critical

# API tests (all tiers except smoke)
dotnet test test/ShikshaMitra.HttpApi.Tests --filter "Tier!=Smoke"

# API tests (critical only — fast PR gate)
dotnet test test/ShikshaMitra.HttpApi.Tests --filter "Tier=Critical"

# API tests (by module)
dotnet test test/ShikshaMitra.HttpApi.Tests --filter "Module=HR"
```

---

## Task routing

| Task | Location |
|------|----------|
| HR documentation landing page | `docs/modules/hr/README.md` |
| Module documentation standard | `docs/common/standards/module-docs-standard.md` |
| HR product behavior | `docs/modules/hr/product.md` |
| HR API contracts, endpoints, and permissions | `docs/modules/hr/api.md` |
| HR backend architecture and source paths | `docs/modules/hr/architecture.md` |
| HR end-to-end workflows | `docs/modules/hr/workflows.md` |
| HR backend test commands and gates | `docs/modules/hr/testing.md` |
| HR FE to BE permission mapping | `docs/modules/hr/references/permissions.md` |
| HR policy architecture | `docs/modules/hr/references/policy-architecture.md` |
| Architecture decisions (ADRs: eager loading, caching, payroll model) | `docs/architecture/decisions/` |
| Rooms / buildings API docs | `docs/modules/institute-setup/api.md` |
| UserScope & bulk scope assignment | `docs/common/platform/` |
| Multi-tenancy (tenants, roles) | `docs/common/multi-tenancy/` |
| Testing guides | `docs/common/testing/` |
| API testing framework & blueprint | `docs/common/testing/api-testing-guide.md` |
| Backend docs CI validation workflow | `.github/workflows/docs-validation.yml` |
| HR docs validation | `powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -Module hr` |
| Backend docs full local gate | `powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1` |
| Backend all-module docs gate | `powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -AllModules` |
| Backend docs stale-review gate | `powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -AllModules -MaxAgeDays 365` |

When in doubt, search `docs/` for the module name and open the nearest `README.md`.
