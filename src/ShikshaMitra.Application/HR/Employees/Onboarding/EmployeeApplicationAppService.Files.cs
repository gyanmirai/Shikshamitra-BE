using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.BlobStoring;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public async Task<EmployeeApplicationFileDto?> GetResumeAsync(Guid id)
	{
		var application = await GetApplicationAsync(id);
		if (!application.HasResume || application.ResumeBlobName == null)
		{
			return null;
		}

		var fileName = application.ResumeFileName ?? "resume.pdf";
		var (safeFileName, canonicalContentType) = NormalizeStoredUploadMetadata(
			fileName,
			application.ResumeContentType,
			EmployeeApplicationUploadKind.Resume);
		var content = await ReadBlobAsync(application.ResumeBlobName);
		FileValidationService.ValidateDocumentUpload(
			safeFileName,
			content,
			application.ResumeSize ?? content.Length);
		return new EmployeeApplicationFileDto
		{
			FileName = safeFileName,
			ContentType = canonicalContentType,
			Content = content
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public async Task<EmployeeApplicationFileDto?> GetPhotoAsync(Guid id)
	{
		var application = await GetApplicationAsync(id);
		if (!application.HasPhoto || application.PhotoBlobName == null)
		{
			return null;
		}

		var fileName = application.PhotoFileName ?? "photo.png";
		var (safeFileName, canonicalContentType) = NormalizeStoredUploadMetadata(
			fileName,
			application.PhotoContentType,
			EmployeeApplicationUploadKind.Photo);
		var content = await ReadBlobAsync(application.PhotoBlobName);
		FileValidationService.ValidateProfilePictureUpload(safeFileName, content);
		return new EmployeeApplicationFileDto
		{
			FileName = safeFileName,
			ContentType = canonicalContentType,
			Content = content
		};
	}

	private async Task<(string? fileName, byte[]? content)> ReadProfilePhotoForFinalizationAsync(
		EmployeeApplication application,
		bool useSubmittedPhoto)
	{
		if (!useSubmittedPhoto || string.IsNullOrWhiteSpace(application.PhotoBlobName))
		{
			return (null, null);
		}

		var (fileName, _) = NormalizeStoredUploadMetadata(
			application.PhotoFileName ?? "photo.png",
			application.PhotoContentType,
			EmployeeApplicationUploadKind.Photo);
		var content = await ReadBlobAsync(application.PhotoBlobName);
		FileValidationService.ValidateProfilePictureUpload(fileName, content);
		return (fileName, content);
	}

	private async Task AttachResumeAsync(Guid employeeId, EmployeeApplication application)
	{
		if (string.IsNullOrWhiteSpace(application.ResumeBlobName))
		{
			return;
		}

		var content = await ReadBlobAsync(application.ResumeBlobName);
		var (fileName, canonicalContentType) = NormalizeStoredUploadMetadata(
			application.ResumeFileName ?? "resume.pdf",
			application.ResumeContentType,
			EmployeeApplicationUploadKind.Resume);
		FileValidationService.ValidateDocumentUpload(
			fileName,
			content,
			application.ResumeSize ?? content.Length);
		await employeeDocumentManager.Value.AddDocumentsAsync(employeeId, [
			new EmployeeDocumentData
			{
				FileName = fileName,
				ContentType = canonicalContentType,
				Content = content,
				Size = application.ResumeSize ?? content.Length
			}
		]);
	}

	private async Task<byte[]> ReadBlobAsync(string blobName)
	{
		await using var stream = await blobContainer.GetAsync(blobName);
		using var memoryStream = new MemoryStream();
		await stream.CopyToAsync(memoryStream);
		return memoryStream.ToArray();
	}

	private static (string FileName, string ContentType) NormalizeUploadMetadata(
		string? fileName,
		string? contentType,
		EmployeeApplicationUploadKind kind)
	{
		if (!EmployeeApplicationUploadPolicy.TryNormalize(
			    fileName,
			    contentType,
			    kind,
			    out var safeFileName,
			    out var canonicalContentType))
		{
			throw new BusinessException(
					HRErrorCodes.EmployeeApplicationInvalidUpload,
					"The upload filename, extension, or content type is not allowed.")
				.WithData(
					"allowedExtensions",
					EmployeeApplicationUploadPolicy.GetAllowedExtensions(kind));
		}

		return (safeFileName, canonicalContentType);
	}

	private static (string FileName, string ContentType) NormalizeStoredUploadMetadata(
		string? fileName,
		string? contentType,
		EmployeeApplicationUploadKind kind)
	{
		if (!EmployeeApplicationUploadPolicy.TryNormalizeStored(
			    fileName,
			    contentType,
			    kind,
			    out var safeFileName,
			    out var canonicalContentType))
		{
			throw new BusinessException(
					HRErrorCodes.EmployeeApplicationInvalidUpload,
					"The stored upload filename, extension, or content type is not allowed.")
				.WithData(
					"allowedExtensions",
					EmployeeApplicationUploadPolicy.GetAllowedExtensions(kind));
		}

		return (safeFileName, canonicalContentType);
	}
}
