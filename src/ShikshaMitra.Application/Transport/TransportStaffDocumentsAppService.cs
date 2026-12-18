using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Documents;
using ShikshaMitra.HR.Employees.Settings;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Content;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
[RemoteService(false)]
public class TransportStaffDocumentsAppService(
	TransportStaffEnrollmentAccess access,
	TransportAcademicScope academicScope,
	TransportStaffDocumentPolicy policy,
	TransportStaffLicenceStatus licenceStatus,
	IEmployeeRepository employees,
	EmployeeDocumentManager documentManager,
	EmployeeDocumentReadService documentReader,
	IStaffServiceBookWriteLock employeeWriteLock,
	ITransportSettingsDependencyLock settingsLock) : ApplicationService, ITransportStaffDocumentsAppService
{
	public virtual async Task<TransportStaffDocumentChecklistDto> GetChecklistAsync(TransportStaffDocumentRequestDto input)
	{
		var target = await ResolveTargetAsync(input);
		return await BuildChecklistAsync(target, await policy.GetDefinitionsAsync());
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStaffDocumentChecklistDto> UploadAsync(
		TransportStaffDocumentRequestDto input, Guid documentTypeId, IRemoteStreamContent file,
		CancellationToken cancellationToken = default)
	{
		// The add drawer stages files locally. Require a transport staff record before writing into HR.
		if (!input.StaffId.HasValue || input.EmployeeId.HasValue || input.Role.HasValue)
			throw new AbpAuthorizationException();

		var target = await ResolveTargetAsync(input, writing: true);
		if (CurrentTenant.Id is not { } tenantId || !await CanUploadAsync(target.EmployeeId))
			throw new AbpAuthorizationException();

		var definitions = await policy.GetDefinitionsAsync();
		var setting = RequireSetting(definitions, target.Role, documentTypeId);
		var fileName = file.FileName;
		var size = file.ContentLength.GetValueOrDefault();
		if (string.IsNullOrWhiteSpace(fileName))
			throw new BusinessException(TransportErrorCodes.StaffDocumentFileInvalid);
		var extension = Path.GetExtension(fileName).ToLowerInvariant();
		if (fileName.Length > 255 || fileName.IndexOfAny(['/', '\\']) >= 0 || size <= 0 ||
			size > GetMaximumBytes(setting) || !GetAllowedExtensions(setting).Contains(extension))
			throw new BusinessException(TransportErrorCodes.StaffDocumentFileInvalid);

		await using var buffer = new MemoryStream((int)size);
		await file.GetStream().CopyToAsync(buffer, cancellationToken);
		if (buffer.Length != size)
			throw new BusinessException(TransportErrorCodes.StaffDocumentFileInvalid);
		var bytes = buffer.ToArray();
		try
		{
			FileValidationService.ValidateDocumentUpload(fileName, bytes, size);
		}
		catch (BusinessException)
		{
			throw new BusinessException(TransportErrorCodes.StaffDocumentFileInvalid);
		}

		if (definitions.IsDriverDefaultPending && documentTypeId == definitions.DefaultDriverSettingId)
		{
			// Only an explicit, authorized upload can create the single optional HR setting.
			await settingsLock.AcquireAsync();
			definitions = await policy.GetDefinitionsAsync();
			setting = RequireSetting(definitions, target.Role, documentTypeId);
			if (definitions.IsDriverDefaultPending)
				await policy.ProvisionDriverDefaultAsync(setting);
		}
		await employeeWriteLock.AcquireAsync(tenantId, target.EmployeeId);
		var query = await GetDocumentQueryAsync(target.EmployeeId);
		if (await AsyncExecuter.AnyAsync(query.Where(document => document.DocumentNameId == setting.Id)))
			throw new BusinessException(TransportErrorCodes.StaffDocumentAlreadyOnFile);

		await documentManager.AddDocumentsAsync(target.EmployeeId,
		[
			new EmployeeDocumentData
			{
				DocumentNameId = setting.Id,
				FileName = fileName,
				ContentType = GetContentType(extension),
				Size = size,
				Content = bytes
			}
		]);
		await CurrentUnitOfWork!.SaveChangesAsync(cancellationToken);
		return await BuildChecklistAsync(target, definitions);
	}

	public virtual async Task<DocumentDto> DownloadAsync(TransportStaffDocumentRequestDto input, Guid documentTypeId)
	{
		var target = await ResolveTargetAsync(input);
		if (!await CanPreviewAsync(target.EmployeeId))
			throw new AbpAuthorizationException();

		RequireSetting(await policy.GetDefinitionsAsync(), target.Role, documentTypeId);
		var query = await GetDocumentQueryAsync(target.EmployeeId);
		var document = await AsyncExecuter.FirstOrDefaultAsync(query
			.Where(row => row.DocumentNameId == documentTypeId)
			.OrderByDescending(row => row.CreationTime).ThenByDescending(row => row.Id));
		if (document is null)
			throw new BusinessException(TransportErrorCodes.StaffDocumentNotConfigured);
		var contentType = GetContentType(Path.GetExtension(document.DocumentName).ToLowerInvariant());
		return new DocumentDto
		{
			FileName = document.DocumentName,
			ContentType = contentType,
			Content = await documentReader.ReadBlobAsync(document.BlobName),
			Size = document.Size
		};
	}

	private async Task<TransportStaffDocumentChecklistDto> BuildChecklistAsync(
		DocumentTarget target, TransportStaffDocumentDefinitions definitions)
	{
		var roleSettings = definitions.ForRole(target.Role);
		var canUpload = roleSettings.Count > 0 && await CanUploadAsync(target.EmployeeId);
		var canPreview = roleSettings.Count > 0 && await CanPreviewAsync(target.EmployeeId);
		var typeIds = roleSettings.Select(setting => setting.Id).ToArray();
		var documentsByType = typeIds.Length == 0 ? [] : (await AsyncExecuter.ToListAsync(
			(await GetDocumentQueryAsync(target.EmployeeId))
			.Where(document => document.DocumentNameId.HasValue && Enumerable.Contains(typeIds, document.DocumentNameId.Value))
			.OrderByDescending(document => document.CreationTime).ThenByDescending(document => document.Id)))
			.GroupBy(document => document.DocumentNameId!.Value).ToDictionary(group => group.Key, group => group.First());

		var documents = roleSettings.Select(setting =>
		{
			documentsByType.TryGetValue(setting.Id, out var document);
			return new TransportStaffDocumentRequirementDto(setting.Id, setting.DocumentName,
				document is null ? "Missing" : "OnFile", definitions.Requires(setting), GetAllowedExtensions(setting),
				GetMaximumBytes(setting), canPreview ? document?.DocumentName : null, canPreview ? document?.Id : null);
		}).ToArray();
		var today = await licenceStatus.TodayAsync();
		return new(canUpload, canPreview,
			TransportStaffLicenceStatus.Evaluate(target.Role, target.LicenceExpiry, today), documents, DateOnly.FromDateTime(today));
	}

	private async Task<DocumentTarget> ResolveTargetAsync(TransportStaffDocumentRequestDto input, bool writing = false)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await access.EnsureYearAsync(input.AcademicYearId, nameof(ResolveTargetAsync), writing);
		var existing = input.StaffId.HasValue ? await access.RequireStaffAsync(input.StaffId.Value, input.AcademicYearId) : null;
		var employeeId = input.EmployeeId ?? existing?.EmployeeId;
		var role = input.Role ?? existing?.Role;
		if (!employeeId.HasValue || !role.HasValue || !Enum.IsDefined(role.Value))
			throw new BusinessException(TransportErrorCodes.StaffRoleInvalid);
		if (existing is not null && existing.EmployeeId == employeeId && existing.Role == role)
			return new(employeeId.Value, role.Value, existing.LicenseExpiryDate);

		await access.EnsureCandidateAsync(input.AcademicYearId, employeeId.Value, role.Value);
		return new(employeeId.Value, role.Value, null);
	}

	private async Task<bool> CanUploadAsync(Guid employeeId) =>
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.TransportStaffManagement.UploadDocuments) ||
		(await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Add) &&
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit) &&
		await CanPreviewAsync(employeeId));

	private async Task<bool> CanPreviewAsync(Guid employeeId) =>
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View) &&
		await access.CanAccessHrEmployeeAsync(employeeId);

	private async Task<IQueryable<EmployeeDocumentReadItem>> GetDocumentQueryAsync(Guid employeeId)
	{
		var tenantId = CurrentTenant.Id;
		var query = (await employees.GetQueryableAsync()).Where(employee => employee.TenantId == tenantId);
		return EmployeeDocumentReadItem.Query(query, employeeId);
	}

	private static DocumentSetting RequireSetting(TransportStaffDocumentDefinitions definitions, TransportStaffRole role, Guid id) =>
		definitions.ForRole(role).FirstOrDefault(item => item.Id == id) ??
		throw new BusinessException(TransportErrorCodes.StaffDocumentNotConfigured);

	private static string[] GetAllowedExtensions(DocumentSetting setting) =>
		setting.DocumentTypes.Select(type => $".{type.ToString().ToLowerInvariant()}")
			.Where(FileValidationService.IsSupportedDocumentExtension).Distinct().ToArray();

	private static long GetMaximumBytes(DocumentSetting setting) =>
		(long)Math.Clamp(setting.DocumentSize * (1024L * 1024), 0, ITransportStaffDocumentsAppService.MaxFileSizeBytes);

	private static string GetContentType(string extension) => extension switch
	{
		".pdf" => "application/pdf",
		".jpg" or ".jpeg" => "image/jpeg",
		".png" => "image/png",
		".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
		".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
		_ => "application/octet-stream"
	};

	private sealed record DocumentTarget(Guid EmployeeId, TransportStaffRole Role, DateTime? LicenceExpiry);
}
