using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.ValueObjects;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	private Task<(Guid FeeHeadId, Guid DueId)> SeedRecordPlacementFinanceAsync(Guid studentId, Guid yearId) => WithUnitOfWorkAsync(async () =>
	{
		var category = new FeeCategory(Guid.NewGuid(), TestTenantId, yearId, "Renewal tuition", "Annual tuition");
		await GetRequiredService<IRepository<FeeCategory, Guid>>().InsertAsync(category, true);
		var incomeId = await FeeHeadAccountingTestData.CreateIncomeCategoryAsync(
			GetRequiredService<IRepository<AccountHead, Guid>>(), GetRequiredService<IRepository<TransactionCategory, Guid>>(),
			yearId, TestTenantId, "Renewal Tuition");
		var head = new FeeHead(Guid.NewGuid(), TestTenantId, yearId, category.Id, "Renewal installment", FeeHeadModule.Finance, false, "First tuition installment", incomeId);
		await GetRequiredService<IRepository<FeeHead, Guid>>().InsertAsync(head, true);
		var snapshot = new CollectionPolicySnapshot { PolicyName = "Renewal collection", PolicyCode = "RENEWAL-COLLECT", Status = CollectionPolicyStatus.Active, IsDefault = true, AllowOnlineCollection = true };
		var collectionPolicy = new CollectionPolicy(Guid.NewGuid(), TestTenantId, yearId, snapshot.ToUpdateModel());
		await GetRequiredService<IRepository<CollectionPolicy, Guid>>().InsertAsync(collectionPolicy, true);
		var version = new FinancePolicyVersion(Guid.NewGuid(), TestTenantId, "collection", collectionPolicy.Id, yearId,
			collectionPolicy.Version, collectionPolicy.PolicyName, "Active", snapshot.Serialize(), "created");
		await GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertAsync(version, true);
		var assignment = new StudentFeeStructure(Guid.NewGuid(), TestTenantId, studentId, Guid.NewGuid(), yearId,
			null, null, ConcessionFeeHeadScope.EntireFeeStructure, [], collectionPolicy.Id, version.Id);
		var dueDate = (await GetRequiredService<IRepository<TenantSettings.AcademicYears.AcademicYear, Guid>>().GetAsync(yearId)).StartDate.AddDays(5);
		var due = new DueFee(Guid.NewGuid(), TestTenantId, studentId, head.Id, (MonthEnum)(dueDate.Month - 1), dueDate.Year, false, 6000m, dueDate);
		due.BindAssignment(assignment.Id);
		assignment.CaptureAssignment("renewal-finance-owner-evidence", JsonSerializer.Serialize(new
		{
			StudentId = studentId, AcademicYearId = yearId, ProratedTotal = 6000m, Lines = new[] { new { DueFeeId = due.Id } }
		}));
		await GetRequiredService<IRepository<StudentFeeStructure, Guid>>().InsertAsync(assignment, true);
		await GetRequiredService<IRepository<DueFee, Guid>>().InsertAsync(due, true);
		return (head.Id, due.Id);
	});

	private Task<CollectFeeOutput> CollectRecordPlacementCashAsync(Guid studentId, Guid yearId, Guid headId, Guid dueId, double amount) =>
		GetRequiredService<IFeeCollectionAppService>().CollectFeeAsync(new CollectFeeInput
		{
			StudentId = studentId, AcademicYearId = yearId, IdempotencyKey = Guid.NewGuid().ToString("N"),
			DueFeePayments = [new() { DueFeeId = dueId, FeeHeadId = headId, Amount = amount }],
			Payments = [new() { PaymentMethod = PaymentMethodEnum.Cash, Amount = amount }]
		});

}
