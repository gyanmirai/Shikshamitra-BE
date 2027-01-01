using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EfCoreAttendanceRegisterPolicyReader(
	IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICancellationTokenProvider cancellation) : IAttendanceRegisterPolicyReader, ITransientDependency, IUnitOfWorkEnabled
{
	public async Task<(AttendancePolicy Policy, WorkCalendarPolicy Calendar)?> TryReadUniformAsync(DateOnly start, DateOnly end)
	{
		var db = await contexts.GetDbContextAsync();
		var first = start.ToDateTime(TimeOnly.MinValue);
		var through = PayrollRunRules.GetPayrollPolicyResolutionDate(end.Year, end.Month);
		var years = db.Set<AcademicYear>().Where(y => y.StartDate <= through && y.EndDate >= first);
		// Identical holiday names or capture modes alone do not prove identical timing rules.
		// Only skip membership resolution if every possible winner is the default policy itself.
		var candidates =
			from year in years
			where year.StartDate <= first && year.EndDate >= through && !years.Any(y => y.Id != year.Id)
			join policy in db.Set<AttendancePolicy>() on year.Id equals policy.AcademicYearId
			where policy.IsDefault && policy.Status == HrPolicyStatus.Active
			join calendar in db.Set<WorkCalendarPolicy>() on policy.WorkCalendarPolicyId equals calendar.Id into calendars
			from calendar in calendars.DefaultIfEmpty()
			select new
			{
				Policy = policy,
				Calendar = calendar,
				DifferentAssignment = db.Set<HrPolicyAssignment>().Any(a => a.AcademicYearId == year.Id && a.IsActive &&
					a.EffectiveFrom <= through && (!a.EffectiveTo.HasValue || a.EffectiveTo >= first) &&
					a.AttendancePolicyId != policy.Id)
			};

		// Count defaults before rejecting a missing or inactive calendar.
		var rows = await candidates.AsNoTracking().Take(2).ToListAsync(cancellation.Token);
		if (rows is not [{ DifferentAssignment: false, Calendar: { Status: HrPolicyStatus.Active } work } row] ||
			work.AcademicYearId != row.Policy.AcademicYearId) return null;
		return (row.Policy, work);
	}
}