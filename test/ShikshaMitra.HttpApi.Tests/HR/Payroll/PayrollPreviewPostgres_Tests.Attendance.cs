using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	private Task SeedAttendanceEvidenceAsync(int batch, DateOnly first) => WithDatabaseAsync(async db =>
	{
		var start = first.ToDateTime(TimeOnly.MinValue);
		var year = await db.Set<AcademicYear>().SingleAsync(x => x.StartDate <= start && x.EndDate >= start);
		var policy = new LeavePolicy(Guid.NewGuid(), TenantId, year.Id, $"Payroll leave {batch}", year.StartDate,
			year.EndDate, HrPolicyStatus.Active);
		var paid = new LeavePolicyRule(Guid.NewGuid(), TenantId, policy.Id, LeavePaidType.Paid,
			LeaveEntitlementMode.Limited, LeaveAccrualPolicyType.Yearly, 12, false, null, false, null, true, 0, 12, true, null, false);
		policy.ReplaceRules([paid, new LeavePolicyRule(Guid.NewGuid(), TenantId, policy.Id, LeavePaidType.Unpaid,
			LeaveEntitlementMode.Unlimited, LeaveAccrualPolicyType.Yearly, null, false, null, false, null, true, 0, 30, true, null, true)]);
		db.Add(policy);
		var shift = new EmployeeWorkShift(Guid.NewGuid(), TenantId, $"Payroll shift {batch}", new(9, 0), new(17, 0));
		db.Add(shift);
		await db.SaveChangesAsync();
		var leaveDay = first.AddDays(((int)DayOfWeek.Wednesday - (int)first.DayOfWeek + 7) % 7);
		// Give every tenth employee approved morning leave and an accepted afternoon punch.
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "HR_EmployeeShiftAssignments" ("Id", "TenantId", "EmployeeId", "WorkShiftId", "ShiftName",
				"EffectiveFrom", "StartTime", "EndTime", "Provenance", "ConcurrencyStamp", "ExtraProperties", "CreationTime", "IsDeleted")
			SELECT gen_random_uuid(), e."TenantId", e."Id", {shift.Id}, {shift.ShiftName}, DATE '2026-04-01',
				TIME '09:00', TIME '17:00', 'Synthetic', gen_random_uuid()::text, jsonb_build_object()::text, NOW(), false
			FROM "AppEmployees" e WHERE e."TenantId" = {TenantId} AND e."EmployeeCode" LIKE 'PERF-' || {batch} || '-%';

			INSERT INTO "AppEmployeeLeaves" ("Id", "TenantId", "EmployeeId", "LeavePolicyId", "LeavePolicyRuleId",
				"PaidType", "ApprovedPaidType", "ApprovedLeaveUnits", "HalfDay", "ShiftHalf", "Status",
				"StartDate", "EndDate", "StartDateOnly", "EndDateOnly", "ApprovedShiftAssignmentId",
				"ApprovedSchoolTimeZoneId", "ApprovedLeaveStart", "ApprovedLeaveEnd", "ApprovedExpectedWorkStart",
				"ApprovedExpectedWorkEnd", "ConcurrencyStamp", "ExtraProperties", "CreationTime", "IsDeleted")
			SELECT gen_random_uuid(), e."TenantId", e."Id", {policy.Id}, {paid.Id},
				{(int)LeavePaidType.Paid}, {(int)LeavePaidType.Paid}, 0.5, true, {(int)LeaveShiftHalf.First}, {(int)EmployeeLeaveStatusType.Approved},
				{leaveDay}, {leaveDay}, {leaveDay}, {leaveDay}, s."Id", 'Asia/Kolkata', TIME '09:00', TIME '13:00',
				TIME '13:00', TIME '17:00', gen_random_uuid()::text, jsonb_build_object()::text, NOW(), false
			FROM "AppEmployees" e JOIN "HR_EmployeeShiftAssignments" s ON s."EmployeeId" = e."Id" AND s."TenantId" = e."TenantId"
			WHERE e."TenantId" = {TenantId} AND e."EmployeeCode" LIKE 'PERF-%0';

			INSERT INTO "AppEmployeeAttendances" ("Id", "TenantId", "EmployeeId", "AttendanceDate", "StatusType",
				"Source", "CreationTime", "IsDeleted", "SchoolLocalTimeIn", "SchoolLocalTimeOut", "ResolvedPunchInUtc",
				"ResolvedPunchOutUtc", "AcceptedSchoolTimeZoneId", "CanonicalPunchAdopted", "AcceptedHalfDayLeaveId",
				"AcceptedExpectedWorkStart", "AcceptedExpectedWorkEnd", "AcceptedHalfDayOutcome", "AcceptedHalfDayCaptureMode")
			SELECT gen_random_uuid(), e."TenantId", e."Id", d::date,
				CASE WHEN l."Id" IS NULL THEN 'Present' ELSE 'HalfDayLeave' END, 0, NOW(), false,
				COALESCE(l."ApprovedExpectedWorkStart", TIME '09:00'), TIME '17:00',
				(d::date + COALESCE(l."ApprovedExpectedWorkStart", TIME '09:00')) AT TIME ZONE 'Asia/Kolkata',
				(d::date + TIME '17:00') AT TIME ZONE 'Asia/Kolkata', 'Asia/Kolkata', true, l."Id",
				l."ApprovedExpectedWorkStart", l."ApprovedExpectedWorkEnd",
				CASE WHEN l."Id" IS NOT NULL THEN {(int)ApprovedHalfDayAttendanceOutcome.Worked} END,
				CASE WHEN l."Id" IS NOT NULL THEN {(int)AcceptedHalfDayCaptureMode.Timed} END
			FROM "AppEmployees" e CROSS JOIN generate_series({first}::timestamp, {first.AddMonths(1).AddDays(-1)}::timestamp, '1 day') d
			LEFT JOIN "AppEmployeeLeaves" l ON l."TenantId" = e."TenantId" AND l."EmployeeId" = e."Id" AND l."StartDateOnly" = d::date
			WHERE e."TenantId" = {TenantId} AND e."EmployeeCode" LIKE 'PERF-%';
			""");
	});

	private Task AssertAttendanceEvidenceAsync(string month) => WithDatabaseAsync(async db =>
	{
		var synthetic = db.Set<ShikshaMitra.HR.Employees.Employee>().Where(x => x.EmployeeCode.StartsWith("PERF-"));
		var snapshots = from row in db.Set<PayrollRunItemSnapshot>()
			join employee in synthetic on row.EmployeeId equals employee.Id
			where row.MonthYear == month
			select new { row.CorrectionBasisJson, row.CorrectionBasisVersion, employee.EmployeeCode };
		(await snapshots.CountAsync(x => x.CorrectionBasisJson != null)).ShouldBe(await synthetic.CountAsync());
		var sample = await snapshots.FirstAsync(x => x.EmployeeCode.EndsWith("0"));
		var basis = FrozenPayrollAttendanceBasis.Read(sample.CorrectionBasisVersion, sample.CorrectionBasisJson)!;
		basis.Days.ShouldAllBe(x => x.DailyPolicy != null && x.In.IsCanonical && x.Out.IsCanonical);
		var half = basis.Days.Single(x => x.Mode == FrozenAttendanceMode.ApprovedHalfTimed);
		half.Status.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
		half.LeaveUnits!.PaidUnits.ShouldBe(0.5m);
		half.In.SchoolClock.ShouldBe(new TimeOnly(13, 0));
	});
}
