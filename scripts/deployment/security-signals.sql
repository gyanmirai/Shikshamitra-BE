\getenv scope MONITOR_SCOPE
BEGIN READ ONLY;
SET LOCAL statement_timeout = '8s';
SET LOCAL lock_timeout = '1s';
SET LOCAL search_path = pg_catalog;
SET LOCAL TIME ZONE 'UTC';

WITH config AS (
    SELECT NULLIF(:'scope', 'host')::uuid AS school,
           CURRENT_TIMESTAMP AS observed,
           CURRENT_TIMESTAMP - make_interval(mins => :'minutes'::integer) AS since
), recent AS (
    SELECT l."Id", l."UserId", l."HttpStatusCode"
    FROM public."AbpAuditLogs" l CROSS JOIN config c
    WHERE (l."TenantId" = c.school OR (c.school IS NULL AND l."TenantId" IS NULL))
      AND l."ExecutionTime" > c.since AND l."ExecutionTime" <= c.observed
), actions AS (
    SELECT r."UserId", r."HttpStatusCode", a."MethodName" AS method, a."ServiceName" AS service
    FROM recent r JOIN public."AbpAuditLogActions" a ON a."AuditLogId" = r."Id"
    CROSS JOIN config c
    WHERE (a."TenantId" = c.school OR (c.school IS NULL AND a."TenantId" IS NULL))
), releases AS (
    SELECT "UserId" AS actor FROM actions
    WHERE service IN ('StudentReportExport', 'TransportReportExport') AND method = 'Released'
       OR ("HttpStatusCode" BETWEEN 200 AND 299 AND (service, method) IN (
           ('ShikshaMitra.Controllers.TenantSettings.InstituteReportController', 'Download'),
           ('ShikshaMitra.Controllers.TenantSettings.SchoolDocumentsController', 'FileAsync'),
           ('ShikshaMitra.Controllers.HR.Employees.EmployeeDocumentController', 'DownloadAsync'),
           ('ShikshaMitra.Controllers.HR.Payroll.SalarySlips.PayslipDocumentController', 'GetPdfAsync'),
           ('ShikshaMitra.HttpApi.Controllers.Students.Records.StudentAdmissionEvidenceController', 'DownloadAsync'),
           ('ShikshaMitra.Students.StudentEnrollments.Admissions.AdmissionDocumentVerificationController', 'DownloadAsync')
       ))
    UNION ALL
    SELECT h."ActorUserId" FROM public."HR_AuditEvents" h CROSS JOIN config c
    WHERE h."TenantId" = c.school
      AND h."Action" IN ('report_file_released', 'settlement_export_released')
      AND h."OccurredAt" > c.since AND h."OccurredAt" <= c.observed
)
SELECT json_build_object(
    'audit_silent', NOT EXISTS (SELECT FROM recent),
    'privilege_activity', EXISTS (
        SELECT FROM actions
        WHERE (service ~ '(^|[.])(ShikshaMitra)?Permission(AppService|Controller)$'
               AND method IN ('Update', 'UpdateAsync', 'UpdateUserOverridesAsync', 'UpdateUserPermissions'))
           OR (service ~ '(^|[.])(School)?Identity(Role|User)(AppService|Controller)$'
               AND method IN ('CreateAsync', 'UpdateAsync', 'DeleteAsync', 'UpdateRolesAsync',
                              'Create', 'Update', 'Delete', 'UpdateRoles'))
           OR (service ~ '(^|[.])UserScope(AppService|Controller)$'
               AND method IN ('AssignScopeAsync', 'BulkAssignAsync', 'RevokeScopeAsync',
                              'RevokeUserScopesAsync', 'UpdateManualAcademicScopeAsync'))
    ),
    'export_burst', EXISTS (
        SELECT FROM releases WHERE actor IS NOT NULL
        GROUP BY actor HAVING count(*) >= :'limit'::integer
    ),
    'unattributed_export', EXISTS (SELECT FROM releases WHERE actor IS NULL)
);
ROLLBACK;
