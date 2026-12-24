---
module: host-tenants
domain: platform
content_type: Reference
status: canonical
updated_on: 2026-12-23
owner: backend-team
audience: humans-and-agents
---

# Host tenant workflows

TL;DR: bootstrap one host account, provision schools transactionally and suspend access through one audited action.

## Bootstrap

Routine deployment with `ShikshaMitra__Seeders__Enabled=false` applies only schema changes.
For an approved first installation, run DbMigrator separately with `ShikshaMitra__Seeders__Enabled=true` and `ShikshaMitra__Seeders__Profile=Minimal`.
Set `DOTNET_ENVIRONMENT` explicitly to the target environment and run the Release DLL from its directory for both preflight and installation.
When running from source, use `dotnet run --no-launch-profile -c Release` because the development launch profile selects Development and skips production checks.
Set `ShikshaMitra__HostAdmin__Email` and `ShikshaMitra__HostAdmin__Password` through secure configuration.
`ShikshaMitra__HostAdmin__UserName` defaults to admin.
Keep the same username on reruns.
Configure client IDs and redirect URLs for the destination.
Outside Development, supply a distinct `OpenIddict__Applications__ShikshaMitra_NextJs__ClientSecret` through secure configuration if that confidential client is enabled.
Set the matching client ID and secret for the frontend server's sign-in and token refresh handlers before testing.
Keep these credentials out of browser code, logs and documentation.
Bootstrap does not rotate existing client secrets.
Use `--check-bootstrap-configuration` to validate first-install credentials are present and the active profile and confidential client settings pass preflight without contacting the database.
Verify each root URL separately because the packaged defaults target local development.
Minimal registers only configured callbacks and skips the extra localhost aliases used by demo seeding.

Minimal creates the host account and missing OpenID scopes and applications in one transaction.
It skips generic identity and sample-school seeding even when test logins or forced reruns are enabled.
An omitted or blank profile selects Minimal.
Unknown profiles fail before migration when seeding is enabled.
Only an explicit FastDemo or FullDemo profile with `DOTNET_ENVIRONMENT=Development` can run sample-school seeding.
Use demo profiles only on isolated disposable development databases.

An existing account is reused untouched.
A new account is created with normal identity validation and assigned the admin role.
Only a newly created host admin role receives the four tenant-management defaults.
Existing roles and accounts keep their current grants, including deliberate revocations.
An operator must explicitly grant `AbpTenantManagement.Tenants.ManageStatus` to an existing authorized host administrator through ABP permission management before enabling status changes.
Do not reset a database, reseed existing grants or introduce a role-name bypass to supply this permission.

## Rollout

Apply migration `20261008065255_HostTenantManagement` before starting the updated API.
Existing schools default to active and retain their institute details.
Run the migrator with secure bootstrap configuration only when the configured host account is missing.
Deploy the backend before the frontend because login initialization requires `/api/host/session-context`.
Sign in with an empty School code and verify the host's exact tenant grants.

## Create a school

1. Authenticate a host identity and check Create.
2. Validate the typed details and unique school code through ITenantManager.
3. Insert the tenant and mark it active.
4. Change into the new tenant and initialize built-in roles plus initial role grants.
5. Create the school admin with a validated password and assign admin.
6. Commit the transaction; any failed identity operation rolls back tenant and identity writes.

## Suspend and restore

1. Check host identity and ManageStatus.
2. Compare the submitted concurrency stamp.
3. Require a reason for suspension.
4. Persist status and history in the same transaction.
5. Subsequent tenant resolution and token checks observe persisted status, including warmed caches.
6. Reactivation restores login and request access without deleting or reseeding data.

## Pause or resume HR writes

1. Open **HR availability** for the school in Host Tenant Management.
2. Review the effective state and whether it comes from the product default or a school override.
3. Enter a reason and choose **Pause attendance and leave writes** or **Resume attendance and leave writes**.
4. If another operator changed availability, reload the saved state before submitting again.

An admitted write can finish before the pause takes effect.
After the pause commits, the school can continue using setup, authorized record reads, Academic coverage and payroll.
Re-create any CSV preview made before a pause or resume.
