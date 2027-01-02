# Security Implementation

## Human session lifetime and credential changes

Human sessions issued by password sign-in and authorization-code authorization receive a time-limited Data Protection proof bound to the account, school and current security stamp. The default duration is twelve hours, configurable with `Security:SessionMaxHours` between one and 24 hours. Refresh and code exchange must present the original valid proof. They cannot renew its expiry. Access and refresh token lifetimes are bounded by the remaining proof duration while retaining shorter client-specific token settings.

API requests bearing the proof also check it against the persisted account state. Password changes and other changes that rotate the security stamp invalidate both the old refresh grant and proof-bearing access tokens. The check reuses the indexed account read for privileged session enforcement. This applies independently of the separate authenticator proof. Machine-client credentials follow their existing service authentication policy.

The account owner can terminate all sessions through `POST /api/security/me/sessions/revoke-all` using the current bearer token and current password. The service resolves the owner from the authenticated principal, checks the school and active account, rejects impersonation, and verifies the password with identity lockout accounting. Successful verification rotates the security stamp, revokes the account's stored OpenIddict grants, and records `AllSessionsRevoked` in the identity security log. The password is excluded from application auditing. The endpoint returns 204 on completion and a generic 400 on failed password verification.

The native Identity application cookie uses the same configurable maximum duration, fixed expiration and security-stamp revalidation. Authorization-code session proofs are capped by the initiating browser cookie deadline and are bound to the authenticated cookie's security stamp. If that stamp has changed since cookie validation, the ongoing authorization request cannot issue a new session proof. Existing native cookies issued without the fixed deadline require sign-in. A new password or current-stamp change invalidates older native cookies when they are validated.

