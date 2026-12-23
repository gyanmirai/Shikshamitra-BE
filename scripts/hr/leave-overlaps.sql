-- psql -X -v tenant_id=<school-uuid> -v report=summary -f scripts/hr/leave-overlaps.sql
-- Omit report for the original restricted pairs. Use report=evidence for restricted request details.
-- Only share aggregate counts. Neither a pair nor the saved units imply an amount to reverse.
\set ON_ERROR_STOP on
\if :{?report}
\else
    \set report pairs
\endif
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '30s';
SET LOCAL search_path = pg_catalog;

SELECT :'report' = 'pairs' AS pairs, :'report' = 'summary' AS summary,
       :'report' NOT IN ('pairs', 'summary', 'evidence') AS invalid_report,
       NOT EXISTS (SELECT FROM public."AbpTenants" WHERE "Id" = :'tenant_id'::uuid AND NOT "IsDeleted") AS missing_school
\gset
\if :invalid_report
    DO $$ BEGIN RAISE EXCEPTION 'Use report=summary, report=pairs or report=evidence.'; END $$;
\elif :missing_school
    DO $$ BEGIN RAISE EXCEPTION 'School missing, deleted or inaccessible. Verify the database and tenant_id.'; END $$;
\endif
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_attribute WHERE attrelid = 'public."AppEmployeeLeaves"'::regclass
                   AND attname = 'HalfDaySession' AND NOT attisdropped) THEN
        RAISE EXCEPTION 'Missing HalfDaySession. Verify the database schema before reviewing historical leave.';
    END IF;
END $$;

-- Match the inclusive school dates in HasOverlappingLeaveAsync, restricted to active approvals.
-- Opposite half days still require review. A shared day may have no shared working time.
WITH approved AS (
    SELECT "PublicId", "EmployeeId", "StartDateOnly", "EndDateOnly", "HalfDay", "HalfDaySession",
           "ApprovedLeaveUnits", "PaidType", "ApprovedPaidType", "LeavePolicyId", "LeavePolicyRuleId",
           "ShiftHalf", "ApprovedLeaveStart", "ApprovedLeaveEnd"
    FROM public."AppEmployeeLeaves"
    WHERE "TenantId" = :'tenant_id'::uuid AND "Status" = 1 AND NOT "IsDeleted"
),
pairs AS (
    SELECT a."PublicId" AS "RequestA", b."PublicId" AS "RequestB",
           greatest(a."StartDateOnly", b."StartDateOnly") AS "FirstSharedDay",
           least(a."EndDateOnly", b."EndDateOnly") AS "LastSharedDay",
           a."HalfDay" AS "HalfDayA", b."HalfDay" AS "HalfDayB",
           a."HalfDaySession" AS "SessionA", b."HalfDaySession" AS "SessionB",
           a."ApprovedLeaveUnits" AS "UnitsA", b."ApprovedLeaveUnits" AS "UnitsB"
    FROM approved a JOIN approved b ON b."EmployeeId" = a."EmployeeId" AND b."PublicId" > a."PublicId"
        AND b."StartDateOnly" <= a."EndDateOnly" AND b."EndDateOnly" >= a."StartDateOnly"
)
\if :pairs
SELECT * FROM pairs ORDER BY "FirstSharedDay", "RequestA", "RequestB";
\else
, affected AS (
    SELECT "RequestA" AS "PublicId" FROM pairs
    UNION
    SELECT "RequestB" FROM pairs
), usage AS (
    -- Sum every approval in the balance bucket exactly once, before filtering to affected requests.
    SELECT a.*, sum("ApprovedLeaveUnits") OVER (PARTITION BY "EmployeeId", "LeavePolicyId", "PaidType") AS "PolicyPaidTypeUsed",
           sum("ApprovedLeaveUnits") OVER (PARTITION BY "EmployeeId", "LeavePolicyRuleId") AS "RuleUsed"
    FROM approved a
), evidence AS (
    SELECT u.*,
           ARRAY(SELECT p."MonthYear" FROM public."HR_PayrollRunItems" p
                 WHERE p."TenantId" = :'tenant_id'::uuid AND p."EmployeeId" = u."EmployeeId"
                   AND p."MonthYear" BETWEEN first_month AND last_month AND NOT p."IsDeleted" AND p."IsLocked"
                 ORDER BY p."MonthYear") AS "LockedMonths",
           slips.finalized, slips.paid,
           EXISTS (SELECT FROM public."HR_LeaveYearEndSettlementItems" y
                   WHERE y."TenantId" = :'tenant_id'::uuid AND y."EmployeeId" = u."EmployeeId"
                     AND y."SourceLeavePolicyRuleId" = u."LeavePolicyRuleId" AND y."Status" = 2
                     AND NOT y."IsDeleted") AS "FinalizedYearEnd"
    FROM usage u JOIN affected USING ("PublicId")
    CROSS JOIN LATERAL (SELECT to_char("StartDateOnly"::timestamp, 'YYYY-MM') AS first_month,
                               to_char("EndDateOnly"::timestamp, 'YYYY-MM') AS last_month) months
    CROSS JOIN LATERAL (
        SELECT coalesce(array_agg(s."MonthYear" ORDER BY s."MonthYear") FILTER (WHERE s."Status" = 1), '{}') AS finalized,
               coalesce(array_agg(s."MonthYear" ORDER BY s."MonthYear") FILTER (WHERE s."Status" = 2), '{}') AS paid
        FROM public."HR_SalarySlips" s
        WHERE s."TenantId" = :'tenant_id'::uuid AND s."EmployeeId" = u."EmployeeId"
          AND s."MonthYear" BETWEEN first_month AND last_month AND NOT s."IsDeleted"
    ) slips
)
\if :summary
SELECT (SELECT count(*) FROM approved) AS "ApprovalsChecked", (SELECT count(*) FROM pairs) AS "OverlapPairs",
       count(*) AS "AffectedApprovals", count(DISTINCT "EmployeeId") AS "AffectedStaff",
       count(*) FILTER (WHERE "HalfDay") AS "HalfDayApprovals",
       count(*) FILTER (WHERE "ApprovedPaidType" IS NULL OR "ApprovedLeaveUnits" <= 0) AS "IncompleteSnapshots",
       count(*) FILTER (WHERE cardinality("LockedMonths") + cardinality(finalized) + cardinality(paid) > 0) AS "PayrollProtected",
       count(*) FILTER (WHERE "FinalizedYearEnd") AS "YearEndSettled"
FROM evidence;
\else
SELECT "PublicId" AS "Request", "StartDateOnly", "EndDateOnly", "PaidType", "ApprovedPaidType",
       "ApprovedLeaveUnits", "PolicyPaidTypeUsed", "RuleUsed", "LeavePolicyId", "LeavePolicyRuleId",
       "HalfDay", "LockedMonths", finalized AS "FinalizedMonths", paid AS "PaidMonths", "FinalizedYearEnd",
       "HalfDaySession", "ShiftHalf", "ApprovedLeaveStart", "ApprovedLeaveEnd"
FROM evidence ORDER BY "PublicId";
\endif
\endif
COMMIT;
