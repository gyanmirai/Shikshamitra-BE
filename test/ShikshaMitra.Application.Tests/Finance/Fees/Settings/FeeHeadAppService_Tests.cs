using Shouldly;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Domain.Finance.Fees.Settings.Managers;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public class FeeHeadAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private readonly IFeeHeadAppService _feeHeads;
	private readonly IRepository<FeeCategory, Guid> _feeCategoryRepository;
	private readonly IRepository<FeeHead, Guid> _feeHeadRepository;
	private readonly IRepository<TransactionCategory, Guid> _incomeCategoryRepository;
	private readonly IRepository<AccountHead, Guid> _accountHeadRepository;
	private readonly FeeHeadAccountingManager _accountingManager;

	public FeeHeadAppService_Tests()
	{
		_feeHeads = GetRequiredService<IFeeHeadAppService>();
		_feeCategoryRepository = GetRequiredService<IRepository<FeeCategory, Guid>>();
		_feeHeadRepository = GetRequiredService<IRepository<FeeHead, Guid>>();
		_incomeCategoryRepository = GetRequiredService<IRepository<TransactionCategory, Guid>>();
		_accountHeadRepository = GetRequiredService<IRepository<AccountHead, Guid>>();
		_accountingManager = GetRequiredService<FeeHeadAccountingManager>();
	}

	[Fact]
	public async Task GetActive_Returns_All_And_Only_Selectable_Heads_For_The_Academic_Year()
	{
		var academicYearId = Guid.NewGuid();
		var otherAcademicYearId = Guid.NewGuid();
		var activeCategory = new FeeCategory(
			Guid.NewGuid(), null, academicYearId, "Active category", null);
		var inactiveCategory = new FeeCategory(
			Guid.NewGuid(), null, academicYearId, "Inactive category", null);
		inactiveCategory.SetStatus(false, "Not selectable");
		await _feeCategoryRepository.InsertManyAsync([activeCategory, inactiveCategory], autoSave: true);
		var incomeCategory = await CreateIncomeCategoryAsync(academicYearId, "Tuition");
		var otherYearIncomeCategory = await CreateIncomeCategoryAsync(otherAcademicYearId, "Other Year");

		var selectable = new FeeHead(
			Guid.NewGuid(), null, academicYearId, activeCategory.Id, "Selectable Fee",
			FeeHeadModule.Finance, true, null, incomeCategory.Id);
		var inactiveHead = new FeeHead(
			Guid.NewGuid(), null, academicYearId, activeCategory.Id, "Inactive Fee",
			FeeHeadModule.Finance, false, null, incomeCategory.Id);
		inactiveHead.SetActiveStatus(false, "Not selectable");
		var inactiveCategoryHead = new FeeHead(
			Guid.NewGuid(), null, academicYearId, inactiveCategory.Id, "Hidden category Fee",
			FeeHeadModule.Finance, false, null, incomeCategory.Id);
		var otherYearHead = new FeeHead(
			Guid.NewGuid(), null, otherAcademicYearId, activeCategory.Id, "Other year Fee",
			FeeHeadModule.Finance, false, null, otherYearIncomeCategory.Id);
		await _feeHeadRepository.InsertManyAsync(
			[selectable, inactiveHead, inactiveCategoryHead, otherYearHead], autoSave: true);

		var result = await _feeHeads.GetActiveAsync(academicYearId);

		result.Select(x => x.Id).ShouldBe([selectable.Id]);
		result.Single().FeeCategoryName.ShouldBe(activeCategory.Name);
		result.Single().IncomeCategoryId.ShouldBe(incomeCategory.Id);
		result.Single().IncomeCategoryName.ShouldBe(incomeCategory.Name);
		result.Single().IncomeAccountHeadName.ShouldBe("Tuition Revenue");
	}

	[Fact]
	public async Task GetActive_Matches_Fee_Category_Creation_Order()
	{
		var academicYearId = Guid.NewGuid();
		var category = new FeeCategory(Guid.NewGuid(), null, academicYearId, "Academic", null);
		await _feeCategoryRepository.InsertAsync(category, autoSave: true);
		var income = await CreateIncomeCategoryAsync(academicYearId, "Academic Fees");
		var first = new FeeHead(Guid.NewGuid(), null, academicYearId, category.Id, "Tuition", null, false, null, income.Id)
			{ CreationTime = new DateTime(2026, 1, 1) };
		var second = new FeeHead(Guid.NewGuid(), null, academicYearId, category.Id, "Registration", null, false, null, income.Id)
			{ CreationTime = new DateTime(2026, 1, 2) };
		await _feeHeadRepository.InsertManyAsync([second, first], autoSave: true);

		var categoryDetails = await GetRequiredService<IFeeCategoryAppService>().GetByIdAsync(category.Id);
		var activeHeads = await _feeHeads.GetActiveAsync(academicYearId);

		categoryDetails.FeeHeads.Select(head => head.Id).ShouldBe([first.Id, second.Id]);
		activeHeads.Select(head => head.Id).ShouldBe(categoryDetails.FeeHeads.Select(head => head.Id));
	}

	[Fact]
	public async Task Accounting_Mapping_Rejects_An_Inactive_Income_Category()
	{
		var academicYearId = Guid.NewGuid();
		var incomeCategory = await CreateIncomeCategoryAsync(academicYearId, "Inactive");
		incomeCategory.Deactivate("No longer available for new fees");
		await _incomeCategoryRepository.UpdateAsync(incomeCategory, autoSave: true);

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			_accountingManager.GetValidMappingAsync(academicYearId, incomeCategory.Id));

		exception.Code.ShouldBe(FinanceFeeHeadErrorCodes.InvalidIncomeCategory);
	}

	[Fact]
	public async Task Create_rejects_a_deleted_fee_category()
	{
		var academicYearId = Guid.NewGuid();
		var category = new FeeCategory(Guid.NewGuid(), null, academicYearId, "Deleted category", null);
		await _feeCategoryRepository.InsertAsync(category, autoSave: true);
		await _feeCategoryRepository.DeleteAsync(category, autoSave: true);
		var income = await CreateIncomeCategoryAsync(academicYearId, "Create category check");

		var exception = await Should.ThrowAsync<BusinessException>(() => _feeHeads.CreateAsync(academicYearId,
			new Dtos.FeeHeadCreateRequest { FeeCategoryId = category.Id, IncomeCategoryId = income.Id, Name = "New fee head" }));

		exception.Code.ShouldBe(FinanceFeeHeadErrorCodes.InvalidFeeCategory);
	}

	[Fact]
	public async Task Update_rejects_moving_a_fee_head_to_another_academic_year()
	{
		var academicYearId = Guid.NewGuid();
		var category = new FeeCategory(Guid.NewGuid(), null, academicYearId, "Current category", null);
		var otherYear = new FeeCategory(Guid.NewGuid(), null, Guid.NewGuid(), "Other year category", null);
		await _feeCategoryRepository.InsertManyAsync([category, otherYear], autoSave: true);
		var income = await CreateIncomeCategoryAsync(academicYearId, "Update category check");
		var head = new FeeHead(Guid.NewGuid(), null, academicYearId, category.Id, "Fee to move", null, false, null, income.Id);
		await _feeHeadRepository.InsertAsync(head, autoSave: true);

		var exception = await Should.ThrowAsync<BusinessException>(() => _feeHeads.UpdateAsync(head.Id,
			new Dtos.FeeHeadUpdateRequest { FeeCategoryId = otherYear.Id, IncomeCategoryId = income.Id, Name = head.Name }));
		exception.Code.ShouldBe(FinanceFeeHeadErrorCodes.InvalidFeeCategory);
		(await _feeHeadRepository.GetAsync(head.Id)).FeeCategoryId.ShouldBe(category.Id);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Archived_Category_Rejects_Any_Fee_Head_Status_Change(bool requestedActive)
	{
		var academicYearId = Guid.NewGuid();
		var category = new FeeCategory(Guid.NewGuid(), null, academicYearId, "Archived", null);
		category.SetStatus(false, "Archived for regression test");
		await _feeCategoryRepository.InsertAsync(category, autoSave: true);
		var income = await CreateIncomeCategoryAsync(academicYearId, "Archived head");
		var head = new FeeHead(Guid.NewGuid(), null, academicYearId, category.Id, "Read only head",
			null, false, null, income.Id);
		head.SetActiveStatus(!requestedActive, "Initial state");
		await _feeHeadRepository.InsertAsync(head, autoSave: true);

		var exception = await Should.ThrowAsync<BusinessException>(() => _feeHeads.UpdateStatusAsync(
			head.Id, new Dtos.FeeHeadStatusUpdateRequest
			{
				IsActive = requestedActive,
				DeactivationReason = "Attempted change"
			}));

		exception.Code.ShouldBe(FinanceFeeHeadErrorCodes.CategoryArchived);
		(await _feeHeadRepository.GetAsync(head.Id)).IsActive.ShouldBe(!requestedActive);
	}

	private async Task<TransactionCategory> CreateIncomeCategoryAsync(Guid academicYearId, string prefix)
	{
		var accountHead = new AccountHead(
			Guid.NewGuid(), null, academicYearId,
			$"{prefix} Revenue", AccountHeadType.Income, null, null);
		await _accountHeadRepository.InsertAsync(accountHead, autoSave: true);
		var category = new TransactionCategory(
			Guid.NewGuid(), null, academicYearId, TransactionType.Income, $"{prefix} Income", null,
			[], true, $"{prefix.Replace(" ", "-").ToUpperInvariant()}-INC", accountHead.Id,
			DateTimeOffset.UtcNow.AddDays(-1), null);
		return await _incomeCategoryRepository.InsertAsync(category, autoSave: true);
	}
}
