using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShikshaMitra.Employees;
using ShikshaMitra.EntityFrameworkCore.Configurations;
using ShikshaMitra.EntityFrameworkCore.Groups;
using ShikshaMitra.EntityFrameworkCore.HR.AttendanceAndLeaves;
using ShikshaMitra.EntityFrameworkCore.HR.Calendar.Holidays;
using ShikshaMitra.EntityFrameworkCore.HR.Policies;
using ShikshaMitra.EntityFrameworkCore.HR.WorkShifts;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	// ABP resolves the context per unit of work. Capture the mode once, never per query.
	private readonly bool _registerRead = AttendanceSummaryRead.IsActive(units?.Current);

	// Use a separate internal model provider so the full model's first build cannot block
	// this one. The cache key contains no school identifiers or request-specific data.
	private sealed class RegisterModelKeyFactory : IModelCacheKeyFactory
	{
		public object Create(DbContext context, bool designTime) =>
			(context.GetType(), context is ShikshaMitraDbContext { _registerRead: true }, designTime);
	}

	private int CompleteSummaryRead()
	{
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
		if (ChangeTracker.HasChanges()) throw new NotSupportedException(_salaryRead
			? "Salary editor queries are read-only." : "Attendance summary is read-only.");
		return 0;
	}

	private static void ConfigureRegister(ModelBuilder builder)
	{
		using (builder.Model.DelayConventions())
		{
			ConfigureRegisterRoster(builder);
			builder.ApplyConfiguration(new EmployeeAttendanceConfiguration());
			builder.ApplyConfiguration(new EmployeeLeaveConfiguration());
			builder.ApplyConfiguration(new EmployeeShiftAssignmentConfiguration());
			builder.ApplyConfiguration(new EmployeeWorkShiftConfiguration());
			builder.ApplyConfiguration(new HolidayConfiguration());
			builder.ApplyConfiguration(new StaffAttendanceDayLockConfiguration());
			builder.ApplyConfiguration(new PayrollRunItemSnapshotConfiguration());
			builder.ApplyConfiguration(new SalarySlipConfiguration());
			builder.ApplyConfiguration(new HrPolicyAssignmentConfiguration());
			builder.ApplyConfiguration(new WorkCalendarPolicyConfiguration());
			builder.ApplyConfiguration(new WorkCalendarHolidayConfiguration());
			builder.ApplyConfiguration(new PayrollPolicyConfiguration());
			builder.ApplyConfiguration(new AttendancePolicyConfiguration());
			builder.ApplyConfiguration(new LeavePolicyConfiguration());
			builder.ApplyConfiguration(new LeavePolicyRuleConfiguration());
			builder.ApplyConfiguration(new GroupConfiguration());
			builder.ApplyConfiguration(new GroupMemberConfiguration());
			builder.ApplyConfiguration(new GroupEmployeeRuleConfiguration());
			builder.ApplyConfiguration(new GroupStudentRuleConfiguration());
			builder.ApplyConfiguration(new HrPolicyGroupChangeConfiguration());
		}
	}

	// Authorization and stage access use the directory context. This model only needs
	// the roster projection, assignment join, stage labels and calendar years.
	private static void ConfigureRegisterRoster(ModelBuilder builder)
	{
		var employee = builder.Entity<Employee>();
		EmployeeConfiguration.ConfigureColumns(employee);
		employee.Ignore(x => x.Role);
		employee.Ignore(x => x.Shift);
		employee.Ignore(x => x.ReportingManager);
		employee.Ignore(x => x.ReportingManagerUser);
		employee.Ignore(x => x.AdditionalDetails);
		employee.Ignore(x => x.FamilyMembers);
		employee.Ignore(x => x.BankDetails);
		employee.Ignore(x => x.Documents);
		employee.Ignore(x => x.WorkExperiences);
		employee.Ignore(x => x.Country);
		employee.Ignore(x => x.State);

		var stage = builder.Entity<EducationMediumStage>();
		AcademicSetupsConfiguration.ConfigureStageColumns(stage);
		stage.Ignore(x => x.Standards);
		stage.Ignore(x => x.EducationMedium);
		new AcademicSetupsConfiguration().Configure(builder.Entity<AcademicYear>());
		builder.ApplyConfiguration(new EmployeeOrganizationAssignmentConfiguration());
	}
}
