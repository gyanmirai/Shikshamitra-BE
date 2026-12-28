using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService_CollectionPolicy_Tests
{
    [Fact]
    public async Task Published_Setup_Adoption_Advances_New_Assignments_And_Keeps_Existing_Assignments_Pinned()
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var first = await ReadyAssignmentAsync();
        var assignmentService = GetRequiredService<IStudentFeeStructureAppService>();
        first.PreviewToken = (await assignmentService.PreviewAsync(first)).PreviewToken;
        var assigned = await assignmentService.AssignAsync(first);
        var dueRepository = GetRequiredService<IRepository<DueFee, Guid>>();
        var originalDues = (await dueRepository.GetListAsync(row => row.StudentId == first.StudentId))
            .OrderBy(row => row.Id).Select(row => (row.Id, row.OriginalAmount)).ToList();
        originalDues.ShouldNotBeEmpty();

        var structureRepository = GetRequiredService<IRepository<FeeStructure, Guid>>();
        var source = await structureRepository.GetAsync(first.StandardFeeStructureId);
        var sourceStamp = source.ConcurrencyStamp;
        await _feeStructures.SetClassDefaultAsync(source.StandardId, new() { StructureId = source.Id });
        var manual = await _feeStructures.CreateRevisionAsync(source.Id, new() { ConcurrencyStamp = sourceStamp });
        var saved = await _feeStructures.PatchAsync(manual.Id, Patch(manual.ConcurrencyStamp, new
        {
            name = "An independent publication",
            feeHeads = new { update = new[] { new { lineId = manual.FeeHeads.Single().Id, amount = 500m } } }
        }));
        var independent = await _feeStructures.PublishAsync(saved.Id, new() { ConcurrencyStamp = saved.ConcurrencyStamp });
        // Publishing a revision of the class default selects that revision, so choose the source again before replacing it.
        await _feeStructures.SetClassDefaultAsync(source.StandardId,
            new() { StructureId = source.Id, ExpectedStructureId = independent.Id });

        var metadata = await _metadataRepo.GetAsync(source.FeeStructureMetadataId);
        var standard = await _standardRepo.GetAsync(source.StandardId);
        var nextStudent = new Student(Guid.NewGuid(), TestTenantId, "Next", null, "Student", first.AcademicYearId,
            metadata.AcademicBoardId!.Value, metadata.AcademicMediumId!.Value, standard.EducationMediumStageId,
            standard.Id, status: StudentLifeCycleStatusEnum.Enrolled);
        await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(nextStudent, autoSave: true);
        var next = new AssignStudentFeeStructureDto
        {
            StudentId = nextStudent.Id, AcademicYearId = first.AcademicYearId, StandardFeeStructureId = source.Id
        };
        next.PreviewToken = (await assignmentService.PreviewAsync(next)).PreviewToken;

        var collection = await _collectionPolicies.GetAsync(source.CollectionPolicyId!.Value);
        await _collectionPolicies.UpdateAsync(collection.Id, new CreateUpdateCollectionPolicyDto
        {
            AcademicYearId = first.AcademicYearId, PolicyName = collection.PolicyName, PolicyCode = collection.PolicyCode,
            Status = "Active", IsDefault = collection.IsDefault, ChangeReason = "Enable online collection",
            AllowOnlineCollection = true
        });
        var versionId = (await _collectionPolicies.GetAsync(collection.Id)).CurrentVersionId!.Value;
        var publisher = GetRequiredService<FeeStructureAppService>();
        using (var unitOfWork = GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
        {
            await publisher.ApplyPublishedVersionUseAsync(source.Id, candidate => candidate.CollectionPolicyVersionId = versionId, "Enable online collection");
            await unitOfWork.CompleteAsync();
        }

        var structures = (await _feeStructures.GetByStandardAsync(source.StandardId)).StandardFeeStructures;
        var historical = structures.Single(row => row.Id == source.Id);
        var replacement = structures.Single(row => row.Id != independent.Id && row.PreviousRevisionId == source.Id);
        historical.ConcurrencyStamp.ShouldBe(sourceStamp);
        historical.CollectionPolicyVersionId.ShouldBe(collection.CurrentVersionId);
        replacement.Status.ShouldBe(FeeStructureStatus.Locked);
        replacement.RevisionNumber.ShouldBe(3);
        replacement.PreviousRevisionId.ShouldBe(source.Id);
        replacement.CollectionPolicyVersionId.ShouldBe(versionId);
        replacement.FeeHeads.Single().PaymentTermVersionId.ShouldBe(historical.FeeHeads.Single().PaymentTermVersionId);
        var audit = (await GetRequiredService<IRepository<FinanceAuditEvent, Guid>>()
            .GetListAsync(row => row.EntityId == replacement.Id)).Single();
        audit.Reason.ShouldBe("Enable online collection");
        audit.ContextJson.ShouldNotBeNull().ShouldContain(source.Id.ToString());
        audit.ContextJson.ShouldContain(versionId.ToString());
        var defaultSelection = await GetRequiredService<IRepository<FeeStructureClassDefault, Guid>>().GetAsync(source.StandardId);
        defaultSelection.FeeStructureId.ShouldBe(replacement.Id);
        (await Should.ThrowAsync<BusinessException>(() => _feeStructures.SetClassDefaultAsync(source.StandardId,
            new() { StructureId = source.Id, ExpectedStructureId = replacement.Id }))).Code.ShouldBe(FeeStructureErrorCodes.DefaultRequiresPublication);

        var candidates = await assignmentService.GetCandidatesAsync(nextStudent.Id, first.AcademicYearId);
        candidates.Select(candidate => candidate.Id).Order().ShouldBe(new[] { independent.Id, replacement.Id }.Order());
        candidates.Single(candidate => candidate.IsClassDefault).Id.ShouldBe(replacement.Id);
        await Should.ThrowAsync<BusinessException>(() => assignmentService.AssignAsync(next));
        await Should.ThrowAsync<BusinessException>(() => assignmentService.PreviewAsync(next));
        next.StandardFeeStructureId = replacement.Id;
        next.PreviewToken = (await assignmentService.PreviewAsync(next)).PreviewToken;
        var newAssignment = await assignmentService.AssignAsync(next);

        var assignments = GetRequiredService<IRepository<StudentFeeStructure, Guid>>();
        var oldAssignment = await assignments.GetAsync(assigned.AssignmentId);
        oldAssignment.FeeStructureStandardId.ShouldBe(source.Id);
        oldAssignment.CollectionPolicyVersionId.ShouldBe(collection.CurrentVersionId);
        (await assignments.GetAsync(newAssignment.AssignmentId)).CollectionPolicyVersionId.ShouldBe(versionId);
        (await dueRepository.GetListAsync(row => row.StudentId == first.StudentId))
            .OrderBy(row => row.Id).Select(row => (row.Id, row.OriginalAmount)).ShouldBe(originalDues);
    }
}
