using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentDashboardSetupQuery(IRepository<StudentOnboardingCase, Guid> onboarding,
	IUserScopeAccessService userScopes) : ApplicationService
{
	internal async Task<IQueryable<StudentOnboardingCase>> ScopedCasesAsync()
	{
		var tenantId = CurrentTenant.Id;
		return StudentOnboardingAppService.ApplyCaseScope((await onboarding.GetQueryableAsync())
			.Where(row => row.TenantId == tenantId), await userScopes.GetCurrentUserScopeAsync());
	}

	internal async Task<IQueryable<StudentOnboardingCase>> ScopedAsync(StudentModuleDashboardFilter filter) =>
		(await ScopedCasesAsync()).Where(row => row.AcademicYearId == filter.YearId &&
			(!filter.BoardId.HasValue || row.IntendedBoardId == filter.BoardId) &&
			(!filter.MediumId.HasValue || row.IntendedMediumId == filter.MediumId) &&
			(!filter.StandardId.HasValue || row.IntendedStandardId == filter.StandardId) &&
			(!filter.DivisionId.HasValue || row.DivisionId == filter.DivisionId));

	internal async Task<(int Overdue, int DueToday, int Blockers, int Ready)> CountsAsync(
		StudentModuleDashboardFilter filter, StudentDashboardTaskDates dates)
	{
		var unfinished = StudentOnboardingAppService.UnfinishedCases(await ScopedAsync(filter));
		var counts = await AsyncExecuter.FirstOrDefaultAsync(unfinished.GroupBy(_ => 1).Select(group => new
		{
			Overdue = group.Count(row => row.DueAt < dates.Now),
			DueToday = group.Count(row => row.DueAt >= dates.Now && row.DueAt < dates.NextSchoolDay),
			Blockers = group.Count(row => row.Status == StudentOnboardingStatus.NeedsAttention && row.DueAt >= dates.NextSchoolDay),
			Ready = group.Count(row => row.Status == StudentOnboardingStatus.ReadyForActivation && !row.StudentEnrollmentId.HasValue)
		}));
		return counts == null ? default : (counts.Overdue, counts.DueToday, counts.Blockers, counts.Ready);
	}
}
