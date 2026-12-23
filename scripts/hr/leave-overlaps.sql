-- Run with psql -X -v ON_ERROR_STOP=1 -v tenant_id=<school-uuid> -f scripts/hr/leave-overlaps.sql
-- Run on one authorized school at a time. Keep the result in its restricted HR review.
-- EmployeeLeaveStatusType.Approved = 1. Stored dates are inclusive school dates.
-- Pairs are evidence for review, never amounts to deduct or reverse.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '30s';

SELECT a."PublicId" AS "RequestA", b."PublicId" AS "RequestB",
       greatest(a."StartDateOnly", b."StartDateOnly") AS "FirstSharedDay",
       least(a."EndDateOnly", b."EndDateOnly") AS "LastSharedDay",
       a."HalfDay" AS "HalfDayA", b."HalfDay" AS "HalfDayB",
       a."HalfDaySession" AS "SessionA", b."HalfDaySession" AS "SessionB",
       a."ApprovedLeaveUnits" AS "UnitsA", b."ApprovedLeaveUnits" AS "UnitsB"
FROM "AppEmployeeLeaves" AS a
JOIN "AppEmployeeLeaves" AS b
  ON b."TenantId" = a."TenantId" AND b."EmployeeId" = a."EmployeeId"
 AND b."PublicId" > a."PublicId"
 AND b."StartDateOnly" <= a."EndDateOnly" AND b."EndDateOnly" >= a."StartDateOnly"
WHERE a."TenantId" = :'tenant_id'::uuid
  AND a."Status" = 1 AND b."Status" = 1
  AND NOT a."IsDeleted" AND NOT b."IsDeleted"
ORDER BY "FirstSharedDay", "RequestA", "RequestB";

COMMIT;
