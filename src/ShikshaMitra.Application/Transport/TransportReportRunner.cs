using System;
using System.Collections.Generic;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportReportRunner(IRepository<StudentRecordReportJob, Guid> jobs, TransportReportAuthority authority,
	TransportReportData data, TransportReportFileRenderer renderer, IdentityUserManager users,
	ICurrentPrincipalAccessor principals, IBlobContainer blobs) : ApplicationService, ITransientDependency
{
	public async Task RunAsync(Guid id)
	{
		var generation = GuidGenerator.Create();
		Guid actor;
		string expectedAuthority;
		TransportReportRequestDto request;
		try
		{
			using var lease = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			var job = await jobs.GetAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id && row.ReportType.StartsWith(TransportReportCriteria.JobPrefix));
			var now = DateTimeOffset.UtcNow;
			if (job.ExpiresAt <= now || (job.Status != "Queued" && !(job.Status == "Generating" && job.LeaseUntil <= now))) return;
			job.Start(generation, now);
			await jobs.UpdateAsync(job);
			actor = job.RequestedBy;
			expectedAuthority = job.AuthorityHash;
			request = TransportReportWorkspaceAppService.Read(job);
			await lease.CompleteAsync();
		}
		catch (AbpDbConcurrencyException) { return; }
		try
		{
			// A queued export from the former medium-specific workspace must be regenerated with the year-wide criteria.
			if (request.AcademicMediumId != Guid.Empty)
				throw TransportReportCriteria.Invalid("academicYearId");
			var user = await users.FindByIdAsync(actor.ToString());
			if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive) throw new AbpAuthorizationException();
			var claims = new List<Claim>
			{
				new(AbpClaimTypes.UserId, actor.ToString()), new(AbpClaimTypes.UserName, user.UserName),
				new(AbpClaimTypes.TenantId, CurrentTenant.Id!.Value.ToString())
			};
			foreach (var role in await users.GetRolesAsync(user)) claims.Add(new(AbpClaimTypes.Role, role));
			using var identity = principals.Change(new ClaimsPrincipal(new ClaimsIdentity(claims, "TransportReport")));
			TransportReportPreviewDto report;
			byte[] file;
			TransportReportSubjects manifest;
			using (var read = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true))
			{
				await EnsureAuthorityAsync(request, expectedAuthority);
				report = await data.ReadAsync(request, all: true);
				manifest = new(report.StudentIds, report.EmployeeIds, report.FinanceAccountIds);
				await data.EnsureSubjectsAsync(request, manifest);
				file = await renderer.RenderAsync(request, report);
				await read.CompleteAsync();
			}
			using var complete = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
			var current = await jobs.GetAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id);
			if (current.Status != "Generating" || current.GenerationId != generation) return;
			if (current.ExpiresAt <= DateTimeOffset.UtcNow) throw TransportReportCriteria.Invalid("download");
			await EnsureAuthorityAsync(request, expectedAuthority);
			await data.EnsureSubjectsAsync(request, manifest);
			var extension = request.Format == "pdf" ? "pdf" : "xlsx";
			var blobName = $"transport-reports/{CurrentTenant.Id:N}/{actor:N}/{id:N}-{generation:N}.{extension}";
			await blobs.SaveAsync(blobName + ".scope.json", JsonSerializer.SerializeToUtf8Bytes(manifest), overrideExisting: false);
			await blobs.SaveAsync(blobName, file, overrideExisting: false);
			current.Complete(generation, blobName, report.TotalCount);
			await jobs.UpdateAsync(current);
			await LazyServiceProvider.LazyGetRequiredService<StudentReportExportAudit>().GeneratedAsync(current, request.Format == "pdf");
			await complete.CompleteAsync();
		}
		catch (Exception error)
		{
			Logger.LogError(error, "Transport report {JobId} generation failed.", id);
			using var failed = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
			var job = await jobs.GetAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id);
			if (job.Status == "Generating" && job.GenerationId == generation)
			{
				job.Fail(generation, error is BusinessException business ? business.Code ?? TransportErrorCodes.ReportRequestInvalid : TransportErrorCodes.ReportRequestInvalid);
				await jobs.UpdateAsync(job);
			}
			await failed.CompleteAsync();
		}
	}

	private async Task EnsureAuthorityAsync(TransportReportRequestDto request, string expected)
	{
		if (!await authority.CanGenerateAsync() || expected != await authority.CaptureAsync(request))
			throw new AbpAuthorizationException();
	}
}
