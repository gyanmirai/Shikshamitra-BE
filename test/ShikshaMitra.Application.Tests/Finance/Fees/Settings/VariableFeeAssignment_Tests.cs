using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationBoards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService_CollectionPolicy_Tests
{
    [Fact]
    public async Task Variable_Patch_Publication_And_Revision_Preserve_Unpriced_Terms_And_Optionality()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var line = draft.FeeHeads.Single();
        var patch = Patch(draft.ConcurrencyStamp, new { feeHeads = new { update = new[] { new { lineId = line.Id, isVariable = true, isOptional = true, amount = (decimal?)null } } } });
        var variable = await _feeStructures.PatchAsync(draft.Id, patch);
        variable.FeeHeads.Single().Amount.ShouldBeNull();
        variable.FeeHeads.Single().IsVariable.ShouldBeTrue();
        variable.FeeHeads.Single().IsOptional.ShouldBeTrue();
        variable.FeeHeads.Single().PaymentTermVersionId.ShouldBe(line.PaymentTermVersionId);
        (await _feeStructures.PatchAsync(draft.Id, patch)).ConcurrencyStamp.ShouldBe(variable.ConcurrencyStamp);
        var published = await _feeStructures.PublishAsync(draft.Id, new() { ConcurrencyStamp = variable.ConcurrencyStamp });
        published.PublicationReview!.Schedules.Single().AnnualAmount.ShouldBeNull();
        published.PublicationReview.Schedules.Single().Installments.ShouldAllBe(x => x.CalculatedAmount == null);
        var revision = await _feeStructures.CreateRevisionAsync(published.Id, new() { ConcurrencyStamp = published.ConcurrencyStamp });
        revision.FeeHeads.Single().IsVariable.ShouldBeTrue();
        revision.FeeHeads.Single().Amount.ShouldBeNull();
        await Should.ThrowAsync<BusinessException>(() => _feeStructures.PatchAsync(revision.Id,
            Patch(revision.ConcurrencyStamp, new { feeHeads = new { update = new[] { new { lineId = revision.FeeHeads.Single().Id, isVariable = false } } } })));
        var fixedRevision = await _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp,
            new { name = "Revised fixed fees", feeHeads = new { update = new[] { new { lineId = revision.FeeHeads.Single().Id, isVariable = false, amount = 2500m } } } }));
        fixedRevision.FeeHeads.Single().Amount.ShouldBe(2500m);
        fixedRevision.FeeHeads.Single().IsVariable.ShouldBeFalse();
        var original = (await _feeStructures.GetByStandardAsync(standard)).StandardFeeStructures.Single(x => x.Id == published.Id);
        original.FeeHeads.Single().Amount.ShouldBeNull();
        original.FeeHeads.Single().IsVariable.ShouldBeTrue();
    }

    private async Task<(AssignStudentFeeStructureDto Input, Guid HeadId)> VariableAssignmentAsync(bool variable, bool optional, bool addAdditionalHead = false, decimal fixedAmount = 1000.01m, bool monthlyTerm = false, decimal? configuredMonthlyRate = null, string? admissionCutoffAction = null, bool applyOnEarlyWithdrawal = false, bool transportHead = false)
    {
        var (metadataId, standardId, candidate) = await ReadyCandidateAsync(monthlyTerm);
        candidate.ConcessionPolicyId = null;
        candidate.ConcessionPolicyVersionId = null;
        var head = candidate.FeeHeads.Single();
        head.IsVariable = variable;
        head.IsOptional = optional;
        head.Amount = variable ? null : fixedAmount;
        head.MonthlyRate = configuredMonthlyRate;
        if (admissionCutoffAction != null)
        {
            var policies = GetRequiredService<IProrationPolicyAppService>();
            var year = (await _metadataRepo.GetAsync(metadataId)).AcademicYearId!.Value;
            var policy = await policies.CreateAsync(new()
            {
                AcademicYearId = year, PolicyName = "Joining month cutoff", Status = "Active",
                FeeHeadRules = [new() { FeeHeadId = head.FeeHeadId, RuleType = "MonthlyCutoff", ApplyOnAdmission = true,
                    ApplyOnEarlyWithdrawal = applyOnEarlyWithdrawal, EarlyWithdrawalRuleType = applyOnEarlyWithdrawal ? "Daily" : null,
                    CutoffDay = 10, AfterCutoffAction = admissionCutoffAction }]
            });
            candidate.ProrationPolicyId = policy.Id;
            candidate.ProrationPolicyVersionId = (await policies.GetAsync(policy.Id)).CurrentVersionId;
        }
        if (addAdditionalHead)
        {
            var original = await _feeHeadRepo.GetAsync(head.FeeHeadId);
            var additionalHead = new FeeHead(Guid.NewGuid(), TestTenantId, original.AcademicYearId,
                original.FeeCategoryId, "Additional fee", original.Module, false, null, original.IncomeCategoryId);
            await _feeHeadRepo.InsertAsync(additionalHead, autoSave: true);
            candidate.FeeHeads.Add(new() { FeeHeadId = additionalHead.Id, Amount = 750m, PaymentTermId = head.PaymentTermId, PaymentTermVersionId = head.PaymentTermVersionId });
        }
        if (transportHead)
        {
            var feeHead = await _feeHeadRepo.GetAsync(head.FeeHeadId);
            feeHead.Update(feeHead.FeeCategoryId, feeHead.Name, FeeHeadModule.Transport, feeHead.IsConcessionApplied,
                feeHead.Description, feeHead.IncomeCategoryId);
            await _feeHeadRepo.UpdateAsync(feeHead, autoSave: true);
        }
        var draft = await _feeStructures.CreateAsync(metadataId, new() { StandardId = standardId, StandardFeeStructures = candidate });
        draft.FeeHeads.Single(x => x.FeeHeadId == head.FeeHeadId).IsVariable.ShouldBe(variable);
        draft.FeeHeads.Single(x => x.FeeHeadId == head.FeeHeadId).Amount.ShouldBe(variable
            ? null : configuredMonthlyRate.HasValue ? decimal.Ceiling(configuredMonthlyRate.Value) * 12 : decimal.Ceiling(fixedAmount));
        var structure = await _feeStructures.PublishAsync(draft.Id, new() { ConcurrencyStamp = draft.ConcurrencyStamp });
        var metadata = await _metadataRepo.GetAsync(metadataId);
        var standard = await _standardRepo.GetAsync(standardId);
        var student = new Student(Guid.NewGuid(), TestTenantId, "Variable", null, "Student", metadata.AcademicYearId!.Value,
            metadata.AcademicBoardId!.Value, metadata.AcademicMediumId!.Value, standard.EducationMediumStageId, standardId, status: StudentLifeCycleStatusEnum.Enrolled);
        await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student, autoSave: true);
        return (new() { StudentId = student.Id, AcademicYearId = metadata.AcademicYearId.Value, StandardFeeStructureId = structure.Id }, head.FeeHeadId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Monthly_Rate_Produces_The_Entered_Amount_For_Each_Full_Month(bool variable)
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(variable, false,
            monthlyTerm: true, configuredMonthlyRate: variable ? null : 5000m);
        if (variable)
            input.VariableFeeHeads.Add(new() { FeeHeadId = headId, Amount = 5000m, IsMonthlyRate = true });
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        var preview = await service.PreviewAsync(input);
        preview.Heads.Single().AmountBasis.ShouldBe("MonthlyRate");
        preview.Lines.Count.ShouldBe(12);
        preview.Lines.ShouldAllBe(line => line.ProratedAmount == 5000m);
        preview.ProratedTotal.ShouldBe(60000m);
        input.PreviewToken = preview.PreviewToken;
        await service.AssignAsync(input);
        var dues = await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(x => x.StudentId == input.StudentId);
        dues.Count.ShouldBe(12);
        dues.ShouldAllBe(due => due.OriginalAmount == 5000m);
    }

    [Theory]
    [InlineData(null, 5000)]
    [InlineData("HalfCharge", 2500)]
    [InlineData("NoCharge", 0)]
    public async Task Monthly_Optional_Fee_Uses_Admission_Joining_Date_And_Matches_Finance_Dues(
        string? afterCutoffAction, int joiningMonthAmount)
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(true, true, monthlyTerm: true, admissionCutoffAction: afterCutoffAction);
        var student = await GetRequiredService<IRepository<Student, Guid>>().GetAsync(input.StudentId);
        var structure = await GetRequiredService<IRepository<FeeStructure, Guid>>().GetAsync(input.StandardFeeStructureId);
        var joined = new DateTime(2025, 10, 16);
        var monthlyFee = new VariableFeeHeadAmountDto { FeeHeadId = headId, Amount = 5000m, IsMonthlyRate = true };
        var source = new ShikshaMitra.Finance.Fees.Collections.AdmissionFinanceContext(
            Guid.NewGuid(), Guid.NewGuid(), input.AcademicYearId, student.AcademicBoardId!.Value,
            student.AcademicMediumId, student.AcademicMediumStageId!.Value, student.StandardId!.Value,
            null, student.Id, "Monthly Student", "MONTHLY-APP", "Class", "revision",
            structure.Id, structure.RevisionNumber, [headId], true, null, student.Id, joined);
        var service = GetRequiredService<StudentFeeStructureAppService>();
        var prepared = await WithUnitOfWorkAsync(() => service.PrepareAdmissionAsync(source, Guid.NewGuid(), [monthlyFee]));

        prepared.Preview.Heads.Single().ServicePeriod!.StartDate.ShouldBe(joined);
        prepared.Preview.FullYearTotal.ShouldBe(60000m);
        prepared.Preview.ProratedTotal.ShouldBe(25000m + joiningMonthAmount);
        prepared.Dues.Count.ShouldBe(6);
        prepared.Dues[0].OriginalAmount.ShouldBe((decimal)joiningMonthAmount);
        prepared.Dues.Skip(1).ShouldAllBe(due => due.OriginalAmount == 5000m);

        input.SelectedOptionalFeeHeadIds = [headId];
        input.VariableFeeHeads = [monthlyFee];
        input.ServicePeriods = [new() { FeeHeadId = headId, Source = "ManualOverride",
            StartDate = joined, EndDate = prepared.Preview.Heads.Single().ServicePeriod!.EndDate }];
        var finance = GetRequiredService<IStudentFeeStructureAppService>();
        var preview = await finance.PreviewAsync(input);
        preview.FullYearTotal.ShouldBe(prepared.Preview.FullYearTotal);
        preview.ProratedTotal.ShouldBe(prepared.Preview.ProratedTotal);
        input.PreviewToken = preview.PreviewToken;
        await finance.AssignAsync(input);
        var dues = await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(x => x.StudentId == input.StudentId);
        dues.OrderBy(due => due.InstallmentSequence).Select(due => due.OriginalAmount)
            .ShouldBe(prepared.Dues.Select(due => due.OriginalAmount));
    }

    [Fact]
    public async Task Annual_Fee_Keeps_Equal_Monthly_Amounts_And_Charges_Only_Half_The_Joining_Month()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(false, false, fixedAmount: 120000m,
            monthlyTerm: true, admissionCutoffAction: "HalfCharge");
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        var full = await service.PreviewAsync(input);
        full.ProratedTotal.ShouldBe(120000m);
        full.Lines.Count.ShouldBe(12);
        full.Lines.ShouldAllBe(line => line.ProratedAmount == 10000m);

        input.ServicePeriods = [new() { FeeHeadId = headId, Source = "ManualOverride",
            StartDate = new(2025, 10, 16), EndDate = new(2026, 3, 31) }];
        var late = await service.PreviewAsync(input);
        late.FullYearTotal.ShouldBe(120000m);
        late.ProratedTotal.ShouldBe(55000m);
        late.Lines.Select(line => line.ProratedAmount).ShouldBe([5000m, 10000m, 10000m, 10000m, 10000m, 10000m]);
        late.Lines.Select(line => line.DueDate).ShouldBe(full.Lines.Skip(6).Select(line => line.DueDate));

        input.ServicePeriods.Single().EndDate = new(2025, 11, 30);
        var shortened = await service.PreviewAsync(input);
        shortened.ProratedTotal.ShouldBe(15000m);
        shortened.Lines.Select(line => line.ProratedAmount).ShouldBe([5000m, 10000m]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Annual_Fee_Uses_The_Board_Year_When_It_Differs_From_The_School_Year(bool legacy)
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, _) = await VariableAssignmentAsync(false, false, fixedAmount: 120000m,
            monthlyTerm: true, admissionCutoffAction: "HalfCharge");
        var student = await GetRequiredService<IRepository<Student, Guid>>().GetAsync(input.StudentId);
        var boardRepo = GetRequiredService<IRepository<EducationBoard, Guid>>();
        var start = new DateTime(2025, 5, 1);
        var end = new DateTime(2026, 2, 28);
        await WithUnitOfWorkAsync(async () =>
        {
            var board = await boardRepo.GetAsync(student.AcademicBoardId!.Value);
            if (legacy)
                board.SetDates(DateTime.SpecifyKind(start.AddMinutes(-330), DateTimeKind.Utc),
                    DateTime.SpecifyKind(end.AddMinutes(-330), DateTimeKind.Utc));
            else
                await GetRequiredService<EducationBoardManager>().UpdateAsync(board, board.Type, start, end, board.CustomName);
            await boardRepo.UpdateAsync(board, autoSave: true);
        });

        input.ChargePeriodSource = "BoardAcademicYear";
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        var full = await service.PreviewAsync(input);
        full.Heads.Single().ServicePeriod!.StartDate.ShouldBe(start);
        full.Heads.Single().ServicePeriod!.EndDate.ShouldBe(end);
        full.ProratedTotal.ShouldBe(120000m);

        var admission = new ShikshaMitra.Finance.Fees.Collections.AdmissionFinanceContext(
            Guid.NewGuid(), Guid.NewGuid(), input.AcademicYearId, student.AcademicBoardId.Value,
            student.AcademicMediumId, student.AcademicMediumStageId!.Value, student.StandardId!.Value,
            null, student.Id, "Board Student", "BOARD-APP", "Class", "revision", input.StandardFeeStructureId,
            1, [], true, null, student.Id, new DateTime(2025, 10, 16));
        var late = await WithUnitOfWorkAsync(() => GetRequiredService<StudentFeeStructureAppService>()
            .PrepareAdmissionAsync(admission, Guid.NewGuid(), []));
        late.Preview.FullYearTotal.ShouldBe(120000m);
        late.Preview.ProratedTotal.ShouldBe(54000m);
    }

    [Fact]
    public async Task Monthly_Variable_Amount_Is_Prorated_And_Billed_On_The_Published_Term()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(true, false, admissionCutoffAction: "HalfCharge", applyOnEarlyWithdrawal: true);
        input.VariableFeeHeads = [new() { FeeHeadId = headId, Amount = 5000m, IsMonthlyRate = true }];
        input.ServicePeriods = [new() { FeeHeadId = headId, Source = "ManualOverride",
            StartDate = new(2025, 10, 16), EndDate = new(2026, 3, 31) }];
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        var preview = await service.PreviewAsync(input);
        preview.FullYearTotal.ShouldBe(60000m);
        preview.ProratedTotal.ShouldBe(27500m);
        var line = preview.Lines.ShouldHaveSingleItem();
        line.DueDate!.Value.Date.ShouldBe(new DateTime(2025, 10, 10));

        input.PreviewToken = preview.PreviewToken;
        await service.AssignAsync(input);
        var due = (await GetRequiredService<IRepository<DueFee, Guid>>()
            .GetListAsync(row => row.StudentId == input.StudentId)).ShouldHaveSingleItem();
        due.OriginalAmount.ShouldBe(line.ProratedAmount);
        due.DueDate.ShouldBe(line.DueDate);
        due.PaymentTermVersionId.ShouldBe(line.PaymentTermVersionId);

        var withdrawal = await WithUnitOfWorkAsync(() => GetRequiredService<WithdrawalProrationService>()
            .PreviewAsync(input.StudentId, input.AcademicYearId, new DateTime(2025, 12, 31)));
        withdrawal.Lines.Single().Credit.ShouldBe(15000m);
    }

    [Fact]
    public void Monthly_Rate_Applies_The_Cutoff_Only_To_The_Partial_Month()
    {
        var calculator = new ProrationPolicyCalculationService();
        var rule = new ProrationPolicyRuleSnapshot(Guid.NewGuid(), ProrationRuleType.MonthlyCutoff,
            ProrationRoundingMode.Currency, 10, ProrationAfterCutoffAction.HalfCharge);
        var start = new DateTime(2025, 4, 16);
        var end = new DateTime(2025, 5, 31);
        MonthlyFeePricing.Calculate(calculator, rule, 5000m, new(2025, 4, 1), new(2025, 4, 30), start, end)
            .ProratedAmount.ShouldBe(2500m);
        MonthlyFeePricing.Calculate(calculator, rule, 5000m, new(2025, 5, 1), end, start, end)
            .ProratedAmount.ShouldBe(5000m);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Assignment_Four_Pricing_Conditions_Create_Only_Selected_Dues(bool variable, bool optional, bool selected)
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(variable, optional);
        var included = !optional || selected;
        if (selected) input.SelectedOptionalFeeHeadIds.Add(headId);
        if (variable && included) input.VariableFeeHeads.Add(new() { FeeHeadId = headId, Amount = 1234.01m });
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        if (!included)
        {
            (await Should.ThrowAsync<BusinessException>(() => service.PreviewAsync(input))).Code.ShouldBe(AssignmentErrorCodes.InvalidInput);
            await Should.ThrowAsync<BusinessException>(() => service.AssignAsync(input));
            (await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(x => x.StudentId == input.StudentId)).ShouldBeEmpty();
            (await GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetListAsync(x => x.StudentId == input.StudentId)).ShouldBeEmpty();
            return;
        }
        var preview = await service.PreviewAsync(input);
        preview.Heads.Single().Included.ShouldBe(included);
        preview.Heads.Single().ConfiguredAmount.ShouldBe(variable ? null : 1001m);
        preview.Heads.Single().EffectiveAmount.ShouldBe(included ? variable ? 1234.01m : 1001m : null);
        preview.ProratedTotal.ShouldBe(included ? variable ? 1235m : 1001m : 0m);
        input.PreviewToken = preview.PreviewToken;
        var result = await service.AssignAsync(input);
        result.AssignmentId.ShouldNotBe(Guid.Empty);
        var dues = await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(x => x.StudentId == input.StudentId);
        dues.Count.ShouldBe(included ? 2 : 0);
        dues.ShouldAllBe(x => x.OriginalAmount == decimal.Truncate(x.OriginalAmount));
        dues.Sum(x => x.OriginalAmount).ShouldBe(preview.ProratedTotal);
        (await service.AssignAsync(input)).Outcome.ShouldBe("AlreadyAssigned");
        (await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(x => x.StudentId == input.StudentId)).Count.ShouldBe(dues.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Included_Variable_Head_Without_Amount_Cannot_Preview_Or_Write(bool optional)
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(true, optional);
        if (optional) input.SelectedOptionalFeeHeadIds.Add(headId);
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        (await Should.ThrowAsync<BusinessException>(() => service.PreviewAsync(input))).Code.ShouldBe(AssignmentErrorCodes.VariableAmountRequired);
        (await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(x => x.StudentId == input.StudentId)).ShouldBeEmpty();
        (await GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetListAsync(x => x.StudentId == input.StudentId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Variable_Amount_Rejects_Stale_Preview_And_Records_Explicit_Zero_Reason()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(true, false);
        var service = GetRequiredService<IStudentFeeStructureAppService>();
        input.VariableFeeHeads.Add(new() { FeeHeadId = headId, Amount = 100m });
        input.PreviewToken = (await service.PreviewAsync(input)).PreviewToken;
        input.VariableFeeHeads[0].Amount = 200m;
        (await Should.ThrowAsync<BusinessException>(() => service.AssignAsync(input))).Code.ShouldBe(AssignmentErrorCodes.StalePreview);
        input.VariableFeeHeads[0].Amount = 0;
        (await Should.ThrowAsync<BusinessException>(() => service.PreviewAsync(input))).Code.ShouldBe(AssignmentErrorCodes.InvalidInput);
        input.VariableFeeHeads[0].ZeroAmountReason = "Approved scholarship";
        var preview = await service.PreviewAsync(input);
        preview.ProratedTotal.ShouldBe(0m);
        preview.Heads.Single().ZeroAmountReason.ShouldBe("Approved scholarship");
        input.PreviewToken = preview.PreviewToken;
        (await service.AssignAsync(input)).Assignment.Heads.Single().ZeroAmountReason.ShouldBe("Approved scholarship");
    }

    [Fact]
    public async Task Variable_Amounts_For_Skipped_Or_Fixed_Heads_Are_Rejected()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (input, headId) = await VariableAssignmentAsync(true, true);
        input.VariableFeeHeads.Add(new() { FeeHeadId = headId, Amount = 100m });
        (await Should.ThrowAsync<BusinessException>(() => GetRequiredService<IStudentFeeStructureAppService>().PreviewAsync(input))).Code.ShouldBe(AssignmentErrorCodes.InvalidInput);
        input.VariableFeeHeads[0].FeeHeadId = Guid.NewGuid();
        (await Should.ThrowAsync<BusinessException>(() => GetRequiredService<IStudentFeeStructureAppService>().PreviewAsync(input))).Code.ShouldBe(AssignmentErrorCodes.InvalidInput);
    }
}
