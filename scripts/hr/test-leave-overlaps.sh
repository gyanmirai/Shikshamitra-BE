#!/usr/bin/env bash
# Run with bash on Ubuntu with postgresql-common, PostgreSQL and psql installed.
set -euo pipefail
cd "$(dirname "$0")"
unset PGHOSTADDR PGSERVICE PGPORT PGOPTIONS
pg_virtualenv -t -o listen_addresses=localhost bash -eu -o pipefail <<'TEST'
export PGHOST=127.0.0.1
createdb --maintenance-db=postgres leave_review_test
export PGDATABASE=leave_review_test
sql() { psql -X -qAt -v ON_ERROR_STOP=1 "$@"; }
school=00000000-0000-0000-0000-000000000001
report() { sql -v tenant_id="$school" "$@" -f leave-overlaps.sql; }
expect() {
    if [[ "$1" != "$2" ]]; then
        printf 'Expected %s, got %s\n' "$2" "$1" >&2
        exit 1
    fi
}
sql -v school="$school" <<'SQL'
CREATE TABLE "AbpTenants" ("Id" uuid PRIMARY KEY, "IsDeleted" boolean DEFAULT false);
INSERT INTO "AbpTenants" ("Id") VALUES (:'school'), (md5('other')::uuid), (md5('empty')::uuid);
INSERT INTO "AbpTenants" VALUES (md5('deleted')::uuid,true);
CREATE TABLE "AppEmployeeLeaves" (
    "TenantId" uuid DEFAULT :'school', "PublicId" int, "EmployeeId" uuid DEFAULT md5('employee')::uuid,
    "Status" int DEFAULT 1, "IsDeleted" boolean DEFAULT false, "StartDateOnly" date, "EndDateOnly" date,
    "HalfDay" boolean DEFAULT false, "HalfDaySession" int, "ShiftHalf" int, "ApprovedLeaveStart" time,
    "ApprovedLeaveEnd" time, "ApprovedLeaveUnits" numeric, "PaidType" int DEFAULT 0, "ApprovedPaidType" int DEFAULT 0,
    "LeavePolicyId" uuid DEFAULT md5('policy')::uuid, "LeavePolicyRuleId" uuid DEFAULT md5('rule')::uuid
);
CREATE TABLE "HR_PayrollRunItems" (
    "TenantId" uuid DEFAULT :'school', "EmployeeId" uuid DEFAULT md5('employee')::uuid, "MonthYear" text,
    "IsDeleted" boolean DEFAULT false, "IsLocked" boolean
);
CREATE TABLE "HR_SalarySlips" (
    "TenantId" uuid DEFAULT :'school', "EmployeeId" uuid DEFAULT md5('employee')::uuid, "MonthYear" text,
    "IsDeleted" boolean DEFAULT false, "Status" int
);
CREATE TABLE "HR_LeaveYearEndSettlementItems" (
    "TenantId" uuid DEFAULT :'school', "EmployeeId" uuid DEFAULT md5('employee')::uuid,
    "SourceLeavePolicyRuleId" uuid DEFAULT md5('rule')::uuid, "IsDeleted" boolean DEFAULT false, "Status" int
);
-- Three overlapping requests, one adjacent, one nested, and a different employee.
INSERT INTO "AppEmployeeLeaves" ("PublicId","StartDateOnly","EndDateOnly","ApprovedLeaveUnits") VALUES
    (1,'2026-12-30','2027-01-02',3), (2,'2027-01-02','2027-01-02',0.5),
    (3,'2027-01-02','2027-01-02',0.5), (4,'2027-01-03','2027-01-03',1),
    (5,'2026-12-31','2026-12-31',1), (6,'2027-01-02','2027-01-02',1);
