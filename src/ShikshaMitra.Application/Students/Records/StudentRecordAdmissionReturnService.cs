using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

/// <summary>Protects historical return provenance and prevents retired return journeys from activating.</summary>
[RemoteService(false)]
public class StudentRecordAdmissionReturnService(IStudentRepository students,
	IRepository<StudentEnrollment, Guid> enrollments, IRepository<StudentRecordReturnHandoff, Guid> handoffs)
	: ApplicationService, ITransientDependency
{
	public async Task EnsureNoReturnHandoffAsync(AdmissionApplication application)
	{
		if (await handoffs.AnyAsync(x => x.TenantId == CurrentTenant.Id &&
			(x.AdmissionApplicationId == application.Id || application.InquiryId.HasValue && x.AdmissionInquiryId == application.InquiryId)))
			throw new BusinessException("Students:Records:InvalidReturnApplication");
	}

	public async Task ValidateFinalizationAsync(AdmissionApplication application, AdmissionApplicant applicant)
	{
		await EnsureNoReturnHandoffAsync(application);
		if (applicant.ExistingStudentId.HasValue && (await students.GetAsync(applicant.ExistingStudentId.Value)).Status == StudentLifeCycleStatusEnum.Left)
			throw new BusinessException("Students:Records:InvalidReturnApplication");
	}

	public async Task ValidateOnboardingAsync(StudentOnboardingCase item, bool sourceRequired = true)
	{
		var transitionId = ReturnTransitionId(item);
		if (!transitionId.HasValue) return;
		if (sourceRequired || !item.StudentEnrollmentId.HasValue) throw new BusinessException("Students:Records:InvalidReturnApplication");
		var transition = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentRecordTransition, Guid>>().GetAsync(x => x.Id == transitionId && x.TenantId == CurrentTenant.Id);
		var handoff = await GetHandoffAsync(transition);
		if (handoff.AdmissionApplicationId != item.ApplicationId || handoff.StudentId != item.StudentId || handoff.AcademicYearId != item.AcademicYearId || handoff.AdmissionOfferingId != item.OfferingId || transition.TargetStandardId != item.IntendedStandardId)
			throw new BusinessException("Students:Records:InvalidReturnApplication");
		var alreadyApplied = transition.Status == "Applied" && transition.TargetEnrollmentId == item.StudentEnrollmentId;
		var retired = transition.Status == "Cancelled" && transition.ExtraProperties.ContainsKey("LegacyRetirement");
		if ((!alreadyApplied && !retired) || !await enrollments.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.Id == item.StudentEnrollmentId && x.StudentId == item.StudentId && x.AcademicYearId == item.AcademicYearId))
			throw new BusinessException("Students:Records:InvalidReturnApplication");
		if (item.Status != StudentOnboardingStatus.Completed && await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentGuardianAccessReview, Guid>>().AnyAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == item.StudentId && x.Status == "Pending"))
			throw new BusinessException("Students:Records:GuardianAccessReviewRequired");
	}

	public static Guid? ReturnTransitionId(StudentOnboardingCase item) => item.ExtraProperties.TryGetValue("RecordReturnTransitionId", out var raw) && Guid.TryParse(raw?.ToString(), out var id) ? id : null;

	public async Task<StudentRecordReturnHandoff> GetHandoffAsync(StudentRecordTransition transition)
	{
		var handoff = await handoffs.GetAsync(x => x.Id == transition.ReturnHandoffId && x.TenantId == CurrentTenant.Id);
		if (handoff.TransitionId != transition.Id || handoff.StudentId != transition.StudentId) throw new BusinessException("Students:Records:InvalidReturnApplication");
		return handoff;
	}
	public async Task RequireLegacyAuthorityAsync(Guid studentId)
	{
		var overrides = LazyServiceProvider.LazyGetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>();
		var approved = (await overrides.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.Status == "Approved"))
			.SingleOrDefault(x => x.DecidedByUserId.HasValue && x.DecidedByUserId != x.RequestedByUserId) ?? throw new BusinessException("Students:Records:LegacyStudentNotEligible");
		await LazyServiceProvider.LazyGetRequiredService<StudentRecordTransitionAuthorityService>().EnsureRecordedActorPermissionAsync(approved.DecidedByUserId!.Value, ShikshaMitraSubmodulePermissions.Students.Records_Overrides.Approve);
	}
}
