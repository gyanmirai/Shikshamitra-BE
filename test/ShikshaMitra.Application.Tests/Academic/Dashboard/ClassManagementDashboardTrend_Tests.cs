using System;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassManagement.Dashboard;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Syllabus;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.Dashboard;

public class ClassManagementDashboardTrend_Tests : SubjectTeacherReassignmentTestBase
{
	[Fact]
	public Task Dashboard_Should_Report_Recorded_Progress_Without_Invented_History() => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = Tenant.Change(TenantId);
		using var administrator = AsAdmin();
		await SeedAllocationAsync();
		var dashboard = GetRequiredService<IClassManagementDashboardAppService>();
		var empty = (await dashboard.GetDashboardAsync(AcademicMediumId)).ProgressTrend;
		empty.Labels.ShouldBeEmpty();
		empty.Actual.ShouldBeEmpty();
		empty.Planned.ShouldBeEmpty();

		await GetRequiredService<IRepository<ChapterProgress, Guid>>().InsertAsync(
			new ChapterProgress(ChapterId, DivisionId) { Progress = 37 }, autoSave: true);
		var recorded = (await dashboard.GetDashboardAsync(AcademicMediumId)).ProgressTrend;
		recorded.Labels.ShouldBe(new[] { "Now" });
		recorded.Actual.ShouldBe(new[] { 37 });
		recorded.Planned.ShouldBeEmpty();
	});
}