UPDATE "AppEmployeeLeaves" SET "HalfDay"=true,"HalfDaySession"=1 WHERE "PublicId"=2;
UPDATE "AppEmployeeLeaves" SET "HalfDay"=true,"ShiftHalf"=2,"ApprovedLeaveStart"='13:00',
    "ApprovedLeaveEnd"='17:00',"PaidType"=1,"ApprovedPaidType"=1,"LeavePolicyRuleId"=md5('unpaid')::uuid WHERE "PublicId"=3;
UPDATE "AppEmployeeLeaves" SET "ApprovedPaidType"=NULL WHERE "PublicId"=5;
UPDATE "AppEmployeeLeaves" SET "EmployeeId"=md5('another')::uuid WHERE "PublicId"=6;
INSERT INTO "AppEmployeeLeaves" ("PublicId","StartDateOnly","EndDateOnly","Status","IsDeleted","ApprovedLeaveUnits")
    SELECT 7 + n, '2027-01-02', '2027-01-02', n, n=1, 88 FROM generate_series(0,4) n;
INSERT INTO "AppEmployeeLeaves" ("TenantId","PublicId","StartDateOnly","EndDateOnly","ApprovedLeaveUnits")
    SELECT md5('other')::uuid, n, '2027-01-02', '2027-01-02', 77 FROM generate_series(1,2) n;
INSERT INTO "HR_PayrollRunItems" ("MonthYear","IsLocked","IsDeleted")
    VALUES ('2026-12',true,false), ('2027-01',true,true), ('2027-02',true,false);
INSERT INTO "HR_PayrollRunItems" ("TenantId","MonthYear","IsLocked") VALUES (md5('other')::uuid,'2027-01',true);
INSERT INTO "HR_SalarySlips" ("MonthYear","Status","IsDeleted") VALUES ('2027-01',2,false),('2026-12',1,false),('2026-11',0,false);
INSERT INTO "HR_LeaveYearEndSettlementItems" ("Status") VALUES (2);
INSERT INTO "HR_LeaveYearEndSettlementItems" ("SourceLeavePolicyRuleId","Status","IsDeleted")
    VALUES (md5('unpaid')::uuid,1,false),(md5('unpaid')::uuid,2,true);
SQL

expect "$(report | cut -d'|' -f1-4)" '1|5|2026-12-31|2026-12-31
1|2|2027-01-02|2027-01-02
1|3|2027-01-02|2027-01-02
2|3|2027-01-02|2027-01-02'
expect "$(report -v report=summary)" '6|4|4|1|2|1|4|3'
expect "$(report -v report=evidence | cut -d'|' -f1,6-8,11-19)" '1|3|5.5|5.5|f|{2026-12}|{2026-12}|{2027-01}|t||||
2|0.5|5.5|5.5|t|{}|{}|{2027-01}|t|1|||
3|0.5|0.5|0.5|t|{}|{}|{2027-01}|f||2|13:00:00|17:00:00
5|1|5.5|5.5|f|{2026-12}|{2026-12}|{}|t||||'
expect "$(report -v tenant_id="$(sql -c "select md5('other')")" -v report=summary)" '2|1|2|1|0|0|2|0'
expect "$(report -v tenant_id="$(sql -c "select md5('empty')")" -v report=summary)" '0|0|0|0|0|0|0|0'
if report -v report=typo >/dev/null 2>&1 || report -v tenant_id=bad >/dev/null 2>&1 ||
   report -v tenant_id="$(sql -c "select md5('deleted')")" >/dev/null 2>&1 ||
   report -v tenant_id=00000000-0000-0000-0000-000000000000 >/dev/null 2>&1 ||
   sql -f leave-overlaps.sql >/dev/null 2>&1; then
    echo "Missing or invalid report inputs should fail" >&2
    exit 1
fi
sql -c 'ALTER TABLE "AppEmployeeLeaves" DROP COLUMN "HalfDaySession"'
if report -v report=summary >/dev/null 2>&1; then echo "Incomplete schema accepted" >&2; exit 1; fi
echo 'Leave overlap checks passed.'
TEST
