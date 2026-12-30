using Shouldly;
using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Xunit;
using Volo.Abp;

namespace ShikshaMitra.Domain.Finance.Policies;

public class ConcessionPolicyAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private readonly IConcessionPolicyAppService _concessionPolicies;
	private readonly IGuidGenerator _guidGenerator;
	private readonly IRepository<ConcessionType, Guid> _concessionTypes;

	public ConcessionPolicyAppService_Tests()
	{
		_concessionPolicies = GetRequiredService<IConcessionPolicyAppService>();
		_guidGenerator = GetRequiredService<IGuidGenerator>();
		_concessionTypes = GetRequiredService<IRepository<ConcessionType, Guid>>();
	}

	private static CreateUpdateConcessionPolicyDto BuildInput(Guid academicYearId, string name) => new()
	{
		AcademicYearId = academicYearId,
		PolicyName = name,
		Status = "Draft",
		ValueSource = "RequestEnteredWithinLimits",
		CalculationMethod = "Percentage",
		MaximumPercentage = 25,
		ApplyOn = "AllOutstanding",
		RoundingMethod = "None"
	};

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Clone_Skips_Archived_Copy_Names_And_Remains_Nondefault_Draft(bool sendTargetYear)
	{
		var year = _guidGenerator.Create();
		var source = await _concessionPolicies.CreateAsync(BuildInput(year, "Sibling support"));
		var cloneInput = new ConcessionPolicyCloneRequestDto { TargetAcademicYearId = sendTargetYear ? year : null };
		var first = await _concessionPolicies.CloneAsync(source.Id, cloneInput);
		await _concessionPolicies.ArchiveAsync(first.Id);
		var second = await _concessionPolicies.CloneAsync(source.Id, cloneInput);
		second.AcademicYearId.ShouldBe(year);
		second.PolicyName.ShouldBe("Sibling support Copy 2");
		second.Status.ShouldBe("Draft");
		second.IsDefault.ShouldBeFalse();
	}

	[Fact]
	public async Task Names_Normalize_And_Reject_Archived_Whitespace_Duplicates()
	{
		var year = _guidGenerator.Create();
		var source = await _concessionPolicies.CreateAsync(BuildInput(year, " Sibling   support "));
		source.PolicyName.ShouldBe("Sibling support");
		await _concessionPolicies.ArchiveAsync(source.Id);
		var error = await Should.ThrowAsync<BusinessException>(() =>
			_concessionPolicies.CreateAsync(BuildInput(year, " SIBLING\t support ")));
		error.Code.ShouldBe(ConcessionPolicyErrorCodes.DuplicateName);
		error.Data["Location"].ShouldBe("Archived");
		// The same display name remains available in another academic year.
		await _concessionPolicies.CreateAsync(BuildInput(_guidGenerator.Create(), "Sibling support"));
	}

	[Fact]
	public async Task Rejects_Excess_Percentage_Precision_Without_Silent_Rounding()
	{
		var input = BuildInput(_guidGenerator.Create(), "Precision policy");
		input.MaximumPercentage = 0.111125m;
		var error = await Should.ThrowAsync<BusinessException>(() => _concessionPolicies.CreateAsync(input));
		error.Code.ShouldBe(ConcessionPolicyErrorCodes.PercentagePrecision);
		input.MaximumPercentage = 0.11m;
		(await _concessionPolicies.CreateAsync(input)).MaximumPercentage.ShouldBe(0.11m);
		var fixedInput = BuildInput(_guidGenerator.Create(), "Fixed precision policy");
		fixedInput.ValueSource = "PolicyFixed";
		fixedInput.MaximumPercentage = null;
		fixedInput.PercentageValue = 12.345m;
		var fixedError = await Should.ThrowAsync<BusinessException>(() => _concessionPolicies.CreateAsync(fixedInput));
		fixedError.Code.ShouldBe(ConcessionPolicyErrorCodes.PercentagePrecision);
	}

	[Fact]
	public async Task List_Should_Separate_Current_And_Archived_Policies()
	{
		var academicYearId = _guidGenerator.Create();
		var current = await _concessionPolicies.CreateAsync(
			BuildInput(academicYearId, "Current Concession Policy"));
		var archived = await _concessionPolicies.CreateAsync(
			BuildInput(academicYearId, "Archived Concession Policy"));
		await _concessionPolicies.ArchiveAsync(archived.Id);

		var currentPage = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = academicYearId,
			MaxResultCount = 20
		});
		var archivedPage = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = academicYearId,
			Status = "Archived",
			MaxResultCount = 20
		});

		currentPage.Items.ShouldContain(x => x.Id == current.Id);
		currentPage.Items.ShouldNotContain(x => x.Id == archived.Id);
		var combined = await _concessionPolicies.GetListAsync(new() { AcademicYearId = academicYearId, IncludeArchived = true, MaxResultCount = 20 });
		combined.TotalCount.ShouldBe(2);
		combined.Items.ShouldContain(x => x.Id == current.Id);
		combined.Items.ShouldContain(x => x.Id == archived.Id);
		var paged = await _concessionPolicies.GetListAsync(new() { AcademicYearId = academicYearId, IncludeArchived = true, MaxResultCount = 1 });
		paged.TotalCount.ShouldBe(2);
		paged.Items.Count.ShouldBe(1);
		archivedPage.Items.ShouldContain(x => x.Id == archived.Id);
		archivedPage.Items.ShouldNotContain(x => x.Id == current.Id);
	}

	[Fact]
	public async Task List_Should_Filter_And_Sort_Before_Pagination()
	{
		var year = _guidGenerator.Create();
		var alpha = await _concessionPolicies.CreateAsync(BuildInput(year, "Alpha support"));
		var betaInput = BuildInput(year, "Beta support");
		betaInput.MaximumPercentage = 40;
		var beta = await _concessionPolicies.CreateAsync(betaInput);
		var gammaInput = BuildInput(year, "Gamma support");
		gammaInput.ValueSource = "PolicyFixed";
		gammaInput.CalculationMethod = "FixedAmount";
		gammaInput.MaximumPercentage = null;
		gammaInput.FixedAmount = 1500;
		gammaInput.ApplyOn = "FutureInstallments";
		await _concessionPolicies.CreateAsync(gammaInput);

		var sorted = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = year,
			Sorting = "policyName desc",
			MaxResultCount = 1,
			SkipCount = 1
		});
		sorted.TotalCount.ShouldBe(3);
		sorted.Items.Single().Id.ShouldBe(beta.Id);
		var beyondPage = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = year, SkipCount = 3, MaxResultCount = 1
		});
		beyondPage.TotalCount.ShouldBe(3);
		beyondPage.Items.ShouldBeEmpty();

		var filtered = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = year,
			CalculationMethod = "Percentage",
			ValueSource = "RequestEnteredWithinLimits",
			LimitOperator = "greaterThan",
			LimitValue = 25,
			PolicyNameFilter = "Beta",
			PolicyNameOperator = "startsWith",
			MaxResultCount = 1
		});
		filtered.TotalCount.ShouldBe(1);
		filtered.Items.Single().Id.ShouldBe(beta.Id);
		filtered.Items.ShouldNotContain(x => x.Id == alpha.Id);

		var amountFirst = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = year,
			Sorting = "policyLimit desc",
			MaxResultCount = 1
		});
		amountFirst.Items.Single().PolicyName.ShouldBe("Gamma support");

		var future = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = year,
			ApplyOn = "FutureInstallments",
			MaxResultCount = 20
		});
		future.TotalCount.ShouldBe(1);
		future.Items.Single().PolicyName.ShouldBe("Gamma support");

		var updatedOnCreationDay = await _concessionPolicies.GetListAsync(new ConcessionPolicyListRequestDto
		{
			AcademicYearId = year,
			UpdatedAtOperator = "equals",
			UpdatedAt = beta.CreationTime.Date,
			UpdatedAtEnd = beta.CreationTime.Date.AddDays(1),
			MaxResultCount = 20
		});
		updatedOnCreationDay.Items.ShouldContain(x => x.Id == beta.Id);
	}

	[Fact]
	public async Task First_Active_Default_Is_Protected_And_Update_Transfers_It_With_Version_History()
	{
		var year = _guidGenerator.Create();
		var firstInput = BuildInput(year, "First active concession");
		firstInput.Status = "Active";
		var first = await _concessionPolicies.CreateAsync(firstInput);
		first.IsDefault.ShouldBeTrue();
		var rejected = await Should.ThrowAsync<BusinessException>(() => _concessionPolicies.ArchiveAsync(first.Id));
		rejected.Code.ShouldBe(ConcessionPolicyErrorCodes.DefaultPolicyCannotBeRemoved);

		var secondInput = BuildInput(year, "Replacement concession");
		secondInput.Status = "Active";
		var second = await _concessionPolicies.CreateAsync(secondInput);
		second.IsDefault.ShouldBeFalse();
		secondInput.IsDefault = true;
		secondInput.ConcurrencyStamp = second.ConcurrencyStamp;
		secondInput.ChangeReason = "Finance committee selected a new default.";
		(await _concessionPolicies.UpdateAsync(second.Id, secondInput)).IsDefault.ShouldBeTrue();
		(await _concessionPolicies.GetAsync(first.Id)).IsDefault.ShouldBeFalse();
		var history = await _concessionPolicies.GetVersionsAsync(first.Id, new FinancePolicyVersionListRequestDto());
		history.Items.ShouldContain(x => x.ChangeAction == "default_replaced");
		await _concessionPolicies.ArchiveAsync(first.Id);
	}

	[Fact]
	public async Task Policy_Reads_Return_Only_Current_Version_And_Tenant_Scoped_Usage()
	{
		var year = _guidGenerator.Create();
		var input = BuildInput(year, "Current concession policy");
		input.Status = "Active";
		var active = await _concessionPolicies.CreateAsync(input);
		var firstVersion = (await _concessionPolicies.GetAsync(active.Id)).CurrentVersionId;
		firstVersion.ShouldNotBeNull();
		input.IsDefault = true;
		input.ConcurrencyStamp = active.ConcurrencyStamp;
		input.ChangeReason = "Update policy limit";
		input.MaximumPercentage = 30m;
		var updated = await _concessionPolicies.UpdateAsync(active.Id, input);
		var draft = await _concessionPolicies.CreateAsync(BuildInput(year, "Draft concession policy"));
		var history = await _concessionPolicies.GetVersionsAsync(active.Id, new());
		history.TotalCount.ShouldBe(2);
		var latestVersion = history.Items.Single(x => x.VersionNumber == updated.Version).Id;
		latestVersion.ShouldNotBe(firstVersion.Value);

		var tenant = GetRequiredService<ICurrentTenant>();
		var type = new ConcessionType(Guid.NewGuid(), tenant.Id, year, "Reference type");
		await _concessionTypes.InsertAsync(type, autoSave: true);
		await GetRequiredService<IRepository<ConcessionRequest, Guid>>().InsertAsync(new ConcessionRequest(
			Guid.NewGuid(), tenant.Id, Guid.NewGuid(), Guid.NewGuid(), active.Id, latestVersion, type.Id, year,
			Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Synthetic reference", ConcessionRequestStatus.Draft),
			autoSave: true);

		var page = await _concessionPolicies.GetListAsync(new() { AcademicYearId = year });
		var activeRow = page.Items.Single(x => x.Id == active.Id);
		activeRow.CurrentVersionId.ShouldBe(latestVersion);
		activeRow.IsUsedInDownstream.ShouldBeTrue();
		var draftRow = page.Items.Single(x => x.Id == draft.Id);
		draftRow.CurrentVersionId.ShouldBeNull();
		draftRow.IsUsedInDownstream.ShouldBeFalse();
		(await _concessionPolicies.GetAsync(active.Id)).CurrentVersionId.ShouldBe(latestVersion);
		(await _concessionPolicies.GetImpactAsync(active.Id)).ConcessionRequestCount.ShouldBe(1);

		using (tenant.Change(Guid.NewGuid()))
		{
			(await _concessionPolicies.GetListAsync(new() { AcademicYearId = year })).TotalCount.ShouldBe(0);
			(await Should.ThrowAsync<BusinessException>(() => _concessionPolicies.GetAsync(active.Id)))
				.Code.ShouldBe(ConcessionPolicyErrorCodes.PolicyNotFound);
			(await Should.ThrowAsync<BusinessException>(() => _concessionPolicies.GetImpactAsync(active.Id)))
				.Code.ShouldBe(ConcessionPolicyErrorCodes.PolicyNotFound);
			(await Should.ThrowAsync<BusinessException>(() => _concessionPolicies.GetVersionsAsync(active.Id, new())))
				.Code.ShouldBe(ConcessionPolicyErrorCodes.PolicyNotFound);
		}
	}

	[Fact]
	public async Task Selecting_A_New_Default_Replaces_The_Previous_Default()
	{
		var academicYearId = _guidGenerator.Create();
		var concessionType = new ConcessionType(_guidGenerator.Create(), null, academicYearId,
			"Default policy type");
		await _concessionTypes.InsertAsync(concessionType, autoSave: true);
		var firstInput = BuildInput(academicYearId, "First Default Concession");
		firstInput.Status = "Active";
		firstInput.IsDefault = true;
		firstInput.ApplicableConcessionTypeIds = [concessionType.Id];
		var first = await _concessionPolicies.CreateAsync(firstInput);

		var secondInput = BuildInput(academicYearId, "Second Default Concession");
		secondInput.Status = "Active";
		secondInput.IsDefault = true;
		secondInput.ApplicableConcessionTypeIds = [concessionType.Id];
		var second = await _concessionPolicies.CreateAsync(secondInput);

		(await _concessionPolicies.GetAsync(first.Id)).IsDefault.ShouldBeFalse();
		(await _concessionPolicies.GetAsync(second.Id)).IsDefault.ShouldBeTrue();
	}
}
