using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassManagement.Dashboard;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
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

	[Fact]
	public Task Dashboard_counts_placed_students_and_referenced_teachers_for_the_selected_medium() => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = Tenant.Change(TenantId);
		using var administrator = AsAdmin();
		await SeedAllocationAsync();
		var standard = await GetRequiredService<IRepository<Standard, Guid>>().GetAsync(StandardId);
		var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
		var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
		var students = GetRequiredService<IRepository<Student, Guid>>();
		await students.InsertManyAsync([
			new Student(Guid.NewGuid(), TenantId, "Placed", null, "Student", board.AcademicYearId, board.Id,
				medium.Id, standard.EducationMediumStageId, StandardId, DivisionId),
			new Student(Guid.NewGuid(), TenantId, "Unplaced", null, "Student", board.AcademicYearId, board.Id,
				medium.Id, standard.EducationMediumStageId, StandardId)
		], autoSave: true);
		var allocation = new TeacherSubjectAllocation(Guid.NewGuid(), StandardId, DivisionId, SubjectId);
		allocation.Teachers.Add(new AllocatedTeacher(allocation.Id, OldTeacher));
		await GetRequiredService<IRepository<TeacherSubjectAllocation, Guid>>().InsertAsync(allocation, autoSave: true);

		var dashboard = GetRequiredService<IClassManagementDashboardAppService>();
		var selected = await dashboard.GetDashboardAsync(AcademicMediumId);
		selected.Metrics.Single(metric => metric.Id == "students").Value.ShouldBe("1");
		selected.Metrics.Single(metric => metric.Id == "teachers").Value.ShouldBe("1");
		selected.Metrics.Single(metric => metric.Id == "missing-subject-teachers").Value.ShouldBe("0");
		selected.ClassRisks.Single(risk => risk.Id == DivisionId.ToString()).Students.ShouldBe(1);
		selected.TeacherWorkload.Single(workload => workload.Id == OldTeacher.ToString()).TeacherName.ShouldBe("Old Teacher");

		var unrelated = await dashboard.GetDashboardAsync(Guid.NewGuid());
		unrelated.Metrics.Single(metric => metric.Id == "students").Value.ShouldBe("0");
		unrelated.Metrics.Single(metric => metric.Id == "teachers").Value.ShouldBe("0");
		unrelated.ClassRisks.ShouldBeEmpty();
	});
}
