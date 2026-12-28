---
module: host-tenants
domain: platform
content_type: Reference
status: canonical
updated_on: 2026-12-28
owner: backend-team
audience: humans-and-agents
---

# Host tenant validation

TL;DR: validate authorization and access revocation with executable API/token tests, then validate the frontend browser workflow.

## Focused checks

```powershell
dotnet build src/ShikshaMitra.HttpApi.Host --nologo --verbosity quiet -clp:ErrorsOnly
dotnet build src/ShikshaMitra.DbMigrator -c Release
node scripts/tests/verify-bootstrap-configuration.mjs
dotnet test test/ShikshaMitra.Domain.Tests --filter "FullyQualifiedName~MigrationSeedOptions_Tests"
dotnet test test/ShikshaMitra.HttpApi.Tests --filter "FullyQualifiedName~HostInstallation_Tests|FullyQualifiedName~HostTenantApi_Tests|FullyQualifiedName~HostAdministratorBootstrapper_Tests|FullyQualifiedName~TenantAuthorizationApi_Tests"
powershell -ExecutionPolicy Bypass -File scripts/docs/validate-docs.ps1 -Module host-tenants
git diff --check
```

## Coverage

Run [SchoolDynamicClaims_Tests](../../../test/ShikshaMitra.HttpApi.Tests/Security/SchoolDynamicClaims_Tests.cs) for ordinary claim parity, removal of the last role, cross-school identities, account deactivation, cancellation and extended identities.
With one issued session, verify a denial on both the session catalogue and the protected endpoint, then remove the denial and verify restoration.
After removing the last role, compare the remaining permissions with independent direct grants.

Run the `Session_permissions_` cases in `PermissionConsistencyApi_Tests` to compare the signed-in school’s compact permission list with the full self catalogue.
Check that a stale admin claim cannot hide revocation, that prior denials take effect, and that inactive and cross-school identities fail closed.
The host context test verifies that requesting school permissions as a host does not disclose a school catalogue.

`MigrationSeedOptions_Tests` exercises profile defaults, invalid input, Development restrictions and confidential client overrides.
`HostInstallation_Tests` starts with an empty SQLite schema and checks disabled seeding, rollback, configured redirect URLs, grant preservation and repeated [host bootstrap](workflows.md#bootstrap).
`verify-bootstrap-configuration.mjs` exercises the actual migrator configuration check with a deliberately unreachable loopback database.
For the PostgreSQL check, use an empty disposable loopback database.
Run the migrator with seeders disabled and confirm zero schools, users and OpenID clients.
Run Minimal twice and verify one intended host account, the configured applications and no school or sample accounts.
Authenticate the host, provision two schools and verify each administrator can sign in to its own school.

`test/ShikshaMitra.HttpApi.Tests/TenantSettings/HostTenantApi_Tests.cs` exercises genuine/fabricated identity boundaries, exact grants, direct application calls, password validation rollback, native password/refresh grants, audit and warmed-cache revocation.
Its routing tests switch between schools, open an independent nested unit, resolve without an ambient unit and check a committed route change during an existing unit.
They verify one routing store activation per unit while independent activity checks still read current status.
`test/ShikshaMitra.HttpApi.Tests/TenantSettings/TenantAuthorizationApi_Tests.cs` preserves school own-tenant reads and denies cross-tenant operations.
`test/ShikshaMitra.HttpApi.Tests/TenantSettings/HostAdministratorBootstrapper_Tests.cs` verifies secure missing-account creation, idempotence and preservation of existing passwords, memberships and role grants.

## Concurrent sign-ins

Run `LastSignInWriter_Tests` for the host and school paths, including rollback, older callbacks and a change of tenant.
For [the two-host test](../../../test/ShikshaMitra.HttpApi.Tests/MultiTenancy/ConcurrentSignInPostgres_Tests.cs), set `SIGNIN_TEST_POSTGRES` to its own empty loopback database named `payroll_tests_*` for the shared PostgreSQL fixture.
Run `dotnet test test/ShikshaMitra.HttpApi.Tests -c Release --filter "FullyQualifiedName~ConcurrentSignInPostgres_Tests"` and verify the test ran without skips.
The test pauses the first account update and overlaps a second successful sign-in on another API host.
Both grants must succeed, both security logs must persist and the newer time must win.
Verify that the account queries on both hosts use the [authentication context](../../common/testing/api-performance-diagnostics.md) and that a role edit and its HR setup revision roll back together.
Run `EmployeeDirectoryModel_Tests` for filter and column parity and `RequestWriteGuard_Tests` for password and directory write limits.
Run `StudentPortalLoginApi_Tests` to cover temporary passwords, linked students, parent access and revocation through the same token endpoint.

The [timestamp writer](../../../src/ShikshaMitra.HttpApi.Host/Controllers/LastSignInWriter.cs) runs after the grant commits in the original tenant.
It locks only the matching PostgreSQL account before reading the current identity record in a new transaction.
The identity manager still performs the update.
Check the writer warnings as well as HTTP results when measuring concurrent sign-ins because a failed timestamp update cannot undo a committed grant.

## Local evidence (2026-10-08)

- All nine host API/bootstrap tests passed together on the final source, with no skipped tests (`host-tenants-final.trx`). This covers the six API cases and three bootstrap cases.
- Fifty focused security-permission/role/user seeder regressions passed (`host-security-seeders.trx`). Existing grants, memberships and passwords remain preserved on upgrade.
- The host and migrator build; EF reports no pending model changes.
- PostgreSQL 18 loopback fixture: generated migration Up preserved institute names and activated existing rows; inserts defaulted active. Down preserved the latest institute name and unrelated email details.
- Twelve legacy tenant-authorization tests passed. Two permission-management route tests returned 404 in both this worktree and the original checkout, confirming the existing route failure.
- Focused host-tenant docs validation passed. The all-module docs gate stopped on existing mojibake in the Finance charge-management test plan.

## Acceptance

Verify list paging/search, basic-detail editing, concurrency conflicts, bootstrap preservation and PostgreSQL migration preservation.
Local synthetic checks do not prove deployed acceptance.

## Limits

The API fixture uses SQLite and authenticated test principals for ordinary API requests; native OpenIddict processes password and refresh grants.
PostgreSQL evidence covers this migration's generated Up/Down SQL against two synthetic pre-existing tenants, not a full deployed migration chain.
Deployment, production load/p95 profiling and a combined native API/browser environment have not been run.
The frontend browser workflow and final in-app smoke are recorded in [frontend testing](../../../../Shikshamitra-FE/docs/host-tenants/testing.md).
