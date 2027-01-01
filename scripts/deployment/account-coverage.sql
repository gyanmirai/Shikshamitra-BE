-- Both psql variables are required. Use host or a tenant UUID and all or a role UUID.
BEGIN READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL lock_timeout = '1s';

WITH selection AS (
    SELECT NULLIF(:'scope', 'host')::uuid AS tenant_id,
           NULLIF(:'cohort', 'all')::uuid AS role_id
)
SELECT count(*) AS accounts,
       count(*) FILTER (WHERE NOT u."IsActive") AS suspended,
       count(*) FILTER (WHERE u."IsActive" AND u."TwoFactorEnabled") AS active_mfa_enabled,
       count(*) FILTER (WHERE u."IsActive" AND NOT u."TwoFactorEnabled") AS active_mfa_disabled
FROM public."AbpUsers" AS u
CROSS JOIN selection AS s
WHERE u."TenantId" IS NOT DISTINCT FROM s.tenant_id
  AND NOT u."IsDeleted"
  AND (s.role_id IS NULL OR EXISTS (
      SELECT 1
      FROM public."AbpUserRoles" AS membership
      WHERE membership."UserId" = u."Id"
        AND membership."TenantId" IS NOT DISTINCT FROM s.tenant_id
        AND membership."RoleId" = s.role_id
  ));

ROLLBACK;
