using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Documents;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees;

public partial class StaffServiceBookAppService
{
	public async Task<IReadOnlyList<StaffDocumentVersionDto>> GetVersionsAsync(Guid employeeId, Guid documentId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var current = await documents.GetDocumentAsync(employeeId, documentId);
		if (!evidencePolicy.IsAllowed(tenantId, current.DocumentNameId))
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		var history = await AsyncExecuter.ToListAsync((await AllowedVersionsAsync(tenantId, employeeId))
			.Where(x => x.DocumentId == documentId).OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id)
			.Take(MaxReportEntries));
		return history.Select(x => new StaffDocumentVersionDto(x.Id, x.FileName, x.RecordedAt,
			x.Id == current.CurrentVersionId)).ToList();
	}

	public async Task<IReadOnlyList<StaffServiceDocumentDto>> GetDocumentsAsync(Guid employeeId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var employee = await employees.GetAsync(employeeId);
		var allowed = evidencePolicy.GetAllowedSettings(tenantId);
		return employee.Documents.Where(x => x.TenantId == tenantId && x.DocumentNameId.HasValue &&
			allowed.Contains(x.DocumentNameId.Value))
			.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id).Take(MaxReportEntries)
			.Select(x => new StaffServiceDocumentDto(x.Id, x.DocumentName)).ToList();
	}

	public async Task<DocumentDto> DownloadEvidenceAsync(Guid employeeId, Guid versionId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var allowed = await AsyncExecuter.AnyAsync((await ScopedEntriesAsync(tenantId, employeeId))
			.Where(x => x.DocumentVersionId == versionId));
		if (!allowed)
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		var version = await AsyncExecuter.FirstOrDefaultAsync((await AllowedVersionsAsync(tenantId, employeeId))
			.Where(x => x.Id == versionId)) ?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		return new DocumentDto
		{
			Content = await documentReader.ReadBlobAsync(version.BlobName),
			FileName = version.FileName,
			ContentType = "application/octet-stream",
			Size = version.Size
		};
	}

	private async Task<Guid?> ResolveEvidenceAsync(Guid tenantId, Guid employeeId, RecordStaffServiceEventRequest input)
	{
		if (input.DocumentVersionId is Guid versionId)
		{
			var version = await AsyncExecuter.FirstOrDefaultAsync((await AllowedVersionsAsync(tenantId, employeeId))
				.Where(x => x.Id == versionId));
			if (version == null)
				throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
			return version.Id;
		}
		if (input.DocumentId is not Guid documentId)
			return null;
		var employee = await employees.GetAsync(employeeId);
		var document = employee.Documents.FirstOrDefault(x => x.Id == documentId && x.TenantId == tenantId)
			?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		if (!evidencePolicy.IsAllowed(tenantId, document.DocumentNameId))
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		var pinned = await documents.PinCurrentVersionAsync(document);
		await employees.UpdateAsync(employee);
		return pinned;
	}

	private async Task<IQueryable<StaffDocumentVersion>> AllowedVersionsAsync(Guid tenantId, Guid employeeId)
	{
		var allowedSettings = evidencePolicy.GetAllowedSettings(tenantId);
		return (await versions.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.EmployeeId == employeeId &&
			x.DocumentSettingId.HasValue && allowedSettings.Contains(x.DocumentSettingId.Value));
	}
}
