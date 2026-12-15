using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Constants.Permissions;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Finance;

public class FinanceScopeAccessService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private static readonly Guid TestTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private readonly FinanceScopeAccessService _access;
	private readonly ICurrentTenant _tenant;
	private readonly ICurrentPrincipalAccessor _principal;
	private readonly IRepository<AcademicYear, Guid> _years;
	private readonly IRepository<IdentityUser, Guid> _users;
	private readonly IRepository<IdentityRole, Guid> _roles;

	public FinanceScopeAccessService_Tests()
	{
		_access = GetRequiredService<FinanceScopeAccessService>();
		_tenant = GetRequiredService<ICurrentTenant>();
		_principal = GetRequiredService<ICurrentPrincipalAccessor>();
		_years = GetRequiredService<IRepository<AcademicYear, Guid>>();
		_users = GetRequiredService<IRepository<IdentityUser, Guid>>();
		_roles = GetRequiredService<IRepository<IdentityRole, Guid>>();
	}

	[Fact]
	public async Task Database_administrator_can_configure_a_valid_year_before_its_first_student()
	{
		await RunAsync(true, async yearId =>
		{
			await _access.EnsureAcademicContextAccessibleAsync(yearId, null, null, null, null);
			(await _access.IsAcademicContextAccessibleAsync(yearId, null, null, null, null)).ShouldBeTrue();
			// The setup exception does not turn an unknown student into an accessible one.
			await Should.ThrowAsync<AbpAuthorizationException>(() => _access.EnsureStudentAccessibleAsync(Guid.NewGuid()));
		});
	}

	[Fact]
	public Task An_administrator_claim_without_database_membership_does_not_grant_setup_access() =>
		RunAsync(false, AssertYearDeniedAsync);

	[Fact]
	public Task Missing_and_foreign_tenant_years_remain_inaccessible() =>
		RunAsync(true, async _ =>
		{
			await AssertYearDeniedAsync(Guid.NewGuid());
			var foreignYear = Guid.NewGuid();
			using (_tenant.Change(Guid.NewGuid()))
			{
				await _years.InsertAsync(new AcademicYear(foreignYear, _tenant.Id, "Foreign QA year",
					new DateTime(2026, 4, 1), new DateTime(2027, 3, 31)), true);
			}
			await AssertYearDeniedAsync(foreignYear);
		});

	[Fact]
	public Task Class_context_still_requires_a_scoped_student() =>
		RunAsync(true, async yearId =>
		{
			var classId = Guid.NewGuid();
			(await _access.IsAcademicContextAccessibleAsync(yearId, null, null, classId, null)).ShouldBeFalse();
			await Should.ThrowAsync<AbpAuthorizationException>(() =>
				_access.EnsureAcademicContextAccessibleAsync(yearId, null, null, classId, null));
		});

	[Fact]
	public Task Missing_identity_remains_denied() =>
		RunAsync(true, async yearId =>
		{
			using (_principal.Change(new ClaimsPrincipal(new ClaimsIdentity())))
			{
				await Should.ThrowAsync<AbpAuthorizationException>(() =>
					_access.EnsureAcademicContextAccessibleAsync(yearId, null, null, null, null));
			}
		});

	[Fact]
	public Task Refund_history_uses_original_year_enrollment_after_promotion() =>
		RunAsync(true, async oldYearId =>
		{
			var oldBoard = await GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(
				await GetRequiredService<EducationBoardManager>().CreateAsync(oldYearId, EducationBoardType.CBSE), true);
			var oldMedium = await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(
				await GetRequiredService<EducationMediumManager>().CreateAsync(oldBoard.Id, "English"), true);
			var oldStage = await GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(
				await GetRequiredService<EducationMediumStageManager>().CreateAsync(oldMedium.Id, "Primary"), true);
			var oldStandard = await GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(
				await GetRequiredService<StandardManager>().CreateAsync(oldStage.Id, "Class 1", 6, null), true);
			var oldDivision = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
				await GetRequiredService<DivisionManager>().CreateAsync(oldStandard.Id, "A", 30), true);
			var nextYear = await _years.InsertAsync(new AcademicYear(Guid.NewGuid(), TestTenantId,
				"Next refund year", new DateTime(2027, 4, 1), new DateTime(2028, 3, 31)), true);
			var nextBoard = await GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(
				await GetRequiredService<EducationBoardManager>().CreateAsync(nextYear.Id, EducationBoardType.CBSE), true);
			var nextMedium = await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(
				await GetRequiredService<EducationMediumManager>().CreateAsync(nextBoard.Id, "English"), true);
			var nextStage = await GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(
				await GetRequiredService<EducationMediumStageManager>().CreateAsync(nextMedium.Id, "Primary"), true);
			var nextStandard = await GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(
				await GetRequiredService<StandardManager>().CreateAsync(nextStage.Id, "Class 2", 7, null), true);
			var nextDivision = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
				await GetRequiredService<DivisionManager>().CreateAsync(nextStandard.Id, "B", 30), true);
			var students = GetRequiredService<IRepository<Student, Guid>>();
			var promoted = await students.InsertAsync(new Student(Guid.NewGuid(), TestTenantId,
				"Promoted", null, "Student", oldYearId, oldBoard.Id, oldMedium.Id,
				oldStage.Id, oldStandard.Id, oldDivision.Id), true);
			await GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(
				StudentEnrollment.Create(Guid.NewGuid(), TestTenantId, promoted.Id,
					oldYearId, oldStandard.Id, oldDivision.Id), true);
			promoted.UpdateAcademicPlacement(nextYear.Id, nextBoard.Id, nextMedium.Id,
				nextStage.Id, nextStandard.Id, nextDivision.Id);
			await students.UpdateAsync(promoted, true);
			var userId = GetRequiredService<Volo.Abp.Users.ICurrentUser>().Id!.Value;
			await GetRequiredService<IPermissionManager>().SetAsync(
				ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View, "U", userId.ToString(), true);
			var ids = (await _access.GetRefundScopedStudentIdsQueryAsync(userId, oldYearId,
				ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View)).ToArray();
			ids.ShouldContain(promoted.Id);
		});

	[Fact]
	public Task Work_context_reports_database_admin_membership_without_exposing_students() =>
		RunAsync(true, async yearId =>
		{
			var context = await GetRequiredService<IFinanceWorkContextAppService>().GetAsync(yearId);
			context.AcademicYearId.ShouldBe(yearId);
			context.CanViewAllTenant.ShouldBeTrue();
			context.ScopeOptions.ShouldBeEmpty();
		});

	[Fact]
	public Task Work_context_resolves_capabilities_with_bounded_database_commands() =>
		RunAsync(true, async yearId =>
		{
			using var commands = new EfCommandCounter();
			var context = await GetRequiredService<IFinanceWorkContextAppService>().GetAsync(yearId);
			context.AcademicYearId.ShouldBe(yearId);
			context.RequestCapabilities.Count.ShouldBe(4);
			commands.Count.ShouldBeLessThan(80);
		});

	private sealed class EfCommandCounter : IObserver<DiagnosticListener>,
		IObserver<KeyValuePair<string, object?>>, IDisposable
	{
		private readonly AsyncLocal<bool> _active = new();
		private readonly IDisposable _allListeners;
		private IDisposable? _efListener;
		private int _count;

		public EfCommandCounter()
		{
			_allListeners = DiagnosticListener.AllListeners.Subscribe(this);
			_active.Value = true;
		}

		public int Count => Volatile.Read(ref _count);

		public void OnNext(DiagnosticListener listener)
		{
			if (listener.Name == "Microsoft.EntityFrameworkCore")
				_efListener = listener.Subscribe(this, pair =>
					pair == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted");
		}

		public void OnNext(KeyValuePair<string, object?> value)
		{
			if (_active.Value) Interlocked.Increment(ref _count);
		}

		public void OnError(Exception error) { }
		public void OnCompleted() { }

		public void Dispose()
		{
			_active.Value = false;
			_efListener?.Dispose();
			_allListeners.Dispose();
		}
	}

	[Fact]
	public Task Reviewer_must_never_decide_own_request_even_if_database_admin() =>
		RunAsync(true, async yearId =>
		{
			var actorId = GetRequiredService<Volo.Abp.Users.ICurrentUser>().Id!.Value;
			await Should.ThrowAsync<AbpAuthorizationException>(() =>
				GetRequiredService<FinanceReviewerAccessService>().EnsureReviewerCanDecideAsync(
					actorId, Guid.NewGuid(), yearId,
					ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View,
					ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Approve));
		});

	[Fact]
	public Task Inactive_database_admin_cannot_resolve_request_students() =>
		RunAsync(true, async yearId =>
		{
			var actorId = GetRequiredService<Volo.Abp.Users.ICurrentUser>().Id!.Value;
			var user = await _users.GetAsync(actorId);
			user.SetIsActive(false);
			await _users.UpdateAsync(user, true);
			await Should.ThrowAsync<AbpAuthorizationException>(() =>
				_access.GetRequestScopedStudentsQueryForUserAsync(actorId, yearId));
			await Should.ThrowAsync<AbpAuthorizationException>(() =>
				GetRequiredService<IFinanceWorkContextAppService>().GetAsync(yearId));
		});

	[Fact]
	public Task A_missing_maker_requires_an_administrator() =>
		RunAsync(false, async yearId =>
		{
			var reviewers = GetRequiredService<FinanceReviewerAccessService>();
			var view = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View;
			var decision = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Approve;
			await Should.ThrowAsync<AbpAuthorizationException>(() =>
				reviewers.EnsureReviewerCanDecideAsync(Guid.Empty, Guid.NewGuid(), yearId, view, decision));
		});

	[Fact]
	public async Task Finance_scope_uses_the_academic_grant_independently_of_class_teacher_assignment()
	{
		using (_tenant.Change(TestTenantId))
		{
			await WithUnitOfWorkAsync(async () =>
			{
				var userId = Guid.NewGuid();
				await _users.InsertAsync(new IdentityUser(userId, $"teacher-{userId:N}", $"{userId:N}@example.test", TestTenantId), true);
				var year = await _years.InsertAsync(new AcademicYear(Guid.NewGuid(), TestTenantId,
					$"Finance-{userId:N}"[..20], new DateTime(2026, 4, 1), new DateTime(2027, 3, 31)), true);
				var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(
					await GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE), true);
				var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(
					await GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English"), true);
				var stage = await GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(
					await GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Primary"), true);
				var standard = await GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(
					await GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Class 8", 12, null), true);
				var assigned = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
					await GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "A", 30), true);
				var other = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
					await GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "B", 30), true);
				var role = await _roles.InsertAsync(new IdentityRole(Guid.NewGuid(), $"teacher-{userId:N}", TestTenantId), true);
				var suffix = userId.ToString("N");
				var employee = await GetRequiredService<IRepository<Employee, Guid>>().InsertAsync(
					new Employee(Guid.NewGuid(), TestTenantId, userId, "TE" + suffix,
						new EmployeeBasicInfo(ProfilePictureBlobName: null, LastName: "Teacher", FirstName: "Finance", MiddleName: null,
							ShortName: null, EmployeeStatusType: EmployeeStatusType.Active, DateOfBirth: null, FamilyCast: null,
							CastType: null, GenderType: null, Religion: null, MaritalStatus: null, BloodGroup: null,
							MobileNo: null, SecondaryMobileNo: null, Email: suffix + "@example.test",
							PanNo: suffix[..10].ToUpperInvariant(), AdharNo: suffix[10..22], Address1: null, Address2: null,
							Address3: null, Department: null, Designation: "Teacher", DateOfJoining: null,
							EmployeeGroup: EmployeeGroupType.Teaching, Qualification: null, RoleId: role.Id,
							IdentificationMark1: null, City: null, State: null, Country: null, PinCode: null, ShiftId: null), null, null), true);
				await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
					new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: userId,
						academicYearId: year.Id, educationBoardId: board.Id, educationMediumId: medium.Id,
						educationMediumStageId: stage.Id, standardId: standard.Id, divisionId: other.Id,
						description: "Finance access to division B"), true);
				await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
					new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: userId,
						academicYearId: year.Id, educationBoardId: board.Id, educationMediumId: medium.Id,
						educationMediumStageId: stage.Id, standardId: standard.Id, divisionId: assigned.Id,
						description: "Derived from Academic Access."), true);
				await GetRequiredService<IRepository<ClassTeacher, Guid>>().InsertAsync(
					new ClassTeacher(Guid.NewGuid(), TestTenantId, standard.Id, assigned.Id, employee.Id,
						medium.Id, year.Id, board.Id, medium.Id, stage.Id), true);
				var students = GetRequiredService<IRepository<Student, Guid>>();
				await students.InsertAsync(new Student(Guid.NewGuid(), TestTenantId,
					"Denied", null, "Student", year.Id, board.Id, medium.Id, stage.Id, standard.Id, assigned.Id), true);
				var allowed = await students.InsertAsync(new Student(Guid.NewGuid(), TestTenantId,
					"Allowed", null, "Student", year.Id, board.Id, medium.Id, stage.Id, standard.Id, other.Id), true);

				var result = (await _access.GetRequestScopedStudentsQueryForUserAsync(userId, year.Id))
					.Select(student => student.Id).ToArray();
				result.ShouldBe(new[] { allowed.Id });
				using (_principal.Change(new ClaimsPrincipal(new ClaimsIdentity([
					new Claim(AbpClaimTypes.UserId, userId.ToString()),
					new Claim(AbpClaimTypes.TenantId, TestTenantId.ToString())], "Test"))))
				{
					(await _access.GetScopedStudentIdsQueryAsync()).ToArray().ShouldBe(new[] { allowed.Id });
					var context = await GetRequiredService<IFinanceWorkContextAppService>().GetAsync(year.Id);
					context.ScopeOptions.Select(option => option.DivisionId).ShouldBe(new[] { other.Id });
				}
			});
		}
	}

	private async Task AssertYearDeniedAsync(Guid yearId)
	{
		(await _access.IsAcademicContextAccessibleAsync(yearId, null, null, null, null)).ShouldBeFalse();
		await Should.ThrowAsync<AbpAuthorizationException>(() =>
			_access.EnsureAcademicContextAccessibleAsync(yearId, null, null, null, null));
	}

	private async Task RunAsync(bool databaseAdministrator, Func<Guid, Task> assertions)
	{
		using (_tenant.Change(TestTenantId))
		{
			var userId = Guid.NewGuid();
			using (_principal.Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, userId.ToString()),
				new Claim(AbpClaimTypes.UserName, $"finance-qa-{userId:N}"),
				new Claim(AbpClaimTypes.Role, "admin"),
				new Claim(AbpClaimTypes.TenantId, TestTenantId.ToString())
			], "Test"))))
			{
				await WithUnitOfWorkAsync(async () =>
				{
					var user = new IdentityUser(userId, $"finance-qa-{userId:N}", $"{userId:N}@example.test", TestTenantId);
					if (databaseAdministrator)
					{
						var role = (await _roles.GetListAsync(item => item.Name == "admin")).FirstOrDefault();
						if (role is null)
							role = await _roles.InsertAsync(new IdentityRole(Guid.NewGuid(), "admin", TestTenantId), true);
						user.AddRole(role.Id);
					}
					await _users.InsertAsync(user, true);
					var year = await _years.InsertAsync(new AcademicYear(Guid.NewGuid(), TestTenantId, $"QA-{userId:N}"[..20],
						new DateTime(2026, 4, 1), new DateTime(2027, 3, 31)), true);
					await assertions(year.Id);
				});
			}
		}
	}
}
