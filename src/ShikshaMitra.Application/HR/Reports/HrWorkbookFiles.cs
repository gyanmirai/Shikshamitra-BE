using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public class HrWorkbookFiles(IHrWorkbookBlockStore blocks, IBlobContainer blobs, IUnitOfWorkManager units,
	ICurrentTenant tenant, ICancellationTokenProvider cancellation, Audit.HrAuditWriter audit) : ITransientDependency
{
	private const string LengthKey = "excelBlockLengthV1";

	internal async Task<long> SaveAsync(HrReportRun run, HrReportingResult result,
		IAsyncEnumerable<List<Dictionary<string, object?>>>? pages, Func<Task>? check = null)
	{
		var school = School(run);
		var index = 0;
		var length = await HrReportingDocumentWriter.ExcelAsync(run, result, async block =>
		{
			if (check != null) await check();
			await blocks.SaveAsync(school, Name(run, index++), block);
		}, pages);
		// Only publish after the ZIP central directory and final block are persisted.
		run.ExtraProperties[LengthKey] = length;
		return length;
	}

	internal async Task<HrReportFile> OpenAsync(HrReportRun run, string format, string fileName)
	{
		var file = await OpenContentAsync(run, format, fileName);
		try
		{
			await audit.WriteAsync(null, "hr_report_run", run.Id, "HR report", "report_file_released",
				"HR report file released", context: new { run.DataSource, format, run.RowCount });
			return file;
		}
		catch
		{
			await file.Content.DisposeAsync();
			throw;
		}
	}

	private async Task<HrReportFile> OpenContentAsync(HrReportRun run, string format, string fileName)
	{
		var school = School(run);
		var length = format == "excel" ? Length(run) : null;
		var content = format == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
		if (length == null)
			return new(await blobs.GetAsync(HrReportingWorkspaceAppService.BlobName(run, format)), content, fileName);

		var source = new HrWorkbookDownload(length.Value, async (index, token) =>
		{
			using var change = tenant.Change(school);
			using var unit = units.Begin(requiresNew: true, isTransactional: false);
			var block = await blocks.OpenAsync(school, Name(run, index), token);
			await unit.CompleteAsync(token);
			return block;
		});
		await source.OpenFirstAsync(cancellation.Token);
		return new(source, content, fileName, length);
	}

	internal async Task DeleteAsync(HrReportRun run)
	{
		var length = Length(run);
		if (length == null)
		{
			await blobs.DeleteAsync(HrReportingWorkspaceAppService.BlobName(run, "excel"));
			return;
		}
		School(run);
		for (var i = 0; i * (long)HrWorkbookBuffer.BlockSize < length; i++)
			await blobs.DeleteAsync(Name(run, i));
	}

	private Guid School(HrReportRun run) => run.TenantId is Guid school && tenant.Id == school
		? school : throw new InvalidOperationException("Workbook operations require the owning school.");

	private static long? Length(HrReportRun run)
	{
		if (!run.ExtraProperties.TryGetValue(LengthKey, out var value)) return null;
		if (!long.TryParse(value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length <= 0)
			throw new InvalidDataException("Invalid workbook length.");
		return length;
	}

	private static string Name(HrReportRun run, int index) =>
		$"{HrReportingWorkspaceAppService.BlobName(run, "excel")}/v1/{index:D8}";
}
