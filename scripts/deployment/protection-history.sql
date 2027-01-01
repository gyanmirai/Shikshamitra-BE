-- Run with psql -X -v ON_ERROR_STOP=1 in a dedicated read-only session.
-- History proves migration registration only. Verify data and keys separately.
BEGIN READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL lock_timeout = '1s';
WITH required(id) AS (
    VALUES ('20261223080725_ProtectEmployeeDataAndScopePayrollMonths'),
           ('20261224180000_ProtectStudentSensitiveData'),
           ('20261228190000_AddVerifiedStudentMigrationAccess'),
           ('20261228231328_ProtectHrStatutoryIdentifiers'),
           ('20261229071028_ProtectHrPayrollEvidence')
)
SELECT required.id,
       CASE WHEN history."MigrationId" IS NULL THEN 'missing' ELSE 'recorded' END AS status
FROM required
LEFT JOIN public."__EFMigrationsHistory" AS history ON history."MigrationId" = required.id
ORDER BY required.id;
ROLLBACK;
