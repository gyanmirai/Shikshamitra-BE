using System;
using System.Collections.Generic;
using System.Linq;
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
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.ConcessionRequests;

public partial class ConcessionPerformanceApi_Tests
{
	private const int HistoricalRequests = 500;
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly Guid MakerId = Guid.Parse(TestAuthHandler.TestUserId);
	private sealed record Payer(Guid StudentId, Guid AssignmentId);
	private sealed record Roster(Guid PolicyId, Guid VersionId, Guid TypeId, Guid DocumentId, Guid HeadId,
		List<Payer> Payers);

	private async Task<Roster> SeedRosterAsync()
	{
		var year = Factory.SeededAcademicYearId;
		var categoryId = await ConcessionRequestTestHelper.CreateFeeCategoryAsync(Client);
		var headId = await ConcessionRequestTestHelper.CreateFeeHeadAsync(Client, categoryId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);

		var heads = services.GetRequiredService<IRepository<FeeHead, Guid>>();
		var head = await heads.GetAsync(headId);
		head.Update(head.FeeCategoryId, head.Name, head.Module, true, head.Description, head.IncomeCategoryId);
		await heads.UpdateAsync(head);
		var type = new ConcessionType(Guid.NewGuid(), TenantId, year, "Synthetic concession benchmark");
		type.AddDocument("Supporting evidence", 1024 * 1024, [DocumentType.Pdf], isRequired: false);
		await services.GetRequiredService<IRepository<ConcessionType, Guid>>().InsertAsync(type);
		var policy = new ConcessionPolicy(Guid.NewGuid(), TenantId, year,
			new ConcessionPolicyUpdateModel("Concession benchmark", "CONC-PERF", null, ConcessionPolicyStatus.Active,
				false, ConcessionValueSource.PolicyFixed, ConcessionCalculationMethod.FixedAmount,
				null, 100m, null, null, ConcessionApplyOn.AllFees, RoundingMethodType.RoundUp, AutoCreateRefund: false));
		var version = new FinancePolicyVersion(Guid.NewGuid(), TenantId, "concession", policy.Id, year,
			policy.Version, policy.PolicyName, "Active", JsonSerializer.Serialize(policy.ToSnapshot()), "created");
		await services.GetRequiredService<IRepository<ConcessionPolicy, Guid>>().InsertAsync(policy);
		await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertAsync(version);
		var metadata = new FeeStructureMetadata(Guid.NewGuid(), TenantId, year, Factory.SeededBoardId,
			Factory.SeededMediumId, null, "Concession benchmark structure");
		var structure = new FeeStructure(Guid.NewGuid(), TenantId, metadata.Id, Factory.SeededStandardId, metadata.Name!);
		await services.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>().InsertAsync(metadata);
		await services.GetRequiredService<IRepository<FeeStructure, Guid>>().InsertAsync(structure);

		var students = new List<Student>();
		var assignments = new List<StudentFeeStructure>();
		var dues = new List<DueFee>();
		var requests = new List<ConcessionRequest>();
		var payers = new List<Payer>();
		var firstDate = DateTime.UtcNow.Date.AddMonths(-6);
		var seededReviewer = Guid.NewGuid();
		for (var i = 0; i < HistoricalRequests + Iterations * 4; i++)
		{
			var student = new Student(Guid.NewGuid(), TenantId, $"ConcessionPerf{i:D4}", null, "Synthetic", year,
				Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
				Factory.SeededStandardId, Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
			var assignment = new StudentFeeStructure(Guid.NewGuid(), TenantId, student.Id, structure.Id, year,
				policy.Id, version.Id, ConcessionFeeHeadScope.EntireFeeStructure, []);
			students.Add(student);
			assignments.Add(assignment);
			var installments = new List<DueFee>(12);
			for (var month = 0; month < 12; month++)
			{
				var date = firstDate.AddMonths(month);
				var due = new DueFee(Guid.NewGuid(), TenantId, student.Id, head.Id, (MonthEnum)(date.Month - 1),
					date.Year, false, 1000m, date);
				due.BindAssignment(assignment.Id);
				installments.Add(due);
			}
			dues.AddRange(installments);
			if (i >= HistoricalRequests)
			{
				payers.Add(new Payer(student.Id, assignment.Id));
				continue;
			}
			var request = new ConcessionRequest(Guid.NewGuid(), TenantId, student.Id, assignment.Id,
				policy.Id, version.Id, type.Id, year, Factory.SeededBoardId, Factory.SeededMediumId,
				Factory.SeededStandardId, Factory.SeededDivisionId, "Synthetic historical concession", ConcessionRequestStatus.Draft)
			{ CreatorId = MakerId };
			request.ReplaceFeeHeadMappings([new ConcessionFeeHeadMapping(Guid.NewGuid(), TenantId, request.Id,
				head.Id, 12000m, 100m, 11900m, DiscountBasis.FlatAmount, 100m)]);
			request.PrepareSubmissionEvidence(installments.Select(x => x.Id), "[]", "[]");
			request.Submit(DateTime.UtcNow);
			if (i % 5 == 0)
			{
				request.Approve(seededReviewer, null, [new ConcessionDueFeeAllocation(Guid.NewGuid(), TenantId,
					request.Id, installments[0].Id, head.Id, 100m)], DateTime.UtcNow);
				installments[0].ApplyConcession(100m);
				request.RecordPaidConcessionAmounts(new Dictionary<Guid, decimal>(), false);
			}
			else if (i % 5 == 1)
				request.Reject(seededReviewer, "Synthetic rejected request", DateTime.UtcNow);
			requests.Add(request);
		}
		await services.GetRequiredService<IRepository<Student, Guid>>().InsertManyAsync(students);
		await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().InsertManyAsync(assignments);
		await services.GetRequiredService<IDueFeeRepository>().InsertManyAsync(dues);
		await services.GetRequiredService<IRepository<ConcessionRequest, Guid>>().InsertManyAsync(requests);
		await unit.CompleteAsync();
		return new Roster(policy.Id, version.Id, type.Id, type.ConcessionTypeDocuments.Single().Id, head.Id, payers);
	}

	private async Task<ConcessionRequest> SeedPaidApprovedAsync(Roster roster)
	{
		// Use the existing receipt-linked fixture so each measured refund has real independent funding evidence.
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
		var (studentId, dueId) = await FeeRefundTestHelper.SeedStudentWithPaidDueFeeAsync(Client, Factory.Services);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var dues = services.GetRequiredService<IDueFeeRepository>();
		var due = await dues.GetAsync(dueId);
		var request = new ConcessionRequest(Guid.NewGuid(), TenantId, studentId, due.StudentFeeStructureId!.Value,
			roster.PolicyId, roster.VersionId, roster.TypeId, Factory.SeededAcademicYearId, Factory.SeededBoardId,
			Factory.SeededMediumId, Factory.SeededStandardId, Factory.SeededDivisionId,
			"Synthetic paid concession", ConcessionRequestStatus.Draft) { CreatorId = MakerId };
		request.ReplaceFeeHeadMappings([new ConcessionFeeHeadMapping(Guid.NewGuid(), TenantId, request.Id,
			due.FeeHeadId, 1000m, 100m, 900m, DiscountBasis.FlatAmount, 100m)]);
		request.PrepareSubmissionEvidence([dueId], "[]", "[]");
		request.Submit(DateTime.UtcNow);
		request.Approve(Guid.NewGuid(), null, [new ConcessionDueFeeAllocation(Guid.NewGuid(), TenantId,
			request.Id, dueId, due.FeeHeadId, 100m)], DateTime.UtcNow);
		request.RecordPaidConcessionAmounts(new Dictionary<Guid, decimal> { [dueId] = 100m }, false);
		due.ApplyConcession(100m);
		await dues.UpdateAsync(due);
		await services.GetRequiredService<IRepository<ConcessionRequest, Guid>>().InsertAsync(request);
		await unit.CompleteAsync();
		return request;
	}
}
