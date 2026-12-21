using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Caching;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Import;

[RemoteService(false)]
public class AttendanceImportPreviewWorkflow(
	IDistributedCache<AttendanceImportPreviewCacheItem> previewCache,
	AttendanceImportPreviewRowEnricher rowEnricher,
	AttendanceImportScopeReader scopeReader,
	HrAvailabilityWriteGuard availability,
	AttendanceImportBatchRecorder batchRecorder)
	: ApplicationService, ITransientDependency
{
	public async Task<AttendanceImportPreviewResponseDto> PreviewAsync(string fileName, string? contentType, byte[] fileContent)
	{
		var scope = await scopeReader.GetScopeAsync();
		AttendanceImportFileParser.ValidateUpload(fileName, fileContent);

		var rawRows = AttendanceImportFileParser.ParseFile(fileName, fileContent);
		var previewRows = rawRows.Select(AttendanceImportPreviewMapper.MapRawToPreviewRow).ToList();
		AttendanceImportPreviewMapper.EnsureSinglePayrollMonth(previewRows);
		var monthYear = AttendanceImportPreviewMapper.ResolveInternalPayrollMonthYear(previewRows);
		var availabilityRevision = await availability.LockAndEnsureAvailableAsync();
		await batchRecorder.EnsureFileNameIsUniqueForPayrollMonthAsync(fileName, monthYear);

		AttendanceImportPreviewMapper.MarkDuplicateRows(previewRows);
		await rowEnricher.EnrichAsync(previewRows, scope);

		var validRows = previewRows.Where(x => x.Errors.Count == 0).ToList();

		foreach (var invalidRow in previewRows.Where(x => x.Errors.Count > 0))
		{
			invalidRow.Action = "invalid";
		}

		string? previewToken = null;
		var previewTokenExpiresAt = default(DateTime?);
		var batchId = GuidGenerator.Create();

		if (validRows.Count > 0)
		{
			previewToken = await CachePreviewAsync(validRows, batchId, availabilityRevision);
			previewTokenExpiresAt = Clock.Now.AddMinutes(30);
		}

		try
		{
			await batchRecorder.CreateAsync(
				batchId,
				fileName,
				contentType,
				fileContent,
				previewRows,
				monthYear,
				previewToken,
				previewTokenExpiresAt);
		}
		catch
		{
			if (!string.IsNullOrWhiteSpace(previewToken))
			{
				await previewCache.RemoveAsync(AttendanceImportPreviewCacheItem.GetKey(CurrentTenant.Id, previewToken));
			}

			throw;
		}

		return new AttendanceImportPreviewResponseDto
		{
			PreviewToken = previewToken,
			CanConfirm = validRows.Count > 0,
			PayrollMonth = monthYear,
			Summary = new AttendanceImportSummaryDto
			{
				TotalRows = previewRows.Count,
				ValidRows = validRows.Count,
				InvalidRows = previewRows.Count(x => x.Errors.Count > 0),
				CreateCount = previewRows.Count(x => x.Action == "create"),
				ReplaceCount = previewRows.Count(x => x.Action == "replace")
			},
			Rows = previewRows
				.OrderBy(x => x.RowNumber)
				.Select(AttendanceImportPreviewMapper.MapToResultDto)
			.ToList()
		};
	}

	private async Task<string> CachePreviewAsync(List<AttendanceImportPreviewRow> validRows, Guid importBatchId, Guid availabilityRevision)
	{
		var userId = CurrentUser.Id
			?? throw new BusinessException(HRErrorCodes.AttendanceImportPreviewInvalid);
		var token = GuidGenerator.Create().ToString("N");

		await previewCache.SetAsync(
			AttendanceImportPreviewCacheItem.GetKey(CurrentTenant.Id, token),
			new AttendanceImportPreviewCacheItem
			{
				Token = token,
				TenantId = CurrentTenant.Id,
				UserId = userId,
				ImportBatchId = importBatchId,
				Version = AttendanceImportPreviewCacheItem.CurrentVersion,
				AvailabilityRevision = availabilityRevision,
				Rows = validRows.Select(x => new AttendanceImportPreviewCacheRow
				{
					EmployeeId = x.EmployeeId,
					AttendanceDate = x.AttendanceDateValue!.Value,
					Action = x.Action,
					ExistingAttendanceId = x.ExistingAttendanceId,
					AttendanceLastModifiedAt = x.AttendanceLastModifiedAt,
					CaptureMode = x.CaptureMode,
					TimeIn = x.TimeInValue,
					TimeOut = x.TimeOutValue,
					StatusType = x.StatusValue,
					RequestedStatus = x.RequestedStatus,
					PunchFacts = x.PunchFacts,
					ReviewBasis = x.ReviewBasis,
					Remarks = AttendanceImportPreviewMapper.TruncateForStorage(x.Remarks, AttendanceImportPreviewMapper.RowRemarksMaxLength)
				}).ToList()
			},
			new DistributedCacheEntryOptions
			{
				AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30)
			});

		return token;
	}
}
