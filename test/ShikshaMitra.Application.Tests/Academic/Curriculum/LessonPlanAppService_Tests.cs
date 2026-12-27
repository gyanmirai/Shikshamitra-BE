using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Users;
using Xunit;
using ClassTeacherAssignment = ShikshaMitra.Academic.ClassTeacher.ClassTeacher;

namespace ShikshaMitra.Academic.Curriculum;

public class LessonPlanAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private static readonly Guid TestTenantId = Guid.Parse("33333333-3333-3333-3333-333333333333");
	private static readonly Guid ManagerUserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private static readonly Guid ManagerEmployeeId = Guid.Parse("11111111-1111-1111-1111-222222222222");
	private static readonly Guid TeacherUserId = Guid.Parse("22222222-2222-2222-2222-111111111111");
	private static readonly Guid TeacherEmployeeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
	private static readonly Guid AdminUserId = Guid.Parse("2e701e62-0953-4dd3-910b-dc6cc93ccb0d");

	private readonly ILessonPlanAppService _lessonPlanAppService;
	private readonly IRepository<LessonPlan, Guid> _lessonPlanRepository;
	private readonly IRepository<Employee, Guid> _employeeRepository;
	private readonly IIdentityUserRepository _identityUserRepository;
	private readonly IRepository<IdentityRole, Guid> _identityRoleRepository;
	private readonly ICurrentTenant _currentTenant;
	private readonly ICurrentPrincipalAccessor _currentPrincipalAccessor;

	public LessonPlanAppService_Tests()
	{
		_lessonPlanAppService = GetRequiredService<ILessonPlanAppService>();
		_lessonPlanRepository = GetRequiredService<IRepository<LessonPlan, Guid>>();
		_employeeRepository = GetRequiredService<IRepository<Employee, Guid>>();
		_identityUserRepository = GetRequiredService<IIdentityUserRepository>();
		_identityRoleRepository = GetRequiredService<IRepository<IdentityRole, Guid>>();
		_currentTenant = GetRequiredService<ICurrentTenant>();
		_currentPrincipalAccessor = GetRequiredService<ICurrentPrincipalAccessor>();
	}

	[Fact]
	public async Task GetListAsync_Should_Return_Submitted_Reportee_Plan_For_Reporting_Manager()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var managerUserId = Guid.NewGuid();
				var teacherUserId = Guid.NewGuid();
				var manager = await CreateEmployeeAsync(managerUserId, "Review Manager");
				var teacher = await CreateEmployeeAsync(teacherUserId, "Hindi Teacher");
				teacher.AssignReportingManager(manager.Id);
				await _employeeRepository.UpdateAsync(teacher, autoSave: true);

				var reporteePlan = await CreateSubmittedLessonPlanAsync(teacher.Id, "Hindi lesson pending review");

				using (_currentPrincipalAccessor.Change(BuildPrincipal(managerUserId, "teacher")))
				{
					var result = await _lessonPlanAppService.GetListAsync(new GetLessonPlansInput
					{
						MaxResultCount = 100
					});

					result.Items.ShouldContain(item =>
						item.Id == reporteePlan.Id && item.Status == LessonPlanStatus.Submitted);
				}
			}
		});
	}

	[Fact]
	public async Task ClassTeacher_Should_Only_See_Other_Teachers_Plans_For_The_Assigned_Division()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var userId = Guid.NewGuid();
				var classTeacher = await CreateEmployeeAsync(userId, "Class teacher");
				var teacher = await CreateEmployeeAsync(Guid.NewGuid(), "Subject teacher");
				var visible = await CreateSubmittedLessonPlanAsync(teacher.Id, "Assigned division");
				var hidden = await CreateSubmittedLessonPlanAsync(teacher.Id, "Another division", visible.StandardId);
				var assignments = GetRequiredService<IRepository<ClassTeacherAssignment, Guid>>();
				await assignments.InsertAsync(new ClassTeacherAssignment(Guid.NewGuid(), TestTenantId, visible.StandardId,
					visible.DivisionId, classTeacher.Id, Guid.NewGuid(), visible.AcademicYearId), autoSave: true);

				using (_currentPrincipalAccessor.Change(BuildPrincipal(userId, "teacher")))
				{
					var result = await _lessonPlanAppService.GetListAsync(new GetLessonPlansInput { MaxResultCount = 100 });
					result.Items.ShouldContain(plan => plan.Id == visible.Id);
					result.Items.ShouldNotContain(plan => plan.Id == hidden.Id);
					(await _lessonPlanAppService.GetAsync(visible.Id)).Id.ShouldBe(visible.Id);
					await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _lessonPlanAppService.GetAsync(hidden.Id));
				}
			}
		});
	}

	[Fact]
	public async Task GetListAsync_Should_Return_Reportee_LessonPlans_For_Admin()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var reporteePlan = await CreateSubmittedLessonPlanAsync(TeacherEmployeeId, "Photosynthesis Basics");

				var result = await _lessonPlanAppService.GetListAsync(new GetLessonPlansInput
				{
					MaxResultCount = 100
				});

				result.TotalCount.ShouldBeGreaterThanOrEqualTo(1);
				result.Items.ShouldContain(item => item.Id == reporteePlan.Id);
			}
		});
	}

	[Fact]
	public async Task ApproveAsync_Should_Approve_Submitted_LessonPlan()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var plan = await CreateSubmittedLessonPlanAsync(TeacherEmployeeId, "Gravity and Motion");

				var approved = await _lessonPlanAppService.ApproveAsync(plan.Id, new ReviewRemarksDto
				{
					Comment = "Well planned lesson."
				});

				approved.Status.ShouldBe(LessonPlanStatus.Approved);
				approved.ReviewRemarks.ShouldBe("Well planned lesson.");

				var persisted = await _lessonPlanRepository.GetAsync(plan.Id);
				persisted.Status.ShouldBe(LessonPlanStatus.Approved);
			}
		});
	}

	[Fact]
	public async Task RequestChangesAsync_Should_Set_NeedsChanges()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var plan = await CreateSubmittedLessonPlanAsync(TeacherEmployeeId, "Cell Division");

				var result = await _lessonPlanAppService.RequestChangesAsync(plan.Id, new ReviewRemarksDto
				{
					Comment = "Please add teaching aids details."
				});

				result.Status.ShouldBe(LessonPlanStatus.NeedsChanges);
				result.ReviewRemarks.ShouldBe("Please add teaching aids details.");
			}
		});
	}

	[Fact]
	public async Task RequestChangesAsync_Should_Return_Admin_Identity_When_Reviewer_Has_No_Employee_Record()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var adminUser = new IdentityUser(
					AdminUserId,
					"academic-admin",
					"academic-admin@example.test",
					TestTenantId)
				{
					Name = "Academic",
					Surname = "Admin"
				};
				await _identityUserRepository.InsertAsync(adminUser, autoSave: true);

				var plan = await CreateSubmittedLessonPlanAsync(TeacherEmployeeId, "Cell Division");
				var result = await _lessonPlanAppService.RequestChangesAsync(plan.Id, new ReviewRemarksDto
				{
					Comment = "Please add teaching aids details."
				});

				result.ReviewedBy.ShouldBe(AdminUserId);
				result.ReviewedByName.ShouldBe("Academic Admin");
				(await _employeeRepository.AnyAsync(employee => employee.UserId == AdminUserId)).ShouldBeFalse();
			}
		});
	}

	[Fact]
	public async Task Admin_Reviewer_Should_Not_Revise_Or_Submit_A_Teacher_Lesson_Plan()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var plan = await CreateSubmittedLessonPlanAsync(TeacherEmployeeId, "Teacher-owned topic");
				plan.RequestChanges(AdminUserId, "Please revise the learning activity.");
				await _lessonPlanRepository.UpdateAsync(plan, autoSave: true);

				var update = new UpdateLessonPlanDto
				{
					ChapterId = plan.ChapterId,
					Topic = "Admin-authored replacement",
					PlannedCompletionPercentage = plan.PlannedCompletionPercentage
				};

				var updateError = await Should.ThrowAsync<AbpAuthorizationException>(
					() => _lessonPlanAppService.UpdateAsync(plan.Id, update));
				updateError.Message.ShouldContain("Only the assigned teacher");

				var submitError = await Should.ThrowAsync<AbpAuthorizationException>(
					() => _lessonPlanAppService.SubmitAsync(plan.Id));
				submitError.Message.ShouldContain("Only the assigned teacher");

				var persisted = await _lessonPlanRepository.GetAsync(plan.Id);
				persisted.Topic.ShouldBe("Teacher-owned topic");
				persisted.Status.ShouldBe(LessonPlanStatus.NeedsChanges);
			}
		});
	}

	[Fact]
	public async Task GetTimelineAsync_Should_Return_A_Plan_For_The_Requested_Offset_Date()
	{
		var requestedDate = new DateTimeOffset(
			2026,
			8,
			29,
			0,
			0,
			0,
			TimeSpan.FromHours(5.5));

		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var plan = new LessonPlan(
					Guid.NewGuid(),
					TestTenantId,
					academicYearId: Guid.NewGuid(),
					teacherId: TeacherEmployeeId,
					standardId: Guid.NewGuid(),
					divisionId: Guid.NewGuid(),
					subjectId: Guid.NewGuid(),
					chapterId: Guid.NewGuid(),
					plannedDate: requestedDate.UtcDateTime,
					topic: "Offset-safe timeline plan",
					plannedCompletionPercentage: 100);
				await _lessonPlanRepository.InsertAsync(plan, autoSave: true);

				var result = await _lessonPlanAppService.GetTimelineAsync(
					requestedDate,
					TeacherEmployeeId);

				result.Slots.ShouldContain(slot => slot.LessonPlan != null && slot.LessonPlan.Id == plan.Id);
			}
		});
	}

	[Fact]
	public async Task CreateHomeworkFromLessonPlanAsync_Should_Create_Homework_From_Approved_LessonPlan()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (_currentTenant.Change(TestTenantId))
			{
				var stageId = await EmployeeOrganizationTestHelper.EnsureOrganizationExistsAsync(ServiceProvider);
				var standard = await GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(
					new Standard(Guid.NewGuid(), TestTenantId, "Homework class", 1, stageId, null), autoSave: true);
				var plan = await CreateSubmittedLessonPlanAsync(TeacherEmployeeId, "Algebra Foundations", standard.Id);
				await _lessonPlanAppService.ApproveAsync(plan.Id, new ReviewRemarksDto { Comment = "Approved" });

				var stageRepository = GetRequiredService<IRepository<EducationMediumStage, Guid>>();
				var stage = await stageRepository.GetAsync(stageId);
				var academicMediumId = stage.EducationMediumId;

				var homeworkTypeRepository = GetRequiredService<IRepository<HomeworkType, Guid>>();
				var homeworkType = await homeworkTypeRepository.InsertAsync(
					new HomeworkType(Guid.NewGuid(), "Daily Homework", academicMediumId, TestTenantId, "Standard daily homework"),
					autoSave: true);

				var response = await _lessonPlanAppService.CreateHomeworkFromLessonPlanAsync(plan.Id, new CreateHomeworkFromLessonPlanDto
				{
					AcademicMediumId = academicMediumId,
					HomeworkTypeId = homeworkType.Id,
					Title = "Algebra Homework 1",
					Description = "Solve practice problems",
					PublishAt = DateTime.UtcNow,
					DueAt = DateTime.UtcNow.AddDays(2)
				});

				response.ShouldNotBeNull();
				response.Data.ShouldNotBeNull();
				response.Data.Title.ShouldBe("Algebra Homework 1");
			}
		});
	}

	private async Task<LessonPlan> CreateSubmittedLessonPlanAsync(Guid teacherId, string topic, Guid? standardId = null)
	{
		var plan = new LessonPlan(
			Guid.NewGuid(),
			TestTenantId,
			academicYearId: Guid.NewGuid(),
			teacherId: teacherId,
			standardId: standardId ?? Guid.NewGuid(),
			divisionId: Guid.NewGuid(),
			subjectId: Guid.NewGuid(),
			chapterId: Guid.NewGuid(),
			plannedDate: DateTime.Today,
			topic: topic,
			plannedCompletionPercentage: 100);
		plan.Submit();

		return await _lessonPlanRepository.InsertAsync(plan, autoSave: true);
	}

	private async Task<Employee> CreateEmployeeAsync(Guid userId, string firstName)
	{
		var suffix = Guid.NewGuid().ToString("N");
		var role = await _identityRoleRepository.InsertAsync(
			new IdentityRole(Guid.NewGuid(), $"lesson-review-{suffix[..8]}", TestTenantId),
			autoSave: true);
		await _identityUserRepository.InsertAsync(
			new IdentityUser(
				userId,
				$"lesson-review-{suffix[..8]}",
				$"{suffix[..12]}@test.local",
				TestTenantId),
			autoSave: true);

		return await _employeeRepository.InsertAsync(
			new Employee(
				Guid.NewGuid(),
				TestTenantId,
				userId,
				$"LESSON{suffix[..8]}",
				new EmployeeBasicInfo(
					ProfilePictureBlobName: null,
					LastName: "Test",
					FirstName: firstName,
					MiddleName: null,
					ShortName: firstName,
					EmployeeStatusType: EmployeeStatusType.Active,
					DateOfBirth: new DateOnly(1990, 1, 1),
					FamilyCast: null,
					CastType: null,
					GenderType: null,
					Religion: null,
					MaritalStatus: null,
					BloodGroup: null,
					MobileNo: null,
					SecondaryMobileNo: null,
					Email: $"{suffix[..12]}@test.local",
					PanNo: $"ABCDE{suffix[..4].ToUpperInvariant()}F",
					AdharNo: $"1{Math.Abs((long)suffix.GetHashCode()):D11}"[..12],
					Address1: null,
					Address2: null,
					Address3: null,
					Department: "Academics",
					Designation: "Teacher",
					DateOfJoining: new DateOnly(2025, 1, 1),
					EmployeeGroup: null,
					Qualification: null,
					RoleId: role.Id,
					IdentificationMark1: null,
					City: null,
					State: null,
					Country: null,
					PinCode: null,
					ShiftId: null),
				new BankDetails(null, null, null, null, null),
				null),
			autoSave: true);
	}

	private static ClaimsPrincipal BuildPrincipal(Guid userId, string roleName) =>
		new(new ClaimsIdentity(
		[
			new Claim(AbpClaimTypes.UserId, userId.ToString()),
			new Claim(AbpClaimTypes.UserName, $"user-{userId:N}"),
			new Claim(AbpClaimTypes.Role, roleName)
		],
		"Test"));
}
