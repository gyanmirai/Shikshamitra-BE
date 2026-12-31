using Localization.Resources.AbpUi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using ShikshaMitra.Localization;
using Volo.Abp.Account;
using Volo.Abp.FeatureManagement;
using Volo.Abp.Identity;
using Volo.Abp.Localization;
using Volo.Abp.Modularity;
using Volo.Abp.PermissionManagement.HttpApi;
using Volo.Abp.SettingManagement;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra;

[DependsOn(
	typeof(ShikshaMitraApplicationContractsModule),
	typeof(AbpAccountHttpApiModule),
	typeof(AbpIdentityHttpApiModule),
	typeof(AbpPermissionManagementHttpApiModule),
	typeof(AbpTenantManagementHttpApiModule),
	typeof(AbpFeatureManagementHttpApiModule),
	typeof(AbpSettingManagementHttpApiModule)
	)]
public class ShikshaMitraHttpApiModule : AbpModule
{
	public override void ConfigureServices(ServiceConfigurationContext context)
	{
		ConfigureLocalization();
		Configure<MvcOptions>(options => options.ModelMetadataDetailsProviders.Add(new BankAccountDocumentValidationMetadataProvider()));
		Configure<Volo.Abp.AspNetCore.ExceptionHandling.AbpExceptionHttpStatusCodeOptions>(options =>
		{
			options.Map(TenantSettings.InitialSetup.InitialSetupErrorCodes.DuplicateUserName, System.Net.HttpStatusCode.BadRequest);
			options.Map(TenantSettings.InitialSetup.InitialSetupErrorCodes.DuplicateEmail, System.Net.HttpStatusCode.BadRequest);
			foreach (var code in new[] { "InvalidName", "InvalidDescription", "InvalidRank", "InvalidBadgeColor", "InvalidList" })
				options.Map($"CommunicationSettings:{code}", System.Net.HttpStatusCode.BadRequest);

			foreach (var code in new[] { "DuplicateName", "DuplicateRank", "ReplacementRequired", "InUse", "Archived" })
				options.Map($"CommunicationSettings:{code}", System.Net.HttpStatusCode.Conflict);
			options.Map(Transport.TransportErrorCodes.RouteEndpointsRequired, System.Net.HttpStatusCode.BadRequest);
			options.Map(Transport.TransportErrorCodes.ApplicationFareDateInvalid, System.Net.HttpStatusCode.BadRequest);
			options.Map(Transport.TransportPricingModelErrorCodes.AlreadyLocked, System.Net.HttpStatusCode.Conflict);
			options.Map(Transport.TransportPricingModelErrorCodes.UnlockAcknowledgementRequired, System.Net.HttpStatusCode.Conflict);
			options.Map(Transport.TransportPricingModelErrorCodes.PricingChanged, System.Net.HttpStatusCode.Conflict);
			options.Map("Students:Records:CertificateDesignInvalid", System.Net.HttpStatusCode.BadRequest);
			options.Map("Students:Records:CertificateDesignDoesNotFit", System.Net.HttpStatusCode.BadRequest);
			options.Map("Students:Records:CertificateTemplateInvalid", System.Net.HttpStatusCode.BadRequest);
			options.Map("Students:Records:CertificateTemplateUnavailable", System.Net.HttpStatusCode.Conflict);
			options.Map("Students:Records:CertificateTemplateNameExists", System.Net.HttpStatusCode.Conflict);
			options.Map("Students:Records:CertificateTemplateArchived", System.Net.HttpStatusCode.Conflict);
			options.Map("Students:Records:CertificateTemplateDraftRequired", System.Net.HttpStatusCode.Conflict);
			options.Map("Students:Records:CertificateTemplatePublishedRequired", System.Net.HttpStatusCode.Conflict);
			options.Map("Students:Records:CertificatePreviewStale", System.Net.HttpStatusCode.Conflict);
			options.Map(HR.ProfessionalManagement.AppraisalErrors.IneligibleAssignment, System.Net.HttpStatusCode.BadRequest);
			options.Map(HR.ProfessionalManagement.AppraisalErrors.InvalidInput, System.Net.HttpStatusCode.BadRequest);
			options.Map(HR.ProfessionalManagement.AppraisalErrors.Conflict, System.Net.HttpStatusCode.Conflict);
			options.Map(HR.ProfessionalManagement.TeacherPilotErrors.InvalidInput, System.Net.HttpStatusCode.BadRequest);
			options.Map(HR.ProfessionalManagement.TeacherPilotErrors.Conflict, System.Net.HttpStatusCode.Conflict);
			options.Map(HR.ProfessionalManagement.TeacherPilotErrors.Paused, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.ReceivingCommandConflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.ReceivingPlanChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.StockImportPlanChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.StockImportCommandConflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.CustodyPlanChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.CustodyCommandConflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.CampusTransferPlanChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.CampusTransferCommandConflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.StockVerificationPlanChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.StockVerificationCommandConflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.StockVerificationInvalidState, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.CatalogueConfigurationChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Library.LibraryErrorCodes.CatalogueRevisionChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionParentRegistrationErrors.Conflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionErrorCodes.PublicInquiryLinkNameExists, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionAssessmentErrorCodes.SlotInUse, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionAssessmentErrorCodes.SlotNameInUse, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionParentRegistrationErrors.Unavailable, System.Net.HttpStatusCode.NotFound);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionParentRegistrationErrors.Invalid, System.Net.HttpStatusCode.BadRequest);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionParentRegistrationErrors.Incomplete, System.Net.HttpStatusCode.BadRequest);
			options.Map(Students.StudentEnrollments.Admissions.AdmissionWorkflowErrorCodes.VersionUnchanged, System.Net.HttpStatusCode.BadRequest);
			options.Map("MobileAcademics:SubmissionConflict", System.Net.HttpStatusCode.Conflict);
			options.Map(Academic.Curriculum.ElectivePreferenceErrorCodes.Conflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Academic.Curriculum.ElectivePreferenceErrorCodes.InvalidRequest, System.Net.HttpStatusCode.BadRequest);
			options.Map(Academic.Curriculum.PeriodLessonLogRules.AlreadySaved, System.Net.HttpStatusCode.Conflict);
			options.Map(Academic.Curriculum.PeriodLessonLogRules.PeriodChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Academic.Curriculum.PeriodLessonLogRules.PeriodNotEnded, System.Net.HttpStatusCode.BadRequest);
			foreach (var code in new[] {
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.InvalidGroups,
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.InvalidLabel,
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.DuplicateLabel,
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.InvalidSubjects,
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.SubjectNotAssigned,
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.SubjectUsedMoreThanOnce,
				Academic.Examination.Settings.ReportCardTemplateErrorCodes.StandaloneSubjectLabel })
				options.Map(code, System.Net.HttpStatusCode.BadRequest);
			options.Map("MobileAcademics:IdempotencyConflict", System.Net.HttpStatusCode.Conflict);
			options.Map(Security.UserScope.UserScopeErrorCodes.ManualAcademicScopeChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentErrorCodes.InvalidIdAssignment, System.Net.HttpStatusCode.BadRequest);
			options.Map(Students.StudentErrorCodes.IdAssignmentChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentErrorCodes.IdAssignmentRosterChanged, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentErrorCodes.IdAssignmentAlreadyIssued, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentErrorCodes.IdAssignmentIssueKeyReused, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentErrorCodes.IdTemplateAssigned, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentRecords.StudentRecordsErrorCodes.AppAccessConflict, System.Net.HttpStatusCode.Conflict);
			options.Map(Students.StudentRecords.StudentRecordsErrorCodes.AppAccessIdentityRestricted, System.Net.HttpStatusCode.Forbidden);
			options.Map(Students.StudentRecords.StudentRecordsErrorCodes.AppAccessReasonInvalid, System.Net.HttpStatusCode.BadRequest);
			options.Map(Students.StudentRecords.StudentRecordsErrorCodes.AppAccessEnrollmentRequired, System.Net.HttpStatusCode.BadRequest);
			options.Map(Students.StudentRecords.StudentRecordsErrorCodes.AppAccessRecipientUnavailable, System.Net.HttpStatusCode.BadRequest);
			options.Map(Students.StudentRecords.StudentRecordsErrorCodes.InvalidBirthdayQuery, System.Net.HttpStatusCode.BadRequest);
			foreach (var code in new[] {
				Academic.Mobile.MobileSubmissionErrorCodes.AmbiguousAnswer,
				Academic.Mobile.MobileSubmissionErrorCodes.InvalidRequestId,
				Academic.Mobile.MobileSubmissionErrorCodes.RequestMetadataRequired,
				Academic.Mobile.MobileSubmissionErrorCodes.InvalidAttachments,
				Academic.Mobile.MobileSubmissionErrorCodes.InvalidFile,
				Academic.Mobile.MobileSubmissionErrorCodes.SubmissionTooLarge,
				Academic.Mobile.MobileSubmissionErrorCodes.SubmissionRequired,
				Academic.Mobile.MobileSubmissionErrorCodes.AcknowledgmentRequired,
				Academic.Mobile.MobileSubmissionErrorCodes.SubmissionNotSupported,
				Academic.Mobile.MobileSubmissionErrorCodes.DraftAfterSubmission,
				Academic.Mobile.MobileSubmissionErrorCodes.FinalAttachmentProtected })
				options.Map(code, System.Net.HttpStatusCode.BadRequest);
		});
	}

	private sealed class BankAccountDocumentValidationMetadataProvider : IValidationMetadataProvider
	{
		public void CreateValidationMetadata(ValidationMetadataProviderContext context)
		{
			if (context.Key.ContainerType == typeof(BankAccountDocumentUpload) &&
				context.Key.Name == nameof(BankAccountDocumentUpload.Content))
			{
				// Keep property validators (including the maximum length) but stop MVC from walking
				// every byte. The bank account service also verifies the content and file signature.
				context.ValidationMetadata.ValidateChildren = false;
			}
		}
	}

	private void ConfigureLocalization()
	{
		Configure<AbpLocalizationOptions>(options =>
		{
			options.Resources
				.Get<ShikshaMitraResource>()
				.AddBaseTypes(
					typeof(AbpUiResource)
				);
		});
	}
}
