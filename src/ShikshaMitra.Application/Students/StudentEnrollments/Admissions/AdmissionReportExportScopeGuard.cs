using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed record AdmissionReportExportScope(Guid[] SubjectIds, Guid[] SetupCaseIds);

[RemoteService(false)]
public class AdmissionReportExportScopeGuard(AdmissionApplicationScopeAccessService applications,
	AdmissionInquiryScopeAccessService inquiries, IRepository<StudentOnboardingCase, Guid> cases,
	IUserScopeAccessService userScope) : ApplicationService, ITransientDependency
{
	internal async Task EnsureAsync(AdmissionReportInput request, AdmissionReportExportScope manifest)
	{
		var subjectIds = manifest.SubjectIds;
		if (request.ReportType == "Inquiry")
		{
			if (subjectIds.Length == 0) return;
			var scoped = await inquiries.GetScopedQueryAsync();
			EnsureSameCount(subjectIds.Length,
				await AsyncExecuter.CountAsync(scoped.Where(row => Enumerable.Contains(subjectIds, row.Id))));
			return;
		}

		var setupIds = manifest.SetupCaseIds;
		var setupDocuments = request.ReportType == "Documents" && request.DocumentSection == "setup";
		if (setupDocuments) setupIds = subjectIds;
		if (subjectIds.Length == 0 && setupIds.Length == 0) return;

		var scopedApplications = await applications.GetScopedApplicationsAsync();
		if (!setupDocuments && subjectIds.Length > 0)
			EnsureSameCount(subjectIds.Length, await AsyncExecuter.CountAsync(scopedApplications
				.Where(row => Enumerable.Contains(subjectIds, row.Id))));
		if (setupIds.Length > 0)
		{
			var tenantId = CurrentTenant.Id;
			var scopedCases = StudentOnboardingAppService.ApplyCaseScope((await cases.GetQueryableAsync()).Where(row =>
				row.TenantId == tenantId && row.AcademicYearId == request.AcademicYearId), await userScope.GetCurrentUserScopeAsync());
			EnsureSameCount(setupIds.Length, await AsyncExecuter.CountAsync(scopedCases.Where(row =>
				Enumerable.Contains(setupIds, row.Id) && scopedApplications.Any(application =>
					application.Id == row.ApplicationId && application.OnboardingCaseId == row.Id))));
		}
	}

	private static void EnsureSameCount(int expected, int visible)
	{
		if (expected != visible) throw new BusinessException("Students:Admissions:ReportAuthorityChanged");
	}
}
