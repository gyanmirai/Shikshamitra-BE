---
module: host-tenants
domain: platform
content_type: Reference
status: canonical
updated_on: 2027-01-02
owner: backend-team
audience: humans-and-agents
---

# Host tenant architecture

TL;DR: ABP Tenant remains the tenant aggregate; a host-owned history records access changes.

## Ownership

| Layer | Source |
| --- | --- |
| Constants and errors | `src/ShikshaMitra.Domain.Shared/HostTenants/HostTenantConsts.cs` |
| Permissions and DTOs | `src/ShikshaMitra.Application.Contracts/HostTenants/` |
| Guards and orchestration | `src/ShikshaMitra.Application/HostTenants/` |
| Provisioning and status rules | `src/ShikshaMitra.Domain/HostTenants/` |
| Filtered list and state queries | `src/ShikshaMitra.EntityFrameworkCore/HostTenants/EfCoreHostTenantQueryRepository.cs` |
| Thin HTTP controller | `src/ShikshaMitra.HttpApi/Controllers/HostTenants/HostTenantController.cs` |
| Token enforcement | `src/ShikshaMitra.HttpApi.Host/Controllers/StudentPortalTokenController.cs` |
| Middleware response | `src/ShikshaMitra.HttpApi.Host/MultiTenancy/InactiveTenantResponse.cs` |

## Data and caching

IsActive and InstituteName are mapped tenant extensions.
TenantStatusChanges is host-owned, so TargetTenantId deliberately does not implement an IMultiTenant filter key.
TenantActivityStore preserves ordinary cached tenant configuration and refreshes status for each explicit asynchronous lookup by ID or name.
TenantConnectionStringResolver reads the same ABP configuration for database routing without opening a host unit of work to check activity on every repository call.
Each active unit of work owns one routing store and repeats the configuration lookup for the current tenant on every call.
Nested independent units have separate stores.
Outside a unit of work the resolver creates and disposes a lookup scope for that call.
The resolver stores no connection strings, tenant configurations or access decisions on the unit of work.
ABP still selects named connections and default routes.
Routing is never an authorization decision.
Middleware, token grants and worker eligibility checks must continue to read current status.
TenantActivityChecker opens an independent, read-only host unit of work because middleware resolution precedes the request unit of work.
Query errors are never converted into active status.

### School access before the endpoint

On multicore hosts, [access preparation](../../../src/ShikshaMitra.HttpApi.Host/Diagnostics/AccessServiceWarmup.cs) builds the local OpenIddict server and validation options alongside application initialization.
The disposable scope resolves the dispatchers without invoking them.
The first school requests still validate their own tokens, accounts, roles and permissions.
Use `AccessServiceWarmup_Tests` to check disposal and measure listener readiness separately from the first concurrent authenticated reads.

The [access context](../../../src/ShikshaMitra.EntityFrameworkCore/HostTenants/AccessReadDbContext.cs) uses the same default connection selection as the main context.
On an ID cache miss, the [host query](../../../src/ShikshaMitra.EntityFrameworkCore/HostTenants/EfCoreHostTenantQueryRepository.cs) reads current status, school names and named connections together.
The left join keeps schools on the default connection even when they have no named connections.
Only the routing configuration enters the ABP cache.
ID cache hits and name lookups check status in a separate live host query.
[Name and routing lookups](../../../src/ShikshaMitra.EntityFrameworkCore/HostTenants/EfCoreTenantLookupRepository.cs) retain ABP tenant mapping and connection-string loading.
For the authenticated school's own detail and single-school list, [MultiTenancyAppService](../../../src/ShikshaMitra.Application/TenantSettings/MultiTenancyAppService.cs) first checks the effective school and then uses this host lookup without connection details.
The header receives the usual tenant DTO with live extension properties while the larger application model can still be starting.
Host management and all writes keep the standard repository.
After resolution the [account check](../../../src/ShikshaMitra.HttpApi.Host/Middleware/EmployeeSessionMiddleware.cs) opens its own read on the selected school connection.
The account projection includes disabled and soft-deleted rows and matches both school and user.
An authenticator proof selects a [narrow account query](../../../src/ShikshaMitra.EntityFrameworkCore/HostTenants/AccessReadDbContext.Mfa.cs) that requires current two-factor enrollment.
A miss repeats the full privilege check, including organization memberships and grants.
The middleware still verifies the required session and authenticator proofs against the live security stamp.
For authenticated school API calls the [dynamic claims contributor](../../../src/ShikshaMitra.HttpApi.Host/OpenIddict/SchoolDynamicClaimsContributor.cs) checks the resolved school against the signed identity.
The [identity reader](../../../src/ShikshaMitra.EntityFrameworkCore/Security/SchoolIdentityReader.cs) projects active account fields and current direct roles in one independent read.
A missing active account or mismatched school clears the principal on this path.
Removing the last role clears stale role claims on the next request.
Organization memberships, custom claims and unsupported claim configurations use the native ABP contributor.
Host requests and sign-in retain ABP behavior.
After ABP resolves email aliases, the [token controller](../../../src/ShikshaMitra.HttpApi.Host/Controllers/StudentPortalTokenController.cs) checks for an existing username before mobile fallback only when the input could be a phone number.
An exact numeric username takes precedence over a different portal user's phone number.
Ordinary names proceed directly to ABP's password grant.
The [portal access service](../../../src/ShikshaMitra.Application/Students/Portal/StudentAppAccessEnforcement.cs) checks live roles without constructing student association or restriction repositories until needed.
The session service still evaluates the current permission catalogue, grants, denials and assignment rules separately.
When just one permission needs a provider check, a negative result ends that check and a positive result still requires a live denial lookup.
Do not reuse a context across the host and school reads.
An empty unit of work can complete, but the access context rejects tracked changes.
Tenant writes, audit history and migrations stay on `ShikshaMitraDbContext`.
See [startup verification](../../common/testing/api-performance-diagnostics.md#cold-startup).

## Migration

`src/ShikshaMitra.EntityFrameworkCore/Migrations/20261008065255_HostTenantManagement.cs` adds active-by-default status, queryable institute name and audit history.
Existing institute names are copied from ExtraProperties into the new column.
Rollback copies the current institute name back into ExtraProperties before removing the column.
Names over the new 256-character bound cause migration failure rather than silent truncation.
Rollback removes the new status-history table; retain history before an operational downgrade if it is needed.
