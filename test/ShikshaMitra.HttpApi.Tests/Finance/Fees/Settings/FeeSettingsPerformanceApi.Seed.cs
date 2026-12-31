using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Collections;
using ConcessionTypeEntity = ShikshaMitra.Finance.Fees.Settings.ConcessionTypes.ConcessionType;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed partial class FeeSettingsPerformanceApi_Tests
{
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly Guid UserId = Guid.Parse(TestAuthHandler.TestUserId);

	private sealed class Dataset
	{
		public required Guid IncomeId { get; init; }
		public required Guid AccountId { get; init; }
		public required FeeCategory[] Categories { get; init; }
		public required FeeHead[][] Heads { get; init; }
		public required ChargeCategory[] Charges { get; init; }
		public required ConcessionTypeEntity[] Concessions { get; init; }
		public required ReceiptBook[] Books { get; init; }
		public required PaymentTerm[] Terms { get; init; }
		public required FeeStructure[] Structures { get; init; }
		public required FeeStructure[] DeleteDrafts { get; init; }
		public required Guid MetadataId { get; init; }
		public required Guid CollectionPolicyId { get; init; }
		public required Guid CollectionVersionId { get; init; }
		public required Guid RefundPolicyId { get; init; }
		public required Guid ProrationPolicyId { get; init; }
		public required Guid ProrationVersionId { get; init; }
		public required DateTime Start { get; init; }
		public required DateTime End { get; init; }
		public required Guid[] TargetYears { get; init; }

		public Guid TermVersionId => Terms[0].GetPublishedVersion()!.Id;
	}

	private async Task<Dataset> SeedAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var year = Factory.SeededAcademicYearId;
		var board = await services.GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(Factory.SeededBoardId);
		var start = board.StartDate.Date;
		var end = board.EndDate.Date;
		var account = new AccountHead(Guid.NewGuid(), TenantId, year, "Benchmark income account", AccountHeadType.Income, null, null);
		var income = new TransactionCategory(Guid.NewGuid(), TenantId, year, TransactionType.Income,
			"Benchmark income", null, defaultAccountHeadId: account.Id);
		await services.GetRequiredService<IRepository<AccountHead, Guid>>().InsertAsync(account);
		await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertAsync(income);

		var categories = Enumerable.Range(0, 64).Select(i =>
			new FeeCategory(Guid.NewGuid(), TenantId, year, $"Benchmark category {i:D2}", "Synthetic setup")).ToArray();
		var heads = categories.Select((category, i) => Enumerable.Range(0, 5).Select(j =>
			new FeeHead(Guid.NewGuid(), TenantId, year, category.Id, $"Benchmark head {i:D2}-{j}",
				null, true, "Synthetic setup", income.Id)).ToArray()).ToArray();
		await services.GetRequiredService<IRepository<FeeCategory, Guid>>().InsertManyAsync(categories);
		await services.GetRequiredService<IRepository<FeeHead, Guid>>().InsertManyAsync(heads.SelectMany(group => group).ToList());

		var charges = Enumerable.Range(0, 64).Select(i =>
		{
			var charge = new ChargeCategory(Guid.NewGuid(), TenantId, year, $"Benchmark charge {i:D2}", true, "Synthetic setup");
			charge.SetAccountingMapping(income.Id, account.Id);
			return charge;
		}).ToArray();
		var concessions = Enumerable.Range(0, 32).Select(i =>
			new ConcessionTypeEntity(Guid.NewGuid(), TenantId, year, $"Benchmark concession {i:D2}", "Synthetic setup")).ToArray();
		var books = Enumerable.Range(0, 32).Select(i => new ReceiptBook(Guid.NewGuid(), TenantId, year,
			Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
			$"Benchmark book {i:D2}", $"B{i:D2}", "", 1, 99999, "Synthetic setup")).ToArray();
		await services.GetRequiredService<IRepository<ChargeCategory, Guid>>().InsertManyAsync(charges);
		await services.GetRequiredService<IRepository<ConcessionTypeEntity, Guid>>().InsertManyAsync(concessions);
		await services.GetRequiredService<IRepository<ReceiptBook, Guid>>().InsertManyAsync(books);

		var terms = Enumerable.Range(0, 32).Select(i =>
		{
			var term = new PaymentTerm(Guid.NewGuid(), TenantId, year, board.Id, $"Benchmark term {i:D2}",
				$"BENCH-{i:D2}", null, false, HolidayShiftingMethod.None, DemandGenerationRule.OnDueDate,
				null, InitialDemandStatus.Draft);
			var version = new PaymentTermVersion(Guid.NewGuid(), TenantId, term.Id, 1, PaymentTermVersionStatus.Draft,
				HolidayShiftingMethod.None, DemandGenerationRule.OnDueDate, null, null, null);
			version.SetInstallments([new PaymentTermInstallment(Guid.NewGuid(), version.Id, 1,
				"Annual", start, end, start, start, 100m, true, false)]);
			if (i == 0 || i > Samples)
				version.Publish(start, UserId);
			term.AddVersion(version);
			if (i == 0) term.SetDefault(true);
			return term;
		}).ToArray();
		await services.GetRequiredService<IRepository<PaymentTerm, Guid>>().InsertManyAsync(terms);

		var collection = new CollectionPolicy(Guid.NewGuid(), TenantId, year, new CollectionPolicySnapshot
		{
			PolicyName = "Benchmark collection",
			PolicyCode = "BENCH-COL",
			Status = CollectionPolicyStatus.Active,
			AllocationBasis = CollectionAllocationBasis.Installment,
			ReceiptGrouping = CollectionReceiptGrouping.Combined,
			EnableLateFee = true,
			ApplyLateFeeToAllFeeHeads = true,
			LateFeeType = LateFeeCalculationType.Flat,
			FlatAmount = 25m,
			LateFeeIncomeCategoryId = income.Id
		}.ToUpdateModel());
		var collectionVersion = new FinancePolicyVersion(Guid.NewGuid(), TenantId, "collection", collection.Id, year,
			collection.Version, collection.PolicyName, collection.Status.ToString(), collection.ToSnapshot().Serialize(),
			"created", "Benchmark fixture");
		var refund = new RefundPolicy(Guid.NewGuid(), TenantId, year, new RefundPolicyUpdateModel(
			"Benchmark refund", "BENCH-REF", null, RefundPolicyStatus.Active,
			false, RefundFeeHeadScope.AllFeeHeads, [], true, true, true, RefundAmountMode.RemainingPaidAmount,
			null, null, null, null, RoundingMethodType.None, RefundDeductionType.None, null, null, null,
			[RefundPayoutMethod.Cash], null));
		var refundVersion = new FinancePolicyVersion(Guid.NewGuid(), TenantId, "refund", refund.Id, year,
			refund.Version, refund.PolicyName, refund.Status.ToString(), JsonSerializer.Serialize(refund.ToSnapshot()),
			"created", "Benchmark fixture");
		var proration = new ProrationPolicy(Guid.NewGuid(), TenantId, year, new ProrationPolicyUpdateModel(
			"Benchmark proration", "BENCH-PRO", null, ProrationPolicyStatus.Active, false,
			[new ProrationPolicyRuleModel(Guid.NewGuid(), heads[0][0].Id, ProrationRuleType.Daily,
				ProrationRoundingMode.Currency, null, null)]));
		var prorationVersion = new FinancePolicyVersion(Guid.NewGuid(), TenantId, "proration", proration.Id, year,
			proration.Version, proration.PolicyName, proration.Status.ToString(),
			JsonSerializer.Serialize(proration.ToSnapshot()), "created", "Benchmark fixture");
		await services.GetRequiredService<IRepository<CollectionPolicy, Guid>>().InsertAsync(collection);
		await services.GetRequiredService<IRepository<RefundPolicy, Guid>>().InsertAsync(refund);
		await services.GetRequiredService<IRepository<ProrationPolicy, Guid>>().InsertAsync(proration);
		await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertManyAsync([collectionVersion, refundVersion, prorationVersion]);

		var metadata = new FeeStructureMetadata(Guid.NewGuid(), TenantId, year, board.Id,
			Factory.SeededMediumId, books[0].Id, "Benchmark fee structure metadata");
		await services.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>().InsertAsync(metadata);
		FeeStructure MakeStructure(string name)
		{
			var structure = new FeeStructure(Guid.NewGuid(), TenantId, metadata.Id, Factory.SeededStandardId, name);
			var detail = new FeeStructureDetail(Guid.NewGuid(), TenantId, structure.Id, heads[0][0].Id,
				1000m, false, false, null, null);
			detail.AttachPaymentTerm(terms[0].Id, terms[0].GetPublishedVersion()!.Id);
			structure.AddDetail(detail);
			structure.AttachCollectionPolicy(collection.Id, collectionVersion.Id);
			structure.AttachProrationPolicy(proration.Id, prorationVersion.Id);
			return structure;
		}
		var structures = Enumerable.Range(0, 32).Select(i => MakeStructure($"Benchmark structure {i:D2}")).ToArray();
		structures[0].Lock();
		var deleteDrafts = Enumerable.Range(0, Samples + 1).Select(i => MakeStructure($"Benchmark delete draft {i:D2}")).ToArray();
		var structureRepository = services.GetRequiredService<IRepository<FeeStructure, Guid>>();
		await structureRepository.InsertManyAsync(structures.Concat(deleteDrafts).ToList());

		// Representative reference growth: zero-value/selected-head evidence and persisted
		// monthly obligations participate in the same dependency counts as real school data.
		var students = new List<Student>();
		var assignments = new List<StudentFeeStructure>();
		var dues = new List<DueFee>();
		var first = new DateTime(start.Year, start.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var months = Math.Min(12, (end.Year - first.Year) * 12 + end.Month - first.Month + 1);
		for (var i = 0; i < 500; i++)
		{
			var student = new Student(Guid.NewGuid(), TenantId, $"BenchmarkStudent{i:D4}", null, "Synthetic",
				year, board.Id, Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId,
				Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
			students.Add(student);
			var assignment = new StudentFeeStructure(Guid.NewGuid(), TenantId, student.Id, structures[0].Id, year);
			assignment.CaptureAssignment("benchmark", JsonSerializer.Serialize(new
			{
				Heads = new[] { new { FeeHeadId = heads[0][0].Id, Included = true } }
			}));
			assignments.Add(assignment);
			for (var month = 0; month < months; month++)
			{
				var date = first.AddMonths(month);
				var due = new DueFee(Guid.NewGuid(), TenantId, student.Id, heads[0][0].Id,
					(MonthEnum)(date.Month - 1), date.Year, false, 100m, date);
				due.BindAssignment(assignment.Id);
				dues.Add(due);
			}
		}
		await services.GetRequiredService<IRepository<Student, Guid>>().InsertManyAsync(students);
		await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().InsertManyAsync(assignments);
		await services.GetRequiredService<IRepository<DueFee, Guid>>().InsertManyAsync(dues);

		var targetYears = new List<Guid>();
		for (var i = 0; i <= Samples + 1; i++)
		{
			var target = await services.GetRequiredService<AcademicYearManager>().CreateAsync(
				$"Benchmark target {i:D2}", start.AddYears(i + 2), end.AddYears(i + 2));
			var targetBoard = await services.GetRequiredService<EducationBoardManager>().CreateAsync(
				target.Id, board.Type, start.AddYears(i + 2), end.AddYears(i + 2), board.CustomName);
			var targetMedium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(targetBoard.Id, "Benchmark medium");
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(target);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(targetBoard);
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(targetMedium);
			targetYears.Add(target.Id);
		}

		await uow.CompleteAsync();
		return new Dataset
		{
			IncomeId = income.Id, AccountId = account.Id, Categories = categories, Heads = heads,
			Charges = charges, Concessions = concessions, Books = books, Terms = terms, Structures = structures,
			DeleteDrafts = deleteDrafts, MetadataId = metadata.Id, CollectionPolicyId = collection.Id,
			CollectionVersionId = collectionVersion.Id, RefundPolicyId = refund.Id, ProrationPolicyId = proration.Id,
			ProrationVersionId = prorationVersion.Id, Start = start, End = end, TargetYears = targetYears.ToArray()
		};
	}

	private static StandardFeeStructureRequest Candidate(Dataset data, string name, Guid? detailId = null, string? stamp = null) => new()
	{
		Name = name,
		ConcurrencyStamp = stamp,
		CollectionPolicyId = data.CollectionPolicyId,
		CollectionPolicyVersionId = data.CollectionVersionId,
		ProrationPolicyId = data.ProrationPolicyId,
		ProrationPolicyVersionId = data.ProrationVersionId,
		FeeHeads = [new FeeHeadAssignmentRequest
		{
			Id = detailId, FeeHeadId = data.Heads[0][0].Id, Amount = 1000m,
			PaymentTermId = data.Terms[0].Id, PaymentTermVersionId = data.TermVersionId
		}]
	};
}
