using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService_CollectionPolicy_Tests
{
    [Fact]
    public async Task Class_Default_Is_Always_An_Eligible_Publication_And_Can_Be_Replaced()
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var (year, standard, metadata, _) = await SeedStandardAsync();
        var scope = await _metadataRepo.GetAsync(metadata);
        var stageId = (await _standardRepo.GetAsync(standard)).EducationMediumStageId;
        var otherClass = new Standard(Guid.NewGuid(), TestTenantId, "Standard II", 6, stageId, null);
        await _standardRepo.InsertAsync(otherClass, autoSave: true);
        var student = new Student(Guid.NewGuid(), TestTenantId, "Fee", null, "Student", year,
            scope.AcademicBoardId!.Value, scope.AcademicMediumId!.Value, stageId, standard,
            status: StudentLifeCycleStatusEnum.Enrolled);
        await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student, autoSave: true);
        var first = new FeeStructure(Guid.NewGuid(), TestTenantId, metadata, standard, "General fees");
        var second = new FeeStructure(Guid.NewGuid(), TestTenantId, metadata, standard, "Other fees");
        var draft = new FeeStructure(Guid.NewGuid(), TestTenantId, metadata, standard, "Draft fees");
        var other = new FeeStructure(Guid.NewGuid(), TestTenantId, metadata, otherClass.Id, "Other class fees");
        first.Lock();
        second.Lock();
        other.Lock();
        await GetRequiredService<IRepository<FeeStructure, Guid>>()
            .InsertManyAsync([first, second, draft, other], autoSave: true);

        var initial = await _feeStructures.GetSummariesAsync(standard);
        var initialDefault = initial.First(row => row.Status == FeeStructureStatus.Locked).Id;
        initial.Single(row => row.IsClassDefault).Id.ShouldBe(initialDefault);
        var otherPublished = initialDefault == first.Id ? second.Id : first.Id;
        var assignment = GetRequiredService<IStudentFeeStructureAppService>();
        (await assignment.GetCandidatesAsync(student.Id, year)).Single(row => row.IsClassDefault).Id
            .ShouldBe(initialDefault);
        var initialStamps = initial.ToDictionary(row => row.Id, row => row.ConcurrencyStamp);
        var scopeError = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.SetClassDefaultAsync(standard, new() { StructureId = other.Id, ExpectedStructureId = initialDefault }));
        scopeError.Code.ShouldBe(FeeStructureErrorCodes.ScopeMismatch);
        var draftError = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.SetClassDefaultAsync(standard, new() { StructureId = draft.Id, ExpectedStructureId = initialDefault }));
        draftError.Code.ShouldBe(FeeStructureErrorCodes.DefaultRequiresPublication);

        await _feeStructures.SetClassDefaultAsync(standard, new() { StructureId = initialDefault, ExpectedStructureId = null });
        var stale = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.SetClassDefaultAsync(standard, new() { StructureId = otherPublished, ExpectedStructureId = null }));
        stale.Code.ShouldBe(FeeStructureErrorCodes.ConcurrencyConflict);

        await _feeStructures.SetClassDefaultAsync(standard, new() { StructureId = otherPublished, ExpectedStructureId = initialDefault });
        var summaries = await _feeStructures.GetSummariesAsync(standard);
        summaries.Single(row => row.IsClassDefault).Id.ShouldBe(otherPublished);
        summaries.Single(row => row.Id == first.Id).ConcurrencyStamp.ShouldBe(initialStamps[first.Id]);
        summaries.Single(row => row.Id == second.Id).ConcurrencyStamp.ShouldBe(initialStamps[second.Id]);
        var candidates = await assignment.GetCandidatesAsync(student.Id, year);
        candidates.Count.ShouldBe(2);
        candidates.Single(row => row.IsClassDefault).Id.ShouldBe(otherPublished);

        var clear = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.SetClassDefaultAsync(standard, new() { StructureId = null, ExpectedStructureId = otherPublished }));
        clear.Code.ShouldBe(FeeStructureErrorCodes.ClassDefaultRequired);
        (await _feeStructures.GetSummariesAsync(standard)).Single(row => row.IsClassDefault).Id.ShouldBe(otherPublished);
    }

    [Fact]
    public async Task Publishing_A_Same_Name_Revision_Replaces_Its_Parent_As_Class_Default()
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var original = await _feeStructures.PublishAsync(draft.Id, new() { ConcurrencyStamp = draft.ConcurrencyStamp });
        var revision = await _feeStructures.CreateRevisionAsync(original.Id, new() { ConcurrencyStamp = original.ConcurrencyStamp });
        var edit = AsRequest(revision);
        edit.Name = original.Name;
        edit.FeeHeads[0].Amount += 100;

        var saved = await _feeStructures.UpdateAsync(revision.Id, edit);
        (await _feeStructures.GetSummariesAsync(standard)).Single(row => row.IsClassDefault).Id.ShouldBe(original.Id);
        var published = await _feeStructures.PublishAsync(saved.Id, new() { ConcurrencyStamp = saved.ConcurrencyStamp });

        published.Name.ShouldBe(original.Name);
        var defaultSummary = (await _feeStructures.GetSummariesAsync(standard)).Single(row => row.IsClassDefault);
        defaultSummary.Id.ShouldBe(published.Id);
        defaultSummary.RevisionRootId.ShouldBe(original.RevisionRootId);
        defaultSummary.RevisionNumber.ShouldBe(published.RevisionNumber);
        (await Should.ThrowAsync<BusinessException>(() => _feeStructures.SetClassDefaultAsync(standard,
            new() { StructureId = original.Id, ExpectedStructureId = published.Id })))
            .Code.ShouldBe(FeeStructureErrorCodes.DefaultRequiresPublication);
        (await GetRequiredService<IRepository<FeeStructure, Guid>>().GetAsync(original.Id)).FeeStructureDetails.Single().Amount.ShouldBe(original.FeeHeads.Single().Amount);
    }

    [Fact]
    public async Task First_Publication_Becomes_The_Default_Even_When_An_Older_Draft_Is_Published_Later()
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var older = await _feeStructures.CreateAsync(metadata, new()
        {
            StandardId = standard, StandardFeeStructures = candidate
        });
        candidate.Name = "First publication";
        var newer = await _feeStructures.CreateAsync(metadata, new()
        {
            StandardId = standard, StandardFeeStructures = candidate
        });
        (await _feeStructures.GetSummariesAsync(standard)).ShouldAllBe(row => !row.IsClassDefault);

        await _feeStructures.PublishAsync(newer.Id, new() { ConcurrencyStamp = newer.ConcurrencyStamp });
        (await _feeStructures.GetSummariesAsync(standard)).Single(row => row.IsClassDefault).Id.ShouldBe(newer.Id);

        await _feeStructures.PublishAsync(older.Id, new() { ConcurrencyStamp = older.ConcurrencyStamp });
        (await _feeStructures.GetSummariesAsync(standard)).Single(row => row.IsClassDefault).Id.ShouldBe(newer.Id);
    }
}
