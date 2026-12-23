using Microsoft.Extensions.Logging;
using Volo.Abp.Uow;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.Employees;

public class EmployeeDocumentManager(
	IEmployeeRepository employeeRepository,
	IUnitOfWorkManager unitOfWork,
	IBlobContainer blobContainer,
	IRepository<StaffDocumentVersion, Guid> documentVersions,
	IStaffServiceBookWriteLock staffBookLock,
	StaffServiceBookEvidencePolicy evidencePolicy
) : DomainService
{
	public async Task AddDocumentsAsync(Guid employeeId, List<EmployeeDocumentData> documents)
	{
		var employee = await employeeRepository.GetAsync(employeeId);
		await AddDocumentsAsync(employee, documents, updateEmployee: true);
	}

	public async Task AddDocumentsAsync(Employee employee, List<EmployeeDocumentData> documents, bool updateEmployee)
	{
		foreach (var docData in documents)
		{
			FileValidationService.ValidateDocumentUpload(docData.FileName, docData.Content, docData.Size);

			var documentId = GuidGenerator.Create();

			// Sanitize filename to prevent path traversal
			var sanitizedFileName = Path.GetFileName(docData.FileName);
			var blobName = $"employee-documents/{employee.Id}/{documentId}_{sanitizedFileName}";

			await blobContainer.SaveAsync(blobName, docData.Content, overrideExisting: true);

			var document = new EmployeeDocument(
				id: documentId,
				tenantId: CurrentTenant.Id,
				employeeId: employee.Id,
				documentName: docData.FileName,
				contentType: docData.ContentType,
				size: docData.Size,
				blobName: blobName,
				creationTime: Clock.Now,
				documentNameId: docData.DocumentNameId
			);

			employee.AddDocument(document);
		}

		if (updateEmployee)
		{
			await employeeRepository.UpdateAsync(employee);
		}
	}

	public async Task<EmployeeDocument> GetDocumentAsync(Guid employeeId, Guid documentId)
	{
		var employee = await employeeRepository.GetAsync(employeeId);
		var document = employee.Documents.FirstOrDefault(d => d.Id == documentId);
		return document
			?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
	}

	public async Task<List<EmployeeDocument>> GetDocumentsAsync(Guid employeeId)
	{
		var employee = await employeeRepository.GetAsync(employeeId);
		return employee.Documents.ToList();
	}

	public async Task<EmployeeDocument> UpdateDocumentAsync(
		Guid employeeId,
		Guid documentId,
		string fileName,
		string contentType,
		long size,
		byte[] content,
		Guid? documentNameId = null
	)
	{
		FileValidationService.ValidateDocumentUpload(fileName, content, size);

		if (CurrentTenant.Id is Guid tenantId)
			await staffBookLock.AcquireAsync(tenantId, employeeId);
		var employee = await employeeRepository.GetAsync(employeeId);
		var document = employee.Documents.FirstOrDefault(d => d.Id == documentId)
			?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);

		var oldEligible = CurrentTenant.Id is Guid schoolId && evidencePolicy.IsAllowed(schoolId, document.DocumentNameId);
		var newEligible = CurrentTenant.Id is Guid ownerId &&
			evidencePolicy.IsAllowed(ownerId, documentNameId ?? document.DocumentNameId);
		if (oldEligible)
			await PinCurrentVersionAsync(document);

		var previousBlobName = document.BlobName;
		var preservePrevious = document.CurrentVersionId.HasValue;
		var needsNewBlob = preservePrevious || newEligible;
		var newBlobId = needsNewBlob ? GuidGenerator.Create() : (Guid?)null;
		var blobName = newBlobId.HasValue
			? $"employee-documents/{employee.Id}/{documentId}/{newBlobId}" : previousBlobName;
		await blobContainer.SaveAsync(blobName, content, overrideExisting: !needsNewBlob);

		document.UpdateDocumentMetadata(Path.GetFileName(fileName), contentType, size, Clock.Now,
			documentNameId, blobName, newEligible ? newBlobId : null);
		if (document.CurrentVersionId is Guid versionId)
			await documentVersions.InsertAsync(new StaffDocumentVersion(versionId, document, Clock.Now));
		if (needsNewBlob && !preservePrevious)
			await blobContainer.DeleteAsync(previousBlobName);

		await employeeRepository.UpdateAsync(employee);
		return document;
	}

	public async Task DeleteDocumentAsync(Guid employeeId, Guid documentId)
	{
		if (CurrentTenant.Id is Guid tenantId)
			await staffBookLock.AcquireAsync(tenantId, employeeId);
		var employee = await employeeRepository.GetAsync(employeeId);
		var document = employee.Documents.FirstOrDefault(d => d.Id == documentId)
			?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);

		if (!document.CurrentVersionId.HasValue)
			await blobContainer.DeleteAsync(document.BlobName);

		employee.Documents.Remove(document);

		await employeeRepository.UpdateAsync(employee);
	}

	public async Task<Guid> PinCurrentVersionAsync(EmployeeDocument document)
	{
		if (!await blobContainer.ExistsAsync(document.BlobName))
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		if (document.CurrentVersionId is Guid currentVersionId)
			return currentVersionId;

		var versionId = GuidGenerator.Create();
		await documentVersions.InsertAsync(new StaffDocumentVersion(versionId, document, Clock.Now));
		document.SetInitialVersion(versionId);
		return versionId;
	}

	public async Task<string> UploadProfilePictureAsync(Guid employeeId, string fileName, byte[] fileContent)
	{
		var employee = await employeeRepository.GetAsync(employeeId);
		var blob = await ReplaceProfilePictureAsync(employee, fileName, fileContent);
		await employeeRepository.UpdateAsync(employee);
		return blob;
	}

	public async Task<string> ReplaceProfilePictureAsync(Employee employee, string fileName, byte[] fileContent)
	{
		FileValidationService.ValidateProfilePictureUpload(fileName, fileContent);
		var previous = employee.ProfilePictureBlobName;
		var blobName = $"profile-pictures/{employee.Id}_{Guid.NewGuid()}{Path.GetExtension(fileName).ToLowerInvariant()}";
		await blobContainer.SaveAsync(blobName, fileContent);
		employee.UpdateProfilePicture(blobName);

		// Keep the previous photo readable if saving the replacement or committing the employee fails.
		if (!string.IsNullOrEmpty(previous) && unitOfWork.Current is { } transaction)
		{
			transaction.OnCompleted(async () =>
			{
				try
				{
					await blobContainer.DeleteAsync(previous);
				}
				catch (Exception error)
				{
					Logger.LogWarning("Replaced staff photo for {EmployeeId}, but cleanup failed ({FailureType}).",
						employee.Id, error.GetType().Name);
				}
			});
		}
		return blobName;
	}
}
