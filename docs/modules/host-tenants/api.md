---
module: host-tenants
domain: platform
content_type: Reference
status: canonical
updated_on: 2026-12-31
owner: backend-team
audience: humans-and-agents
---

# Host tenant API

TL;DR: these endpoints accept typed details and enforce host identity in the application service.

## Platform recovery

`GET /api/host/session-context` returns `canRecoverHostAccounts`. It is false for school identities. A host operator must have the identity user update permission and active admin membership, MFA enrollment and account lockout enabled. Locked, impersonated and mandatory password change sessions cannot initiate recovery. Tenant administration permissions alone grant no recovery rights.

The flag controls presentation only. Each [assisted recovery request](../../common/security/privileged-account-recovery.md#assisted-recovery-api) checks the operator, target and current workspace again. Use the suspended account UUID from the restricted case. No directory of host users is returned.

## Endpoints

| Method and path | Exact permission |
| --- | --- |
| GET /api/host/session-context | Authenticated identity; returns host or tenant account context |
| GET /api/host/tenants | AbpTenantManagement.Tenants |
| GET /api/host/tenants/{id} | AbpTenantManagement.Tenants |
| POST /api/host/tenants | AbpTenantManagement.Tenants.Create |
| PUT /api/host/tenants/{id} | AbpTenantManagement.Tenants.Update |
| PUT /api/host/tenants/{id}/status | AbpTenantManagement.Tenants.ManageStatus |
| GET /api/host/tenants/{id}/hr-availability | AbpTenantManagement.Tenants |
| PUT /api/host/tenants/{id}/hr-availability | AbpTenantManagement.Tenants and AbpTenantManagement.Tenants.Update |

## Contracts

For a signed-in school user, `GET /api/host/session-context?includePermissions=true` includes a `permissions` array for the current identity only.
Each entry contains `name`, `isGranted` and `grantedByBuiltInAdmin` for an enabled definition on the tenant side.
The server checks current membership in the authenticated school and applies the same effective grants, denials and built-in administrator exception as the [permission catalogue](../../common/security/permission-consistency.md).
The default response and host sessions omit the array.
The array guides navigation and does not replace endpoint authorization or record scope checks.
School sessions require both `InstituteSetup.BasicInformation.Edit` and `InstituteSetup.AcademicSetup.Add` for `canManageSetup`.
The full session uses those two effective grants from its live catalogue.
Without the catalogue, the server checks both actions directly.

`src/ShikshaMitra.Application.Contracts/HostTenants/HostTenantDtos.cs` owns names and field limits.
All detail inputs use instituteName, email, contactNumber, address1, optional address2/address3, city, state, country and postalCode.
Creation adds name (school code), adminEmailAddress and adminPassword.
Updates include concurrencyStamp and exclude code, credentials and status.
Status uses isActive, reason and concurrencyStamp.
Responses exclude credentials and image blobs.
Creation action auditing is disabled to prevent password parameter logging.

HR availability returns `isAvailable`, `source` and `revision`.
New schools use `productDefault` with the empty GUID revision.
Send `isAvailable`, `expectedRevision` and a reason of up to 1,024 characters to change availability.
Each transition stores a `schoolOverride` and a new revision.
A same-state update with the current revision returns the existing state.
Stale availability updates and paused attendance or leave writes return 409.
A stored state or school database route that prevents resolving availability returns 503.
Generic tenant creation and updates reject the two reserved storage keys.

List requests use filter, optional isActive, skipCount, maxResultCount and sorting.
Search filters all matching names/institutes before counting and paging.
Supported sorting is name, instituteName or isActive with asc/desc; ordering has stable name/ID ties.

## Errors

| Condition | Contract |
| --- | --- |
| Missing authentication | 401 |
| Wrong context or action grant | 403 |
| Stale concurrency stamp | 409 |
| Invalid input or identity password policy | ABP validation/identity error |
| Inactive tenant API request | 403 with errorCode TENANT_INACTIVE |
| Inactive password login | OAuth invalid_grant |
| Inactive refresh | OAuth invalid_grant |

The legacy tenant API rejects the reserved IsActive extra property; suspension must pass through the audited status endpoint.
Generic tenant responses omit historical logo, banner and signature fields.
Generic tenant writes ignore those fields and preserve the stored originals for migration.
Use the [School Identity API](../institute-setup/api.md#school-identity-api) for asset management and access.

## School support diagnostics

All routes below start with `/api/security/support-access`. Require an active MFA session and the appropriate permission. Impersonation is excluded. Keep tickets out of URLs, logs, analytics and case notes.

| Caller | Method and path | Result |
|---|---|---|
| Host operator | POST `request` with schoolId and caseId | Returns operatorId and a protected ticket valid for 15 minutes. Creates no grant. |
| School administrator | POST `approve` with caseId, operatorId and ticket | Binds the verified request to the signed-in school for 30 minutes. Repeating an active approval by the same administrator preserves the deadline. Use a new case after revocation or expiry. |
| School administrator | GET `school` | Returns active approvals and up to 50 recent closed approvals with read counts for that school. |
| School administrator | POST `{id}/revoke` | Ends access and retains prior reads. |
| Host operator | GET `mine` | Returns the operator's active approvals. |
| Host operator | POST `{id}/diagnostics` | Records a read and returns only setupCompleted, academicStructureReady and expiresAtUtc. |

Grant `ShikshaMitra.SupportAccess.Diagnostics` to designated host operators and `ShikshaMitra.SupportAccess.Manage` to authorized school administrators. The school side also requires current admin role membership. The API checks school activity before releasing diagnostics. A support approval confers no general tenant access.
