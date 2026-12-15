using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using StudentsPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal static class AdmissionSettingKind
{
	public const string Cycle = "cycle";
	public const string Form = "form";
	public const string Workflow = "workflow";
	public const string Offering = "offering";
	public const string PublicLink = "public-link";
	public const string Slot = "assessment-slot";

	public static (string Label, string View, string Delete) Get(string kind) => kind switch
	{
		Cycle => ("Admission period", StudentsPermissions.Admissions.View, StudentsPermissions.Admissions.Delete),
		Form => ("Admission form", StudentsPermissions.AdmissionForms.View, StudentsPermissions.AdmissionForms.Delete),
		Workflow => ("Admission stage", StudentsPermissions.AdmissionWorkflows.View, StudentsPermissions.AdmissionWorkflows.Delete),
		Offering => ("Admission offering", StudentsPermissions.AdmissionOfferings.View, StudentsPermissions.AdmissionOfferings.Delete),
		PublicLink => ("Public inquiry link", StudentsPermissions.AdmissionOfferings.View, StudentsPermissions.AdmissionOfferings.Delete),
		Slot => ("Assessment slot", StudentsPermissions.AdmissionAssessments.View, StudentsPermissions.AdmissionAssessments.Delete),
		_ => throw new EntityNotFoundException("Admission setting")
	};
}

internal sealed record AdmissionDeletionTarget(string Kind, Guid Id, string Name, string Stamp, IEntity<Guid> Entity)
{
	public string Label => AdmissionSettingKind.Get(Kind).Label;
	public AdmissionSettingsDeletionTargetDto ToDto() => new(Id, Kind, Name, Label, Stamp);
}

[RemoteService(false)]
public class AdmissionSettingsDeletionAccess(StudentScopeAccessService studentScope,
	AdmissionApplicationScopeAccessService applicationScope, AdmissionSettingsDeletionDependencies dependencies)
	: ApplicationService, ITransientDependency
{
	internal async Task AuthorizeKindAsync(string kind, bool requireView)
	{
		var permission = AdmissionSettingKind.Get(kind);
		await AuthorizationService.CheckAsync(permission.Delete);
		if (requireView) await AuthorizationService.CheckAsync(permission.View);
	}

	internal async Task AuthorizeTargetAsync(AdmissionDeletionTarget target)
	{
		if (target.Entity is AdmissionAssessmentSlotTemplate && !CurrentTenant.Id.HasValue)
			throw AdmissionAssessmentSchedulingService.Invalid("Choose a school before managing assessment slots.");
		if (!await HasScopeAsync(target))
		{
			if (target.Entity is AdmissionCycle) throw new BusinessException(UserScopeErrorCodes.AccessDenied);
			throw new EntityNotFoundException(target.Entity.GetType(), target.Id);
		}
	}

	internal async Task<(bool CanView, bool CanDelete)> GetDependencyAccessAsync(AdmissionDeletionTarget target)
	{
		var permission = AdmissionSettingKind.Get(target.Kind);
		if (!await AuthorizationService.IsGrantedAsync(permission.View) || !await HasScopeAsync(target)) return (false, false);
		return (true, await AuthorizationService.IsGrantedAsync(permission.Delete));
	}

	internal async Task<Dictionary<Guid, AdmissionSettingsDeletionContextDto>> GetVisiblePeriodContextsAsync(Guid[] ids)
	{
		if (ids.Length == 0 || !await AuthorizationService.IsGrantedAsync(StudentsPermissions.Admissions.View)) return [];
		var scope = await studentScope.GetCurrentUserAcademicYearScopeAsync();
		var periods = await dependencies.FindPeriodsAsync(ids);
		return periods.Where(period => scope.HasAllAcademicYears || scope.AcademicYearIds.Contains(period.AcademicYearId))
			.ToDictionary(period => period.Id, period => new AdmissionSettingsDeletionContextDto("Admission period", period.Name));
	}

	private async Task<bool> HasScopeAsync(AdmissionDeletionTarget target) => target.Entity switch
	{
		AdmissionCycle cycle => await studentScope.CurrentUserHasAcademicYearWideScopeAsync(cycle.AcademicYearId),
		AdmissionOffering offering => await AsyncExecuter.AnyAsync((await applicationScope.GetScopedOfferingsAsync())
			.Where(item => item.Id == offering.Id)),
		AdmissionPublicInquiryLink link => await HasPublicLinkScopeAsync(link.AdmissionCycleId),
		AdmissionAssessmentSlotTemplate => CurrentTenant.Id.HasValue,
		_ => true
	};

	private async Task<bool> HasPublicLinkScopeAsync(Guid cycleId)
	{
		var academicYearId = await dependencies.FindAcademicYearAsync(cycleId);
		return academicYearId.HasValue && await studentScope.CurrentUserHasAcademicYearWideScopeAsync(academicYearId.Value);
	}
}
