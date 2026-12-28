using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentDiary;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Diary_text_only_remark_posts_but_unstructured_draft_is_rejected() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await RecordContactFixtureAsync();
		await GrantDiarySchoolwideActorAsync();
		var diary = GetRequiredService<IStudentDiaryRemarkAppService>();
		var legacy = await diary.CreateAsync(fixture.Student.Id, new() { Text = "Please bring the workbook" });
		legacy.Status.ShouldBe("Legacy"); legacy.IsSent.ShouldBeTrue(); legacy.CategoryId.ShouldBeNull();
		(await Should.ThrowAsync<BusinessException>(() => diary.CreateAsync(fixture.Student.Id,
			new() { Text = "An incomplete draft", SaveAsDraft = true }))).Code.ShouldBe("StudentDiary:StructuredFieldsRequired");
		(await diary.GetStaffRemarksAsync(new() { StudentId = fixture.Student.Id })).Items.Single().Id.ShouldBe(legacy.Id);
	});

	[Fact]
	public Task Diary_moved_student_history_excludes_unassigned_subject_before_paging() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await RecordContactFixtureAsync();
		await GrantDiarySchoolwideActorAsync();
		var student = fixture.Student;
		var actor = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(actor, $"diary-teacher-{actor:N}");
		var visibleId = Guid.NewGuid(); var hiddenId = Guid.NewGuid();
		await WithUnitOfWorkAsync(async () =>
		{
			var role = await GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(new IdentityRole(Guid.NewGuid(), "Diary Teacher Test", TestTenantId), true);
			var employee = EmployeeFactory.CreateForUser(TestTenantId, actor, role.Id, $"DIARY{actor:N}"[..16],
				"Diary", "Teacher", null, "Diary", EmployeeStatusType.Active, new DateOnly(1990, 1, 1),
				null, null, null, null, null, null, null, null, "diary-teacher@test.local", "TESTX1234Z", "999999990001",
				null, null, null, "Academics", "Teacher", new DateOnly(2025, 1, 1), null, null, null, null, null, null, null, null);
			await GetRequiredService<IRepository<Employee, Guid>>().InsertAsync(employee, true);
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: actor), true);
			var divisions = GetRequiredService<IRepository<Division, Guid>>();
			var oldDivision = await divisions.InsertAsync(new Division(Guid.NewGuid(), TestTenantId, "Diary Old", student.StandardId!.Value, 30, ""), true);
			var newDivision = await divisions.InsertAsync(new Division(Guid.NewGuid(), TestTenantId, "Diary New", student.StandardId.Value, 30, ""), true);
			var subjects = GetRequiredService<IRepository<Subject, Guid>>();
			var oldSubject = await subjects.InsertAsync(new Subject(Guid.NewGuid(), TestTenantId, "Diary Old Subject", "#008967", student.AcademicMediumId), true);
			var newSubject = await subjects.InsertAsync(new Subject(Guid.NewGuid(), TestTenantId, "Diary New Subject", "#008967", student.AcademicMediumId), true);
			var allocations = GetRequiredService<IRepository<TeacherSubjectAllocation, Guid>>();
			var oldAllocation = new TeacherSubjectAllocation(Guid.NewGuid(), student.StandardId.Value, oldDivision.Id, oldSubject.Id);
			oldAllocation.Teachers.Add(new AllocatedTeacher(oldAllocation.Id, employee.Id));
			await allocations.InsertAsync(oldAllocation, true);
			var newAllocation = new TeacherSubjectAllocation(Guid.NewGuid(), student.StandardId.Value, newDivision.Id, newSubject.Id);
			newAllocation.Teachers.Add(new AllocatedTeacher(newAllocation.Id, employee.Id));
			await allocations.InsertAsync(newAllocation, true);
			var current = await _studentRepository.GetAsync(student.Id);
			current.UpdateAcademicPlacementAndRoll(student.AcademicYearId!.Value, student.AcademicBoardId!.Value, student.AcademicMediumId,
				student.AcademicMediumStageId!.Value, student.StandardId.Value, newDivision.Id, 1, false);
			await _studentRepository.UpdateAsync(current, true);
			var remarks = GetRequiredService<IRepository<StudentDiaryRemark, Guid>>();
			await remarks.InsertAsync(new StudentDiaryRemark(visibleId, TestTenantId, student.Id, student.AcademicYearId.Value,
				student.StandardId.Value, newDivision.Id, newSubject.Id, "Current assigned subject"), true);
			await remarks.InsertAsync(new StudentDiaryRemark(hiddenId, TestTenantId, student.Id, student.AcademicYearId.Value,
				student.StandardId.Value, oldDivision.Id, oldSubject.Id, "Former subject assignment"), true);
		});
		var diary = GetRequiredService<IStudentDiaryRemarkAppService>();
		(await diary.GetStaffRemarksAsync(new() { StudentId = student.Id })).TotalCount.ShouldBe(2);
		using var teacher = _principalAccessor.Change(ProfilePrincipal(actor));
		var page = await diary.GetStaffRemarksAsync(new() { StudentId = student.Id, MaxResultCount = 1 });
		page.TotalCount.ShouldBe(1); page.Items.Single().Id.ShouldBe(visibleId);
	});
	private Task GrantDiarySchoolwideActorAsync() => WithUnitOfWorkAsync(async () =>
	{
		const string roleName = "School Admin";
		var roles = GetRequiredService<IdentityRoleManager>();
		if (!await roles.RoleExistsAsync(roleName))
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), roleName, TestTenantId))).Succeeded.ShouldBeTrue();
		var users = GetRequiredService<IdentityUserManager>();
		var user = (await users.FindByIdAsync(TestUserId.ToString()))!;
		if (!await users.IsInRoleAsync(user, roleName))
			(await users.AddToRoleAsync(user, roleName)).Succeeded.ShouldBeTrue();
	});}
