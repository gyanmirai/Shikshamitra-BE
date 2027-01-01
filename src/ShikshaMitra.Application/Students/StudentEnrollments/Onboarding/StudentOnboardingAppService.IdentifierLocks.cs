using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Uow;
using System.Text.Json;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
    private static string IdentifierGroupLockKey(Guid yearId, string type) => $"IdentifierGroupLocked:{yearId:N}:{type}";
    internal static bool IsIdentifierGroupLocked(ExtraPropertyDictionary properties, Guid yearId, string type) =>
        properties.TryGetValue(IdentifierGroupLockKey(yearId, type), out var value) &&
        bool.TryParse(value?.ToString(), out var locked) && locked;

    private async Task<bool> IsDivisionIdentifierGroupLockedAsync(Guid? divisionId, Guid yearId, string type)
    {
        if (!divisionId.HasValue) return false;
        var division = await divisionRepository.FindAsync(divisionId.Value);
        return division != null && IsIdentifierGroupLocked(division.ExtraProperties, yearId, type);
    }

	[Authorize(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateIdentifier)]
	public async Task SetIdentifierLockAsync(SetStudentIdentifierLockDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Add);
		if (input.IdentifierType is not ("gr" or "roll") || input.DivisionId == Guid.Empty || input.AcademicYearId == Guid.Empty)
			throw OnboardingRuleConfiguration.Invalid("Select a division and identifier type.");
		if (!CurrentUser.Id.HasValue) throw new AbpAuthorizationException();
		if (!input.IsLocked)
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Repair);
			if (!(await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value)).IsAdmin) throw new AbpAuthorizationException();
			if (string.IsNullOrWhiteSpace(input.Reason)) throw new BusinessException(StudentOnboardingErrorCodes.WaiverReasonRequired);
		}
		using var work = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		var cases = await caseRepository.GetListAsync(c => c.AcademicYearId == input.AcademicYearId && c.DivisionId == input.DivisionId && c.Status != StudentOnboardingStatus.Cancelled);
		var access = LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.StudentScopeAccessService>();
        await access.EnsureCanAccessDivisionAsync(input.DivisionId, nameof(SetIdentifierLockAsync));
        var division = await divisionRepository.GetAsync(input.DivisionId);
        var standard = await standardRepository.GetAsync(division.StandardId);
        var stage = await mediumStageRepository.GetAsync(standard.EducationMediumStageId);
        var medium = await mediumRepository.GetAsync(stage.EducationMediumId);
        var board = await boardRepository.GetAsync(medium.EducationBoardId);
        if (board.AcademicYearId != input.AcademicYearId) throw OnboardingRuleConfiguration.Invalid("The division must belong to the selected academic year.");
        division.ExtraProperties[IdentifierGroupLockKey(input.AcademicYearId, input.IdentifierType)] = input.IsLocked;
        division.ExtraProperties[$"{IdentifierGroupLockKey(input.AcademicYearId, input.IdentifierType)}:Audit"] = JsonSerializer.Serialize(new
        { isLocked = input.IsLocked, changedBy = CurrentUser.Id, changedAt = Clock.Now, reason = input.Reason });
        await divisionRepository.UpdateAsync(division, false);
		var caseStudentIds = cases.Select(item => item.StudentId).Distinct().ToArray();
		var caseStudents = (await studentRepository.GetListAsync(s => Enumerable.Contains(caseStudentIds, s.Id), includeDetails: true)).ToDictionary(s => s.Id);
		foreach (var item in cases)
			if (!caseStudents.ContainsKey(item.StudentId)) throw new EntityNotFoundException(typeof(Student), item.StudentId);

		// Completed cases from a previous placement belong to the current Records group.
		var eligibleCases = cases.Where(item => !item.StudentEnrollmentId.HasValue ||
			(caseStudents[item.StudentId].AcademicYearId == input.AcademicYearId &&
			 caseStudents[item.StudentId].DivisionId == input.DivisionId)).ToList();
		if (eligibleCases.Count > 0)
		{
			var ids = eligibleCases.Select(item => item.Id).ToArray();
			var scopedIds = (await AsyncExecuter.ToListAsync((await GetScopedCasesAsync())
				.Where(item => Enumerable.Contains(ids, item.Id)).Select(item => item.Id))).ToHashSet();
			foreach (var item in eligibleCases)
				if (!scopedIds.Contains(item.Id)) throw new EntityNotFoundException(typeof(StudentOnboardingCase), item.Id);
		}
		foreach (var item in eligibleCases)
		{
			var student = caseStudents[item.StudentId];
			if (!item.HasCampusSnapshot)
			{
				var offering = await offeringRepository.FindAsync(item.OfferingId);
				item.UseLegacyCampusId(offering?.CampusId);
			}
			await EnsureCaseRequirementsAsync(item);
			item.SetIdentifierLocked(input.IdentifierType, input.IsLocked); await caseRepository.UpdateAsync(item, false);
			if (input.IdentifierType == "roll") student.SetRollNumberLocked(input.AcademicYearId, input.DivisionId, input.IsLocked);
			else student.SetIdentifierLocked(input.IdentifierType, input.IsLocked);
			await studentRepository.UpdateAsync(student, false);
			await AddEventAsync(item.Id, input.IsLocked ? "IdentifierLocked" : "IdentifierUnlocked", $"{input.IdentifierType} number {(input.IsLocked ? "locked" : "unlocked")} for division group. {input.Reason}");
		}
		// Include active Records students in the selected group. Identifiers are locked, never placement.
		var groupStudents = await studentRepository.GetListAsync(s => s.AcademicYearId == input.AcademicYearId && s.DivisionId == input.DivisionId);
		await access.EnsureCanAccessLoadedStudentsAsync(groupStudents, nameof(SetIdentifierLockAsync));
		foreach (var student in groupStudents)
		{
			if (input.IdentifierType == "roll") student.SetRollNumberLocked(input.AcademicYearId, input.DivisionId, input.IsLocked);
			else student.SetIdentifierLocked(input.IdentifierType, input.IsLocked);
			await studentRepository.UpdateAsync(student, false);
		}
		await CurrentUnitOfWork!.SaveChangesAsync(); await work.CompleteAsync();
	}
}