At rollout, older human refresh grants that lack a proof require a new sign-in. Previously issued access tokens without a proof remain subject to the existing expiry, suspension and authorization controls. Review legacy token expiration and coordinate key-ring availability across instances before enabling the release. Verify real authorization-code and external identity workflows in staging. Inactivity expiry, individual session termination, session inventory and production concurrency require further work. See [NIST session management guidance](https://pages.nist.gov/800-63-4/sp800-63b.html#SessionManagement).

## Password screening

The ABP identity manager registers a server-side password validator for new password creation, change and reset. It checks the full candidate password against an offline common-password snapshot, using lower-case fingerprints for the comparison. It also rejects predictable variants whose letters match the account username, email local part, current school name or the documented terms ShikshaMitra, Shikskamitra, Gyanmirai, school, admin, administrator, principal, teacher, student, parent, finance, payroll, HR, password, qwerty, welcome and letmein. Digits and punctuation do not make those terms acceptable on their own. Longer phrases containing these words alongside other distinct words remain eligible under the configured identity policy. Existing password verification and stored hashes retain ABP behavior.

The embedded snapshot has 97,746 distinct SHA-256 fingerprints truncated to 128 bits, derived from the [NCSC common-password list in SecLists at commit 1a7bb9127](https://github.com/danielmiessler/SecLists/blob/1a7bb9127eca9e6ff2fc0301c597fe6e16a0cb56/Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt). The source SHA-256 is `c2e5696882c603b76bb67a47ee970897e5a76fc4c3f5547abe3d0ca340c576e0` and embedded binary SHA-256 is `2dd10b44299341e562e404afb09f2653c03a31e6089bf60293bbc63540b2686b`. Attribution is retained beside the resource. Reproduce from the pinned snapshot using PowerShell 7 and `scripts/testing/build-common-password-blocklist.ps1 -SourcePath <local-copy>`. No candidate password or fingerprint is sent to a lookup service or written to application logs by this validator.

Review the snapshot periodically, confirm coverage against actual tenant password policies, and plan an approved update before replacing the pinned data. Existing composition and length settings are separate. See [NIST SP 800-63B](https://pages.nist.gov/800-63-4/sp800-63b.html) and the ASVS Level 2 register.

## Office uploads

Office document validation checks archive entry count, entry names, duplicate parts, declared and streamed expanded size, entry CRC consistency, standard document structure and macro-content restrictions. The existing 50 MiB expanded-size limit applies before the Office archive is accepted. Attendance Excel uploads use the same validator before opening the workbook, and sparse rows retain their original worksheet row numbers. The attendance upload limit remains 5 MiB. Run `FileValidationService_Tests` and `AttendanceImportHeaderAliases_Tests`, including generated templates, expansion limits, incorrect entry-size declarations and malformed archives. Verify representative upload sizes in staging.

Profile picture validation requires the file extension to match the detected JPEG, PNG, GIF or WebP signature. Signature validation is an initial file-type check. Review image decoding, dimension limits and malware scanning at each upload and delivery path.

## External PDF assets

The generic PDF renderer accepts remote images or fonts only from exact HTTPS asset URLs listed in the platform-managed `Pdf:AllowedRemoteAssets` configuration array. Without entries, remote fetching is disabled. Use fixed port-443 URLs without credentials, query strings or fragments. Local images, embedded fonts and the existing seating PDF do not need this configuration.

The remote reader checks all DNS answers before connecting to a validated public address, uses normal TLS certificate validation, disallows redirects, proxies and cookies, and limits each response to 5 MiB and ten seconds. Keep the allowlist under deployment control and use only trusted asset providers. Verify outbound network restrictions in staging. The web push client shares the public-address and pinned-connection checks. See [OWASP SSRF prevention](https://cheatsheetseries.owasp.org/cheatsheets/Server_Side_Request_Forgery_Prevention_Cheat_Sheet.html).

Cross-cutting backend security documentation.

- [ASVS Level 2 review register and verification procedure](./asvs-level-2.md)

- [Permission consistency standard and mandatory checklist](./permission-consistency.md)
- [Permission consistency validation and outstanding findings](./permission-consistency-validation.md)
- [Fresh FullDemo release and recovery steps](./permission-consistency-release.md)
- [Permission-driven administrator access](./admin-bypass-permissions.md)
- [Transport report permissions and export fields](./transport-report-access.md)
- [Attendance row security pilot and staging decision](./attendance-row-security.md)

## Pull requests to main

The [Security Regression workflow](../../../.github/workflows/security-regression.yml) runs with read-only repository access. It does not deploy. Keep the local release checks in place.

1. The `source-security` job checks the proposed history and merge result with a checksum-pinned Gitleaks release. Findings are redacted. Treat exposed credentials as incidents even after the file changes.
2. The `security-backend` job audits direct and transitive NuGet dependencies. High and critical advisories or audit service failures block the build. The Release builds enable .NET security analyzers and treat the listed diagnostics as errors. The [diagnostic check](../../../scripts/testing/check-security-diagnostics.py) additionally blocks CA2100 and CA5394 in changed files. Existing warnings elsewhere remain visible for review.
3. The regression job runs permission, tenant, migration, recovery, document, reporting, banking and payroll checks using synthetic data. Its PostgreSQL service is disposable. Keep production settings and deployment credentials out of the workflow.

After publication, have an administrator require both checks in the rules for `main` and protect changes to workflow and validation files with independent review. Use an approved disposable pull request with a deliberately failing assertion in `SecurityReleaseWorkflow_Tests`. Confirm GitHub denies merging, then fix the assertion and confirm the updated commit passes. Record the commit IDs, check URLs and merge decision. A successful local test cannot verify those settings.

## Check account coverage before enforcing MFA

Use an authorized read-only connection for one environment at a time. Run the [account coverage query](../../../scripts/deployment/account-coverage.sql) once for the host and separately for each school on its own connection. Replace placeholders with approved identifiers. Keep the output restricted.

```sh
psql -X -v ON_ERROR_STOP=1 -v scope=host -v cohort=all -f scripts/deployment/account-coverage.sql
psql -X -v ON_ERROR_STOP=1 -v scope='SCHOOL_UUID' -v cohort='ROLE_UUID' -f scripts/deployment/account-coverage.sql
```

Use `all` for a baseline, then check administrator, finance, HR and support role IDs separately. A user with several roles can appear in several results. Investigate empty cohorts against the authorized roster. Review direct grants, inherited permissions and emergency accounts separately. The query counts the local two-factor flag for active accounts and excludes soft-deleted users. Verify actual challenges, external identity policies, recovery and suspension with synthetic accounts before enabling enforcement.

## Authenticator enrollment

The account owner can enroll a time-based authenticator app. Both endpoints require authentication. The application resolves the current identity and checks the school, active status, password-change requirement and impersonation claim. Clients cannot choose a user ID. Keep host and school tests separate.

- `POST /api/security/me/authenticator/begin` checks the current password before issuing a new setup key and a ten-minute ASP.NET Core Data Protection ticket. For an enrolled account, a password alone returns only the enrollment status. Replacement requires the current password and consumes an unused recovery code. Replacement requires a confirmed email address. For initial enrollment and replacement, the protected ticket holds the proposed key until confirmation. An invalid code leaves the existing key and session usable for another attempt.
- `POST /api/security/me/authenticator/confirm` validates the ticket against the account, tenant and security stamp. A valid authenticator code enables verification and returns ten recovery codes once. The restricted identity security log records `AuthenticatorEnrolled` or `AuthenticatorReplaced`. Successful enrollment rotates the security stamp and creates recovery codes. Replacement also queues an alert to the confirmed email. Restrict job storage and verify delivery before the pilot. Keep enforcement on to reject prior session proofs. Exclude request and response bodies from log collection.
- The Next.js credentials flow follows [ABP's password grant](https://github.com/abpframework/abp/blob/ecc3c95dba1d2061c81d35121e17c3db1ef696cd/modules/openiddict/src/Volo.Abp.OpenIddict.AspNetCore/Volo/Abp/OpenIddict/Controllers/TokenController.Password.cs). A challenge, an invalid code or a used recovery code must never issue an access token.

Before rollout, verify all instances in one environment share a protected Data Protection key ring, keep other environments isolated and confirm clock synchronization. Restrict access to identity token storage, backups and logs. Confirm protection at rest for authenticator keys and recovery material. A successful local login does not prove those controls. Rehearse recovery and lost-device handling with synthetic users. Never ask a user to send an authenticator key or recovery code to support.

See [Microsoft's authenticator guidance](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity-enable-qrcodes?view=aspnetcore-10.0) and [OWASP's factor replacement guidance](https://cheatsheetseries.owasp.org/cheatsheets/Multifactor_Authentication_Cheat_Sheet.html#changing-mfa-factors). Use the [privileged account recovery drill](privileged-account-recovery.md) before enabling a pilot cohort.

## Privileged API access

The default value of `Security:RequirePrivilegedMfa` is true. Keep enforcement enabled in each deployed environment. Test fixtures with synthetic identities use a separate configuration. The enforcement suite exercises the actual bearer flow with the policy on.

The approved temporary rollout pause uses `Security:PauseAuthenticatorLogin` (Azure App Service setting `Security__PauseAuthenticatorLogin`). The default is `false`. The current live Staging deployment explicitly sets it to `true` until the rollout resumes. This allows password-only grants for enrolled accounts and removes mandatory enrollment for ordinary application API access, while retaining the registered authenticator keys, recovery codes and session validation. An explicitly submitted second factor is still verified. School support access continues to require an actual MFA proof. The pause affects all schools and host accounts, so restrict changes to authorized deployment operators.

To resume, set `Security__PauseAuthenticatorLogin=false` and keep `Security__RequirePrivilegedMfa=true` on all API instances. Password-only sessions from enrolled users cannot refresh or access application APIs once enforcement resumes. Privileged users who have yet to enroll must complete setup. No authenticator replacement or database update is needed.

- School and host API requests check the current account on its own connection. Missing, disabled and deleted accounts receive HTTP 401.
- The policy covers host users and school administrator, IT administrator, HR, finance and accountant roles. It also checks grants assigned directly or through current roles, including organization-unit roles. Read [the query](../../../src/ShikshaMitra.EntityFrameworkCore/HostTenants/AccessReadDbContext.Mfa.cs) for the exact names. A grant can trigger verification even if another rule restricts its use. Self-service HR grants can therefore require setup.
- Until enrollment, those users receive HTTP 403 and `MFA_ENROLLMENT_REQUIRED` on application APIs except the two self-service setup POSTs. Access tokens obtained with a password still require these server checks. Review any additional resource server before allowing it to accept the same tokens.
- For enrolled accounts the server verifies a protected claim issued after successful second-factor authentication. The claim expires after twelve hours by default. Set `Security:MfaSessionHours` to an integer from 1 through 24. The server clamps values outside that range and applies changes to newly issued proofs. Each proof is bound to the account, school and security stamp. Refresh preserves the original expiration. A stale or missing claim requires a new sign-in. Only clients supporting this challenge should enter the pilot.

### Deployment checks

1. Confirm the frontend challenge and setup screens are available, every instance uses the same protected key ring in this environment, the roster is current and assisted recovery has been rehearsed. Schedule a reauthentication window.
2. Test a host administrator, school administrator, custom payroll role, direct finance grant and ordinary account. Promote an active user while signed in. Verify the existing token loses workspace access. Try setup, sign-in and refresh, then suspend the account. Verify another school remains unaffected.
3. Run `PrivilegedMfaApi_Tests` and the disposable PostgreSQL permission integration suite. Measure full HTTP p95 under representative load. If verification, recovery or latency fails, hold rollout and preserve the last tested deployment. Do not use an enforcement override to recover an individual account.

## Temporary school support

Apply migration `20261231052220_SchoolSupportDiagnostics` before enabling the [support endpoints](../../modules/host-tenants/api.md#school-support-diagnostics). Verify the shared protected key ring and clock synchronization. Restrict case records to authorized staff. Check the named operator and school using a separate verified channel before approval.

Run `SchoolSupportApi_Tests` and rehearse suspension, simultaneous approval and revocation across instances with synthetic schools. Verify that only the two setup flags and expiry are returned. Match grant IDs to timestamped reads in restricted storage. Preserve these records under the approved audit retention schedule. For rollback, remove the grants to the two permissions and revert the application while keeping both tables. A schema downgrade drops the audit history.
