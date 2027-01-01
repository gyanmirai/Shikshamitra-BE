using System;
using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.Reports;
using Shouldly;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

internal sealed class ReportReadBarrier
{
	internal Func<Task>? BeforeRelease;
}

internal sealed class ReportTestBlobContainer(IBlobContainer inner, ReportReadBarrier reads) : IBlobContainer
{
	public Task SaveAsync(string name, Stream stream, bool overrideExisting = false, CancellationToken cancellationToken = default)
		=> inner.SaveAsync(name, stream, overrideExisting, cancellationToken);
	public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
		=> inner.DeleteAsync(name, cancellationToken);
	public Task<bool> ExistsAsync(string name, CancellationToken cancellationToken = default)
		=> inner.ExistsAsync(name, cancellationToken);
	public Task<Stream> GetAsync(string name, CancellationToken cancellationToken = default)
		=> inner.GetAsync(name, cancellationToken);
	public async Task<Stream?> GetOrNullAsync(string name, CancellationToken cancellationToken = default)
	{
		var stream = await inner.GetOrNullAsync(name, cancellationToken);
		if (stream != null && name.StartsWith("institute-reports/", StringComparison.Ordinal)
			&& Interlocked.Exchange(ref reads.BeforeRelease, null) is { } pause)
		{
			try { await pause(); }
			catch { await stream.DisposeAsync(); throw; }
		}
		return stream;
	}
}

public partial class InstituteReportApi_Tests
{
	[Theory]
	[InlineData("revoke")]
	[InlineData("suspend")]
	[InlineData("division")]
	[InlineData("source-permission")]
	public async Task Download_denies_access_changes_during_file_read(string change)
	{
		var (client, tenant, user) = await ClientAsync();
		using var owner = client;
		var (year, own, other) = await SeedHierarchyAsync(tenant);
		factory.Scopes[user] = new() { UserId = user, TenantId = tenant, AcademicYearIds = [year], DivisionIds = [own] };
		using var queued = await owner.PostAsJsonAsync(Url + "/exports", new InstituteReportRequest
		{
			ReportType = "academic-hierarchy", Format = "csv", Filters = new() { AcademicYearId = year }
		});
		queued.StatusCode.ShouldBe(HttpStatusCode.OK);
		var job = (await queued.Content.ReadFromJsonAsync<InstituteReportJobDto>())!;
		using (var scope = factory.Services.CreateScope())
			await scope.ServiceProvider.GetRequiredService<InstituteReportExportJob>()
				.ExecuteAsync(new() { JobId = job.Id, TenantId = tenant });

		var url = $"{Url}/exports/{job.Id}";
		var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var timeout = TimeSpan.FromSeconds(30);
		factory.Reads.BeforeRelease = async () =>
		{
			paused.SetResult();
			await resume.Task.WaitAsync(timeout);
			if (change == "source-permission")
			{
				var request = factory.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request;
				request.Headers[AlwaysGrantPermissionChecker.TestPermissionsHeader] = InstituteReportPermissions.View;
			}
		};
		var pending = owner.GetAsync(url + "/download");
		try
		{
			await Task.WhenAny(paused.Task, pending).WaitAsync(timeout);
			paused.Task.IsCompletedSuccessfully.ShouldBeTrue();
			switch (change)
			{
				case "source-permission":
					// The test permission checker reads the request header in the download's execution context.
					break;
				case "revoke":
					using (var revoked = await owner.PostAsync(url + "/revoke", null))
						revoked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
					break;
				case "suspend":
					using (var scope = factory.Services.CreateScope())
					{
						using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
						using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
						var users = scope.ServiceProvider.GetRequiredService<IRepository<IdentityUser, Guid>>();
						var account = await users.GetAsync(user);
						account.SetIsActive(false);
						await users.UpdateAsync(account);
						await unit.CompleteAsync();
					}
					break;
				case "division":
					factory.Scopes[user] = new() { UserId = user, TenantId = tenant, AcademicYearIds = [year], DivisionIds = [other] };
					break;
				default:
					throw new ArgumentOutOfRangeException(nameof(change));
			}
		}
		finally
		{
			factory.Reads.BeforeRelease = null;
			resume.TrySetResult();
		}
		using var response = await pending.WaitAsync(timeout);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		response.Content.Headers.ContentDisposition.ShouldBeNull();
	}
}
