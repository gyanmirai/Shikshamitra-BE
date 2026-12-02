using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.FeeCollectionTests;
using ShikshaMitra.Finance.FeeRefundTests;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Concessions.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.ConcessionRequests;

public abstract class ConcessionRequestApiTestsBase : ShikshaMitraApiTestBase
{
	protected const string BaseUrl = "/api/concession-request";
	protected const string ConcessionRequestsBaseUrl = "/api/concession-requests";

	protected ConcessionRequestApiTestsBase(ShikshaMitraApiTestFactory factory) : base(factory)
	{
		ConcessionRequestTestHelper.DefaultAcademicYearId = factory.SeededAcademicYearId;
		ConcessionRequestTestHelper.DefaultMediumId = factory.SeededMediumId;
		ConcessionRequestTestHelper.DefaultStandardId = factory.SeededStandardId;
		ConcessionRequestTestHelper.DefaultDivisionId = factory.SeededDivisionId;
	}

	protected async Task<Guid> CreatePendingRequestWithFeeHeadAsync()
	{
		var (input, headIds) = await SeedFixedPolicyRequestAsync(Guid.Parse(TestAuthHandler.TestTenantId));
		input.FeeHeadConcessions = [new FeeHeadConcessionDto { FeeHeadId = headIds[0] }];
		var year = Factory.SeededAcademicYearId;
		using var preview = await Client.PostAsJsonAsync($"{BaseUrl}/preview?academicYearId={year}",
			new ConcessionRequestPreviewInputDto
			{
				StudentId = input.StudentId,
				StudentFeeStructureId = input.StudentFeeStructureId,
				ConcessionTypeId = input.ConcessionTypeId,
				ConcessionPolicyId = input.ConcessionPolicyId,
				ConcessionPolicyVersionId = input.ConcessionPolicyVersionId,
				FeeHeadConcessions = input.FeeHeadConcessions,
			}, JsonOptions);
		preview.IsSuccessStatusCode.ShouldBeTrue(await preview.Content.ReadAsStringAsync());
		input.PreviewFingerprint = (await preview.Content.ReadFromJsonAsync<ConcessionRequestPreviewDto>(JsonOptions))!.PreviewFingerprint;
		input.IdempotencyKey = Guid.NewGuid().ToString("N");
		using var created = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={year}", input, JsonOptions);
		created.IsSuccessStatusCode.ShouldBeTrue(await created.Content.ReadAsStringAsync());
		var detail = (await created.Content.ReadFromJsonAsync<ApiDataResponseDto<ConcessionRequestDetailDto>>(JsonOptions))!.Data!;
		detail.Status.ShouldBe(ConcessionRequestStatus.Pending);
		return detail.ConcessionRequestId;
	}

