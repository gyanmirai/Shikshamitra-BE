using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Validation;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService
{
	[AllowAnonymous]
	public async Task<PublicEmployeeApplicationDto> GetPublicAsync(string token)
	{
		var application = await GetApplicationByTokenAsync(token);
		using (CurrentTenant.Change(application.TenantId))
		{
			return EmployeeApplicationProjection.ToPublicDto(application, Clock.Now);
		}
	}

	[AllowAnonymous]
	public async Task<EmployeeApplicationDto> SubmitPublicAsync(
		string token,
		PublicEmployeeApplicationSubmitDto input,
		EmployeeApplicationFileInput? resume,
		EmployeeApplicationFileInput? photo)
	{
		var application = await GetApplicationByTokenAsync(token);
		using (CurrentTenant.Change(application.TenantId))
		{
			var now = Clock.Now;
			application.EnsureCanSubmit(now);
			ValidatePublicSubmitInput(input, now);
			ValidateUploadInputs(resume, photo);

			var personalInfo = EmployeeApplicationSnapshotMapper.ToPersonalInfo(input.PersonalInfo);
			var familyInfo = EmployeeApplicationSnapshotMapper.ToFamilyInfo(input.FamilyInfo);
			var additionalInfo = EmployeeApplicationSnapshotMapper.ToAdditionalInfo(input.AdditionalInfo);
			var workExperiences = input.WorkExperiences
				.Select(EmployeeApplicationFormMapper.ToWorkExperience)
				.ToList();

			var resumeMetadata = await SaveResumeAsync(application.Id, resume);
			var photoMetadata = await SavePhotoAsync(application.Id, photo);

			application.Submit(
				now,
				personalInfo,
				familyInfo,
				additionalInfo,
				workExperiences,
				resumeMetadata,
				photoMetadata);

			application = await applicationRepository.UpdateAsync(application, autoSave: true);
			await notifications.Value.ApplicationSubmittedAsync(application);
			return EmployeeApplicationProjection.ToDto(application);
		}
	}

	private static void ValidatePublicSubmitInput(PublicEmployeeApplicationSubmitDto input, DateTime now)
	{
		var validationResults = PublicEmployeeApplicationSubmitValidation.Validate(
			input,
			PublicEmployeeApplicationSubmitValidation.GetInstitutionDate(now));
		if (validationResults.Count > 0)
		{
			throw new AbpValidationException("Staff application validation failed.", validationResults.ToList());
		}
	}

	private static void ValidateUploadInputs(
		EmployeeApplicationFileInput? resume,
		EmployeeApplicationFileInput? photo)
	{
		if (resume != null && resume.Content.Length > 0)
		{
			var (fileName, _) = NormalizeUploadMetadata(
				resume.FileName,
				resume.ContentType,
				EmployeeApplicationUploadKind.Resume);
			FileValidationService.ValidateDocumentUpload(fileName, resume.Content, resume.Size);
		}

		if (photo != null && photo.Content.Length > 0)
		{
			var (fileName, _) = NormalizeUploadMetadata(
				photo.FileName,
				photo.ContentType,
				EmployeeApplicationUploadKind.Photo);
			FileValidationService.ValidateProfilePictureUpload(fileName, photo.Content);
		}
	}

	private async Task<EmployeeApplicationUploadMetadata?> SaveResumeAsync(
		Guid applicationId,
		EmployeeApplicationFileInput? file)
	{
		if (file == null || file.Content.Length == 0)
		{
			return null;
		}

		var (fileName, canonicalContentType) = NormalizeUploadMetadata(
			file.FileName,
			file.ContentType,
			EmployeeApplicationUploadKind.Resume);
		FileValidationService.ValidateDocumentUpload(fileName, file.Content, file.Size);

		var blobName = $"staff-applications/{applicationId}/resume/{GuidGenerator.Create():N}_{fileName}";
		await blobContainer.SaveAsync(blobName, file.Content, overrideExisting: true);
		return new EmployeeApplicationUploadMetadata
		{
			BlobName = blobName,
			FileName = fileName,
			ContentType = canonicalContentType,
			Size = file.Size
		};
	}

	private async Task<EmployeeApplicationUploadMetadata?> SavePhotoAsync(
		Guid applicationId,
		EmployeeApplicationFileInput? file)
	{
		if (file == null || file.Content.Length == 0)
		{
			return null;
		}

		var (fileName, canonicalContentType) = NormalizeUploadMetadata(
			file.FileName,
			file.ContentType,
			EmployeeApplicationUploadKind.Photo);
		FileValidationService.ValidateProfilePictureUpload(fileName, file.Content);

		var blobName = $"staff-applications/{applicationId}/photo/{GuidGenerator.Create():N}_{fileName}";
		await blobContainer.SaveAsync(blobName, file.Content, overrideExisting: true);
		return new EmployeeApplicationUploadMetadata
		{
			BlobName = blobName,
			FileName = fileName,
			ContentType = canonicalContentType,
			Size = file.Size
		};
	}
}