	protected async Task<(CreateConcessionDraftDto Input, List<Guid> HeadIds)> SeedFixedPolicyRequestAsync(Guid tenantId)
	{
		FeeRefundTestHelper.DefaultAcademicYearId = Factory.SeededAcademicYearId;
		FeeRefundTestHelper.DefaultBoardId = Factory.SeededBoardId;
		FeeRefundTestHelper.DefaultMediumId = Factory.SeededMediumId;
		FeeRefundTestHelper.DefaultMediumStageId = Factory.SeededMediumStageId;
		FeeRefundTestHelper.DefaultStandardId = Factory.SeededStandardId;
		FeeRefundTestHelper.DefaultDivisionId = Factory.SeededDivisionId;
		FeeCollectionTestHelper.DefaultAcademicYearId = Factory.SeededAcademicYearId;
		FeeCollectionTestHelper.DefaultMediumId = Factory.SeededMediumId;
		FeeCollectionTestHelper.DefaultStandardId = Factory.SeededStandardId;
		FeeCollectionTestHelper.DefaultDivisionId = Factory.SeededDivisionId;

		var (studentId, originalDueId) = await FeeRefundTestHelper.SeedStudentWithPaidDueFeeAsync(Client, Factory.Services);
		var typeId = await ConcessionRequestTestHelper.CreateConcessionTypeAsync(Client);
		Guid assignmentId;
		Guid policyId;
		Guid versionId;
		var headIds = new List<Guid>();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var dues = services.GetRequiredService<IDueFeeRepository>();
			var original = await dues.GetAsync(originalDueId);
			assignmentId = original.StudentFeeStructureId!.Value;
			// The refund helper intentionally seeds only an assignment header. Context
			// also resolves its structure, so provide that real prerequisite here.
			var assignment = await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetAsync(assignmentId);
			var metadata = new FeeStructureMetadata(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
				Factory.SeededBoardId, Factory.SeededMediumId, null, $"Benefit structure {Guid.NewGuid():N}");
			await services.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>().InsertAsync(metadata);
			await services.GetRequiredService<IRepository<FeeStructure, Guid>>().InsertAsync(new FeeStructure(
				assignment.FeeStructureStandardId, tenantId, metadata.Id, Factory.SeededStandardId, metadata.Name!));
			var heads = services.GetRequiredService<IRepository<FeeHead, Guid>>();
			var originalHead = await heads.GetAsync(original.FeeHeadId);
			var policy = new ConcessionPolicy(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
				new ConcessionPolicyUpdateModel($"Fixed update {Guid.NewGuid():N}", $"FU{Guid.NewGuid():N}"[..20], null,
					ConcessionPolicyStatus.Active, false, ConcessionValueSource.PolicyFixed,
					ConcessionCalculationMethod.FixedAmount, null, 1000m, null, null,
					ConcessionApplyOn.AllFees, RoundingMethodType.RoundUp, AutoCreateRefund: false));
			await services.GetRequiredService<IRepository<ConcessionPolicy, Guid>>().InsertAsync(policy);
			var version = new FinancePolicyVersion(Guid.NewGuid(), tenantId, "concession", policy.Id,
				policy.AcademicYearId, policy.Version, policy.PolicyName, "Active", JsonSerializer.Serialize(policy.ToSnapshot()), "created");
			await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertAsync(version);
			policyId = policy.Id;
			versionId = version.Id;
			foreach (var amount in new[] { 58166m, 717m })
			{
				var head = new FeeHead(Guid.NewGuid(), tenantId, policy.AcademicYearId, originalHead.FeeCategoryId,
					$"Update head {amount}", originalHead.Module, true, null, originalHead.IncomeCategoryId);
				await heads.InsertAsync(head);
				headIds.Add(head.Id);
				var due = new DueFee(Guid.NewGuid(), tenantId, studentId, head.Id, MonthEnum.January,
					2026, false, amount, DateTime.UtcNow);
				due.BindAssignment(assignmentId);
				due.ApplyPayment(amount == 717m ? amount : 1000m);
				await dues.InsertAsync(due);
			}
			await uow.CompleteAsync();
		}
		var input = new CreateConcessionDraftDto
		{
			StudentId = studentId, StudentFeeStructureId = assignmentId, ConcessionTypeId = typeId,
			ConcessionPolicyId = policyId, ConcessionPolicyVersionId = versionId,
		};
		return (input, headIds);
	}

	protected async Task<HttpClient> CreateScopedCheckerClientAsync(bool managesRequester = false)
	{
		var checkerId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenant = services.GetRequiredService<ICurrentTenant>();
		var uowManager = services.GetRequiredService<IUnitOfWorkManager>();
		var assignments = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		using (tenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var userName = $"concession-checker-{checkerId:N}";
			var role = new IdentityRole(Guid.NewGuid(), userName, tenantId);
			role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await services.GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(role, autoSave: true);
			var user = new IdentityUser(checkerId, userName,
				$"{userName}@example.test", tenantId);
			user.AddRole(role.Id);
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>()
				.InsertAsync(user, autoSave: true);
			await assignments.InsertAsync(new UserScopeAssignment(
				Guid.NewGuid(), tenantId, checkerId,
				academicYearId: Factory.SeededAcademicYearId,
				description: "Concession API checker scope"), autoSave: false);
			if (managesRequester)
			{
				var employees = services.GetRequiredService<IEmployeeRepository>();
				var manager = services.GetRequiredService<EmployeeManager>();
				async Task<Employee> AddEmployeeAsync(Guid id)
				{
					var key = Guid.NewGuid().ToString("N");
					var employee = await manager.CreateEmployeeAsync(id, role.Id,
						"Concession", "Staff", null, "Finance Staff", EmployeeStatusType.Active, null,
						panNo: key[..10].ToUpperInvariant(), adharNo: key[10..22],
						employeeGroup: EmployeeGroupType.NonTeaching);
					return await employees.InsertAsync(employee, autoSave: true);
				}
				var checker = await AddEmployeeAsync(checkerId);
				var requesterId = Guid.Parse(TestAuthHandler.TestUserId);
				var requester = await employees.GetEmployeeByUserIdAsync(requesterId) ?? await AddEmployeeAsync(requesterId);
				requester.AssignReportingManager(checker.Id);
				await employees.UpdateAsync(requester);
			}
			await uow.CompleteAsync();
		}
		await services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(checkerId);
		return CreateClientAs(checkerId);
	}
}
