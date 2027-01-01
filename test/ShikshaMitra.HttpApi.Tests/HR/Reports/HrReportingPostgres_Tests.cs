using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.IO;
using ClosedXML.Excel;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Database;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class HrReportingPostgresFactAttribute : FactAttribute
{
	public HrReportingPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HR_REPORTING_TEST_POSTGRES"))) Skip = "Set HR_REPORTING_TEST_POSTGRES to an empty disposable loopback reporting_tests_* database.";
	}
}
public class HrReportingPostgresFactory : ShikshaMitraApiTestFactory
{
	internal CapturedRunReadCounter SourceReads { get; } = new();
	internal ReportPageSaveProbe PageSaves { get; } = new();

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HR_REPORTING_TEST_POSTGRES"));
		if (connection.Host is not ("localhost" or "127.0.0.1" or "::1") || connection.Database?.StartsWith("reporting_tests_", StringComparison.Ordinal) != true) throw new InvalidOperationException("Reporting tests require an empty disposable loopback reporting_tests_* database.");
		services.Configure<AbpDbConnectionOptions>(options => options.ConnectionStrings.Default = connection.ConnectionString);
		services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(SourceReads, PageSaves)));
		using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connection.ConnectionString).Options);
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}
}

internal sealed class ReportPageSaveProbe : SaveChangesInterceptor
{
	public bool MeasureHeap { get; set; }
	public long FirstSaveHeap { get; private set; }
	public Guid RunId { get; set; }
	public int PeakPages { get; private set; }
	public int? FailOnBatch { get; set; }
	public bool SerializationFailure { get; set; }
	public int Batches { get; set; }

	public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
		InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		if (RunId != Guid.Empty && eventData.Context is { } db)
		{
			var tracked = db.ChangeTracker.Entries<HrReportRunPage>().Count(x => x.Entity.RunId == RunId);
			PeakPages = Math.Max(PeakPages, tracked);
			if (MeasureHeap && tracked > 0 && Batches == 0) FirstSaveHeap = GC.GetTotalMemory(true);
			if (tracked > 0 && ++Batches == FailOnBatch)
			{
				if (SerializationFailure)
					throw new DbUpdateException("Simulated conflict.", new PostgresException("Serialization failure", "ERROR", "ERROR", "40001"));
				throw new IOException("Simulated export batch failure.");
			}
		}
		return ValueTask.FromResult(result);
	}
}

internal sealed class CapturedRunReadCounter : DbCommandInterceptor
{
	public Guid RunId { get; set; }
	private int reads;
	private int workbookReads;
	private int onboardingReads;
	public int OnboardingReads => Volatile.Read(ref onboardingReads);
	public int WorkbookReads => Volatile.Read(ref workbookReads);
	public int Count => Volatile.Read(ref reads);

	public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
	{
		if (command.CommandText.Contains("EmployeeApplications\"", StringComparison.Ordinal))
			Interlocked.Increment(ref onboardingReads);
		if (command.CommandText.Contains("\"AbpBlobs\"", StringComparison.Ordinal) ||
			command.CommandText.Contains("\"AbpBlobContainers\"", StringComparison.Ordinal))
			Interlocked.Increment(ref workbookReads);
		if (RunId != Guid.Empty && command.CommandText.Contains("\"DefinitionJson\"", StringComparison.Ordinal)
			&& command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid id && id == RunId))
			Interlocked.Increment(ref reads);
		return ValueTask.FromResult(result);
	}
}

[Trait("Database", "PostgreSQL")]
[Collection(ApiTestCollection.Name)]
public partial class HrReportingPostgres_Tests(HrReportingPostgresFactory factory, Xunit.Abstractions.ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<HrReportingPostgresFactory>
{
	private const string Root = "/api/hr/reports/runs";

	[HrReportingPostgresFact]
	public async Task Workbook_blocks_rollback_together_and_expire_with_the_run()
	{
		await PrepareIdentityAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var sp = scope.ServiceProvider;
		using var tenant = sp.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = sp.GetRequiredService<IUnitOfWorkManager>();
		var files = sp.GetRequiredService<HrWorkbookFiles>();
		var blobs = sp.GetRequiredService<IBlobContainer>();
		var run = new HrReportRun(Guid.NewGuid(), tenantId, Guid.NewGuid(), "Workbook", "table-export", 1,
			"table:employee-table", "{}", "{}", "{}", DateTimeOffset.UtcNow.AddDays(-8));
		var report = new HrReportingResult { Columns = [HrReportingCatalogue.Field("name", "Name", "string")] };
		for (var n = 0; n < 100; n++)
		{
			var bytes = RandomNumberGenerator.GetBytes(8192);
			report.Rows.Add(new() { ["name"] = Convert.ToBase64String(bytes) });
		}
		var prefix = HrReportingWorkspaceAppService.BlobName(run, "excel") + "/v1/";
		var calls = 0;
		await Should.ThrowAsync<OperationCanceledException>(async () =>
		{
			using var failed = units.Begin(requiresNew: true, isTransactional: true);
			await files.SaveAsync(run, report, null, () =>
				++calls == 2 ? throw new OperationCanceledException() : Task.CompletedTask);
		});
		calls.ShouldBe(2);
		// A commit can fail after the last block has been written. An aborted scope alone
		// does not exercise the order in which distinct EF contexts commit.
		var attempts = 0;
		await HrReportingRetry.RunAsync(async () =>
		{
			using var publish = units.Begin(requiresNew: true, isTransactional: true);
			var db = await sp.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			if (++attempts == 1)
			{
				await db.Database.ExecuteSqlRawAsync("""
					CREATE TEMP TABLE workbook_probe (id integer) ON COMMIT DROP;
					CREATE FUNCTION pg_temp.reject_publish() RETURNS trigger LANGUAGE plpgsql AS $$
					BEGIN
						RAISE EXCEPTION 'Simulated commit conflict' USING ERRCODE = '40001';
					END $$;
					CREATE CONSTRAINT TRIGGER reject_publish AFTER INSERT ON workbook_probe
						DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION pg_temp.reject_publish();
					INSERT INTO workbook_probe VALUES (1);
					""");
			}
			(await db.Set<DatabaseBlob>().AnyAsync(x => x.TenantId == tenantId && x.Name.StartsWith(prefix))).ShouldBeFalse();
			(await blobs.ExistsAsync(prefix + "00000000")).ShouldBeFalse();
			var length = await files.SaveAsync(run, report, null);
			length.ShouldBeGreaterThan(2L * HrWorkbookBuffer.BlockSize);
			var store = await sp.GetRequiredService<IDbContextProvider<IBlobStoringDbContext>>().GetDbContextAsync();
			store.ChangeTracker.Entries<DatabaseBlob>().ShouldBeEmpty();
			await sp.GetRequiredService<IRepository<HrReportRun, Guid>>().InsertAsync(run, true);
			await publish.CompleteAsync();
		}, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
		attempts.ShouldBe(2);
		using (var verify = units.Begin(requiresNew: true))
		{
			(await blobs.ExistsAsync(prefix + "00000002")).ShouldBeTrue();
			var reads = factory.SourceReads.WorkbookReads;
			var file = await files.OpenAsync(run, "excel", "test.xlsx");
			await using var download = file.Content;
			(factory.SourceReads.WorkbookReads - reads).ShouldBe(1);
			await download.CopyToAsync(Stream.Null);
			download.Position.ShouldBe(file.Length!.Value);
			(factory.SourceReads.WorkbookReads - reads).ShouldBe((int)Math.Ceiling(download.Length / (double)HrWorkbookBuffer.BlockSize));
			var blocks = sp.GetRequiredService<IHrWorkbookBlockStore>();
			await Should.ThrowAsync<InvalidOperationException>(() =>
				blocks.OpenAsync(Guid.NewGuid(), prefix + "00000000", CancellationToken.None));
			await Should.ThrowAsync<InvalidDataException>(() =>
				blocks.OpenAsync(tenantId, prefix + "99999999", CancellationToken.None));
			await verify.CompleteAsync();
		}
		await sp.GetRequiredService<HrReportingRetentionService>().PurgeAsync();
		using var check = units.Begin(requiresNew: true);
		for (var i = 0; i < 3; i++)
			(await blobs.ExistsAsync(prefix + i.ToString("D8"))).ShouldBeFalse();
		await check.CompleteAsync();
	}

	[HrReportingPostgresFact]
	public async Task Policy_Source_Excludes_Unclassified_Events_And_Private_Payroll_Reviews()
	{
		await PrepareIdentityAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var services = Factory.Services.CreateScope();
		var sp = services.ServiceProvider;
		using var tenant = sp.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = sp.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var marker = Guid.NewGuid().ToString("N");
		var events = sp.GetRequiredService<IRepository<HrAuditEvent, Guid>>();
		foreach (var (type, action) in new[]
		{
			("policy_assignment", "edited"), ("payroll_run", "locked"), ("payroll_run", "review_unchanged"),
			("hr_report_run", "report_queued"), ("employee_account", "created")
		})
		{
			await events.InsertAsync(new HrAuditEvent(Guid.NewGuid(), tenantId, null, type, Guid.NewGuid(),
				marker, action, null, null, DateTime.UtcNow, marker));
		}
		await uow.SaveChangesAsync();
		var reader = sp.GetRequiredService<HrReportPolicyRowReader>();
		var scope = new UserScopeContext { UserId = Guid.Parse(TestAuthHandler.TestUserId), TenantId = tenantId, IsAdmin = true };
		var rows = await reader.BuildRowsAsync(new HrReportRequestDto { Filters = new() }, scope);
		rows.Where(row => row["summary"] == marker).Select(row => row["action"]).OrderBy(x => x)
			.ShouldBe(new[] { "edited", "locked" });
		scope = new UserScopeContext { UserId = scope.UserId, TenantId = tenantId, MediumStageIds = [Factory.SeededMediumStageId] };
		var limited = await reader.BuildRowsAsync(new HrReportRequestDto { Filters = new() }, scope);
		limited.ShouldNotContain(row => row["summary"] == marker);
		await uow.CompleteAsync();
	}

	[HrReportingPostgresFact]
	public async Task Retention_preserves_held_report_pages_and_files_until_release()
	{
		await PrepareIdentityAsync();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var reports = services.GetRequiredService<IRepository<HrReportRun, Guid>>();
		var pages = services.GetRequiredService<IRepository<HrReportRunPage, Guid>>();
		var blobs = services.GetRequiredService<IBlobContainer>();
		var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
		var retention = ActivatorUtilities.CreateInstance<HrReportingRetentionService>(services, new ReportRetentionPolicy(config));
		var created = DateTimeOffset.UtcNow.AddDays(-8);
		var run = new HrReportRun(Guid.NewGuid(), school, Guid.Parse(TestAuthHandler.TestUserId), "Fixture", "table-export",
			1, "table:employee-table", "{}", "{}", "{}", created);
		run.Start(run.AttemptId, created).ShouldBeTrue();
		run.Complete(run.AttemptId, 1, "{}");
		run.AttachExport("pdf");
		var file = HrReportingWorkspaceAppService.BlobName(run, "pdf");
		var page = new HrReportRunPage(Guid.NewGuid(), school, run.Id, 1, "[{}]", run.ExpiresAt);
		using (var write = units.Begin(requiresNew: true, isTransactional: true))
		{
			await reports.InsertAsync(run, true);
			await pages.InsertAsync(page, true);
			await blobs.SaveAsync(file, new byte[] { 1, 2, 3 });
			await write.CompleteAsync();
		}
		config["ReportRetention:HeldSchools"] = school.ToString();
		await retention.PurgeAsync();
		using (var read = units.Begin(requiresNew: true))
		{
			(await blobs.ExistsAsync(file)).ShouldBeTrue();
			(await pages.GetAsync(page.Id)).RowsJson.ShouldBe("[{}]");
			(await reports.GetAsync(run.Id)).Status.ShouldBe("Completed");
			await read.CompleteAsync();
		}
		using (var response = await Client.GetAsync($"/api/hr/table-exports/{run.Id}/download"))
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		config["ReportRetention:HeldSchools"] = "none";
		await retention.PurgeAsync();
		await retention.PurgeAsync();
		using var verify = units.Begin(requiresNew: true);
		(await blobs.ExistsAsync(file)).ShouldBeFalse();
		(await pages.FindAsync(page.Id)).ShouldBeNull();
		(await reports.GetAsync(run.Id)).Status.ShouldBe("Expired");
		await verify.CompleteAsync();
	}

	[HrReportingPostgresFact]
	public async Task Retention_Should_Remove_Expired_Rows_And_Files_While_Keeping_History()
	{
		await PrepareIdentityAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var run = await PostAndReadAsync<HrReportRunDto>(Root, new HrReportCreateRunDto { TemplateId = "builtin:staff-directory", Revision = 1 });
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		await services.ServiceProvider.GetRequiredService<HrReportingRunJob>().ExecuteAsync(new() { RunId = run.Id, TenantId = tenantId, AttemptId = await AttemptAsync(run.Id) });
		var uows = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var blobs = services.ServiceProvider.GetRequiredService<IBlobContainer>();
		var names = new List<string>();
		var expiredId = Guid.NewGuid();
		var currentId = Guid.NewGuid();
		var currentName = "";
		using (var update = uows.Begin(requiresNew: true, isTransactional: true))
		{
			var db = await services.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			foreach (var id in new[] { expiredId, currentId })
			{
				var owner = Guid.NewGuid();
				var name = HrReportExportBackgroundJob.BuildBlobName(id, Guid.NewGuid(), tenantId, owner, "pdf");
				var job = new HrReportExportJob(id, tenantId, owner, "payroll", "pdf", "{}", "{}",
					DateTime.UtcNow.AddDays(id == expiredId ? -1 : 1));
				job.MarkCompleted(name, DateTime.UtcNow.AddDays(-8), 2, 3);
				db.Add(job);
				await blobs.SaveAsync(name, new byte[] { 1, 2, 3 });
				if (id == expiredId) names.Add(name);
				else currentName = name;
			}
			var stored = await db.Set<HrReportRun>().SingleAsync(x => x.Id == run.Id);
			stored.Status.ShouldBe("Completed");
			db.Entry(stored).Property(x => x.ExpiresAt).CurrentValue = DateTimeOffset.UtcNow.AddDays(-1);
			foreach (var format in new[] { "excel", "pdf" })
			{
				var name = HrReportingWorkspaceAppService.BlobName(stored, format);
				await blobs.SaveAsync(name, new byte[] { 1, 2, 3 }, overrideExisting: true); names.Add(name);
			}
			await update.CompleteAsync();
		}
		await services.ServiceProvider.GetRequiredService<HrReportingRetentionService>().PurgeAsync();
		var history = await GetAndReadAsync<HrReportRunDto>(Root + "/" + run.Id);
		history.Status.ShouldBe("Expired"); history.IsExpired.ShouldBeTrue(); history.Name.ShouldBe(run.Name);
		await Client.GetAsync(Root + "/" + run.Id + "/rows").ShouldRejectAsync(HRErrorCodes.ReportResultExpired);
		foreach (var name in names) (await blobs.ExistsAsync(name)).ShouldBeFalse();
		await services.ServiceProvider.GetRequiredService<HrReportingRetentionService>().PurgeAsync();
		(await blobs.ExistsAsync(currentName)).ShouldBeTrue();
		using var check = uows.Begin(requiresNew: true);
		var exports = services.ServiceProvider.GetRequiredService<IRepository<HrReportExportJob, Guid>>();
		var historyJob = await exports.GetAsync(expiredId);
		historyJob.BlobName.ShouldBeNull();
		historyJob.Status.ShouldBe(HrReportExportStatus.Completed);
		(await exports.GetAsync(currentId)).BlobName.ShouldBe(currentName);
		var pages = services.ServiceProvider.GetRequiredService<IRepository<HrReportRunPage, Guid>>();
		(await pages.CountAsync(x => x.RunId == run.Id)).ShouldBe(0);
		await check.CompleteAsync();
	}
	[HrReportingPostgresFact]
	public async Task PostgreSql_Reader_Should_Filter_And_Count_Beyond_20000_Staff_Rows()
	{
		await PrepareIdentityAsync();
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var uows = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		using (var seed = uows.Begin(requiresNew: true, isTransactional: true))
		{
			var db = await services.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var identifiers = ProtectedStaffFixture.Identifiers(services.ServiceProvider.GetRequiredService<ICurrentTenant>(),
				Guid.Parse(TestAuthHandler.TestTenantId), 25001, 0);
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				WITH clones AS MATERIALIZED (
				SELECT jsonb_populate_record(NULL::"AppEmployees", to_jsonb(source) || staff.fields || jsonb_build_object(
				  'Id', gen_random_uuid(), 'UserId', NULL, 'EmployeeCode', 'REPORT-BULK-' || n,
				  'Department', 'Reporting bulk acceptance', 'FirstName', 'Synthetic bulk staff',
				  'Email', NULL)) AS employee
				FROM (SELECT * FROM "AppEmployees" WHERE "TenantId" = {Guid.Parse(TestAuthHandler.TestTenantId)} AND NOT "IsDeleted" LIMIT 1) source
				CROSS JOIN jsonb_array_elements({identifiers}::jsonb) WITH ORDINALITY AS staff(fields, n)
				)
				INSERT INTO "AppEmployees" SELECT (employee).* FROM clones
				""");
			await seed.CompleteAsync();
		}
		try
		{
			var definition = HrReportingCatalogue.BuiltIns().Single(x => x.Id == "builtin:staff-directory").Definition;
			definition.Filters.Conditions = [new() { Field = "employeeCode", Operator = "equals", Value = "REPORT-BULK-25001" }];
			var input = new HrReportDesignerPreviewDto { Definition = definition, Parameters = new() { Departments = ["Reporting bulk acceptance"] } };
			var filtered = await PostAndReadAsync<HrReportingPreviewDto>("/api/hr/reports/designer-preview", input);
			filtered.TotalCount.ShouldBe(1);
			filtered.Rows.Single()["employeeCode"]!.ToString().ShouldBe("REPORT-BULK-25001");
			definition.Filters.Conditions.Clear(); definition.Layout = "summary"; definition.Groups = ["department"];
			definition.Summaries = [new() { Field = "employeeCode", Function = "distinct" }];
			var summary = await PostAndReadAsync<HrReportingPreviewDto>("/api/hr/reports/designer-preview", input);
			summary.Totals["rowCount"].ShouldBe(25001m); summary.Totals["distinct_employeeCode"].ShouldBe(25001m);
			var expected = await GetAndReadAsync<EmployeeListResponse>("/api/employees?page=1&pageSize=1");
			var export = await PostAndReadAsync<HrTableExportStatus>("/api/hr/table-exports", new HrTableExportRequest {
				Table = "employee-table", Query = JsonSerializer.SerializeToElement(new { }),
				Columns = [new() { Id = "fullName", Label = "Staff" }, new() { Id = "doi", Label = "Joining date" }]
			});
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			await services.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(new() { RunId = export.Id, TenantId = tenantId, AttemptId = await AttemptAsync(export.Id) });
			var completed = await GetAndReadAsync<HrTableExportStatus>("/api/hr/table-exports/" + export.Id);
			completed.Status.ShouldBe("Completed", completed.Error); completed.RowCount.ShouldBe(expected.TotalCount); completed.RowCount.ShouldBeGreaterThan(25000);
			var bytes = await Client.GetByteArrayAsync("/api/hr/table-exports/" + export.Id + "/download");
			using (var workbook = new XLWorkbook(new MemoryStream(bytes)))
			{
				workbook.Worksheet("Report").LastRowUsed()!.RowNumber().ShouldBe(expected.TotalCount + 5);
				workbook.Worksheet("Report").Column(2).CellsUsed().ShouldContain(x => x.DataType == XLDataType.DateTime);
				using var check = uows.Begin(requiresNew: true);
				var context = await services.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				var expectedCodes = await context.Set<Employee>().Where(x => x.Department == "Reporting bulk acceptance")
					.OrderBy(x => x.FirstName).ThenBy(x => x.LastName).ThenBy(x => x.Id)
					.Select(x => x.EmployeeCode).ToListAsync();
				var exportedCodes = workbook.Worksheet("Report").Column(1).CellsUsed()
					.Select(x => x.GetString().Split(' ')[^1]).Where(x => x.StartsWith("REPORT-BULK-", StringComparison.Ordinal)).ToList();
				expectedCodes.Count.ShouldBe(25001);
				exportedCodes.ShouldBe(expectedCodes);
				await check.CompleteAsync();
			}
			using (var change = uows.Begin(requiresNew: true, isTransactional: true))
			{
				var db = await services.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"AppEmployees\" SET \"FirstName\" = 'Changed after export' WHERE \"TenantId\" = {tenantId} AND \"Department\" = 'Reporting bulk acceptance'");
				await change.CompleteAsync();
			}
			(await Client.GetByteArrayAsync("/api/hr/table-exports/" + export.Id + "/download")).ShouldBe(bytes);
		}
		finally
		{
			using var cleanup = uows.Begin(requiresNew: true, isTransactional: true);
			var db = await services.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			await db.Set<Employee>().Where(x => x.Department == "Reporting bulk acceptance" && x.EmployeeCode.StartsWith("REPORT-BULK-")).ExecuteDeleteAsync();
			await cleanup.CompleteAsync();
		}
	}
	[HrReportingPostgresFact]
	public async Task Payroll_Registers_Should_Reconcile_With_Issued_Evidence_And_Label_Saved_Drafts()
	{
		await PrepareIdentityAsync();
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		var workflow = new EsiPayrollWorkflowScenario(Factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(Factory, "Synthetic Reporting School", "Synthetic Test Road, Ahmedabad");
		const string settingsUrl = "/api/payroll/payslip-settings";
		var settings = await workflow.Api.GetFromJsonAsync<PayslipSettingsDto>(settingsUrl, JsonOptions);
		settings.ShouldNotBeNull();
		settings.IdempotencyKey = Guid.NewGuid();
		using var savedSettings = await workflow.Api.PutAsJsonAsync(settingsUrl, settings, JsonOptions);
		await EsiPayrollWorkflowScenario.RequireSuccess(savedSettings);
		var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		await workflow.ConfigureAsync(true);
		var issued = await EmployeeTestHelper.CreateEmployeeAsync(workflow.Api, "ReportingIssued", dateOfJoining: month);
		await workflow.EnrollAsync(issued.Id, "1234567890");
		await workflow.SaveCompensationAsync(issued.Id, month, "GROSS", 10000m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(issued.Id));
		await workflow.SeedAttendanceAsync(issued.Id, month);
		var calculated = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(calculated.Id, issued.Id, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(calculated.Id, issued.Id, month));
		var documents = (await workflow.Api.GetFromJsonAsync<List<PayslipDocumentDto>>($"/api/payroll/payslip-documents?employeeId={issued.Id}&monthYear={month:yyyy-MM}", JsonOptions))!;
		documents.Count.ShouldBe(1);
		var originalPdf = await workflow.Api.GetByteArrayAsync($"/api/payroll/payslip-documents/{documents[0].Id}/pdf");
		var draft = await EmployeeTestHelper.CreateEmployeeAsync(workflow.Api, "ReportingDraft", dateOfJoining: month);
		await workflow.EnrollAsync(draft.Id, "2345678901");
		await workflow.SaveCompensationAsync(draft.Id, month, "GROSS", 8000m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(draft.Id));
		await workflow.SeedAttendanceAsync(draft.Id, month);
		await workflow.CalculateAsync(month);
		var definition = HrReportingCatalogue.BuiltIns().Single(x => x.Id == "builtin:salary-register").Definition;
		var input = new HrReportDesignerPreviewDto { Definition = definition, Parameters = new() { Period = "month", Month = month.ToString("yyyy-MM"), EmployeeIds = [issued.Id, draft.Id] } };
		var finalized = await PostAndReadAsync<HrReportingPreviewDto>("/api/hr/reports/designer-preview", input);
		finalized.Rows.Count.ShouldBe(1); finalized.Totals["totalEarnings"].ShouldBe(10000m); finalized.Totals["netPay"].ShouldBe(9925m);
		input.Parameters.IncludeDrafts = true;
		var rejectedDrafts = await Client.PostAsJsonAsync("/api/hr/reports/designer-preview", input, JsonOptions);
		await rejectedDrafts.ShouldRejectAsync(HRErrorCodes.ReportDesignInvalid);
		(await rejectedDrafts.Content.ReadAsStringAsync()).ShouldContain("The template does not expose this run parameter.");
		input.Parameters.IncludeDrafts = false;
		input.Definition = HrReportingCatalogue.BuiltIns().Single(x => x.Id == "builtin:salary-components").Definition;
		var components = await PostAndReadAsync<HrReportingPreviewDto>("/api/hr/reports/designer-preview", input);
		components.Columns.ShouldContain(x => x.Id.StartsWith("Earning:") && x.Type == "money");
		components.Columns.ShouldContain(x => x.Id.StartsWith("Deduction:") && x.Type == "money");
		(await workflow.Api.GetByteArrayAsync($"/api/payroll/payslip-documents/{documents[0].Id}/pdf")).ShouldBe(originalPdf);
	}
	private async Task PrepareIdentityAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var services = Factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId); var userId = Guid.Parse(TestAuthHandler.TestUserId);
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var users = services.ServiceProvider.GetRequiredService<IRepository<IdentityUser, Guid>>();
		if (await users.FindAsync(userId) == null) await users.InsertAsync(new IdentityUser(userId, "reporting-test", "reporting-test@example.invalid", tenantId));
		await uow.CompleteAsync();
	}
	[HrReportingPostgresFact]
	public async Task Materialization_Should_Be_Stable_After_Source_Changes_And_Page_Across_Jsonb_Chunks()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var userId = Guid.Parse(TestAuthHandler.TestUserId); var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var services = Factory.Services.CreateScope())
		{
			using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var users = services.ServiceProvider.GetRequiredService<IRepository<IdentityUser, Guid>>();
			if (await users.FindAsync(userId) == null) await users.InsertAsync(new IdentityUser(userId, "reporting-test", "reporting-test@example.invalid", tenantId));
			await uow.CompleteAsync();
		}
		var creation = await Client.PostAsJsonAsync(Root, new HrReportCreateRunDto { TemplateId = "builtin:staff-directory", Revision = 1 }, JsonOptions);
		creation.StatusCode.ShouldBe(HttpStatusCode.OK);
		var run = (await creation.Content.ReadFromJsonAsync<HrReportRunDto>(JsonOptions))!;
		using (var services = Factory.Services.CreateScope())
			await services.ServiceProvider.GetRequiredService<HrReportingRunJob>().ExecuteAsync(new() { RunId = run.Id, TenantId = tenantId, AttemptId = await AttemptAsync(run.Id) });
		var completed = (await Client.GetFromJsonAsync<HrReportRunDto>(Root + "/" + run.Id, JsonOptions))!;
		completed.Status.ShouldBe("Completed", completed.ErrorMessage); completed.RowCount.ShouldBeGreaterThan(0);
		var before = await Client.GetStringAsync(Root + "/" + run.Id + "/rows");
		var files = new Dictionary<string, byte[]>();
		foreach (var format in new[] { "excel", "pdf" })
		{
			(await Client.PostAsync(Root + "/" + run.Id + "/exports?format=" + format, null)).EnsureSuccessStatusCode();
			using var services = Factory.Services.CreateScope();
			await services.ServiceProvider.GetRequiredService<HrReportingRenderJob>().ExecuteAsync(new() { RunId = run.Id, TenantId = tenantId, Format = format });
			files[format] = await Client.GetByteArrayAsync(Root + "/" + run.Id + "/download?format=" + format);
		}
		Guid capturedId;
		Guid chunkedRunId;
		var incompleteRunId = Guid.NewGuid();
		using (var services = Factory.Services.CreateScope())
		{
			using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var stored = await services.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>().GetAsync(run.Id);
			capturedId = JsonSerializer.Deserialize<HrReportingResult>(stored.ResultJson, HrReportingEngine.Json)!.EmployeeIds.First();
			var db = await services.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var employee = await db.Set<Employee>().SingleAsync(x => x.Id == capturedId);
			db.Entry(employee).Property(x => x.FirstName).CurrentValue = "Changed after capture";
			var captured = JsonSerializer.Deserialize<HrReportingResult>(stored.ResultJson, HrReportingEngine.Json)!;
			var chunked = new HrReportRun(Guid.NewGuid(), tenantId, userId, "Chunk pagination", stored.TemplateId, stored.Revision, stored.DataSource, stored.DefinitionJson, stored.ParametersJson, stored.ScopeJson, DateTimeOffset.UtcNow);
			chunked.Start(chunked.AttemptId, DateTimeOffset.UtcNow);
			chunked.Complete(chunked.AttemptId, 250, JsonSerializer.Serialize(captured, HrReportingEngine.Json));
			await services.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>().InsertAsync(chunked, true);
			var pageRepository = services.ServiceProvider.GetRequiredService<IRepository<HrReportRunPage, Guid>>();
			for (var page = 0; page < 2; page++)
			{
				var values = Enumerable.Range(page * 200, page == 0 ? 200 : 50).Select(i => new Dictionary<string, object?> { ["employeeCode"] = i.ToString() }).ToList();
				await pageRepository.InsertAsync(new(Guid.NewGuid(), tenantId, chunked.Id, page, JsonSerializer.Serialize(values, HrReportingEngine.Json), chunked.ExpiresAt));
			}
			chunkedRunId = chunked.Id;
			var incomplete = new HrReportRun(incompleteRunId, tenantId, userId, "Missing page", stored.TemplateId, stored.Revision,
				stored.DataSource, stored.DefinitionJson, stored.ParametersJson, stored.ScopeJson, DateTimeOffset.UtcNow);
			incomplete.Start(incomplete.AttemptId, DateTimeOffset.UtcNow);
			incomplete.Complete(incomplete.AttemptId, 1, chunked.ResultJson);
			await services.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>().InsertAsync(incomplete, true);
			await uow.CompleteAsync();
		}
		(await Client.GetStringAsync(Root + "/" + run.Id + "/rows")).ShouldBe(before);
		foreach (var (format, bytes) in files) (await Client.GetByteArrayAsync(Root + "/" + run.Id + "/download?format=" + format)).ShouldBe(bytes);
		await Task.WhenAll(RenderAgainAsync(run.Id, tenantId, "excel"), RenderAgainAsync(run.Id, tenantId, "excel"), RenderAgainAsync(run.Id, tenantId, "pdf"));
		foreach (var (format, bytes) in files) (await Client.GetByteArrayAsync(Root + "/" + run.Id + "/download?format=" + format)).ShouldBe(bytes);
		var crossing = (await Client.GetFromJsonAsync<HrReportResultPageDto>(Root + "/" + chunkedRunId + "/rows?page=2&pageSize=125", JsonOptions))!;
		crossing.Rows.Count.ShouldBe(125); crossing.TotalCount.ShouldBe(250);
		crossing.Rows.First()["employeeCode"]!.ToString().ShouldBe("125"); crossing.Rows.Last()["employeeCode"]!.ToString().ShouldBe("249");
		await RenderAgainAsync(chunkedRunId, tenantId, "excel");
		var bytesAcrossPages = await Client.GetByteArrayAsync(Root + "/" + chunkedRunId + "/download?format=excel");
		using (var workbook = new XLWorkbook(new MemoryStream(bytesAcrossPages)))
		{
			var sheet = workbook.Worksheet(1);
			sheet.Row(205).CellsUsed().Any(cell => cell.GetString() == "199").ShouldBeTrue();
			sheet.Row(255).CellsUsed().Any(cell => cell.GetString() == "249").ShouldBeTrue();
		}
		using (var missing = await Client.GetAsync(Root + "/" + incompleteRunId + "/rows"))
			(await missing.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.ReportDesignInvalid);
		await RenderAgainAsync(incompleteRunId, tenantId, "excel");
		using (var incompleteFile = await Client.GetAsync(Root + "/" + incompleteRunId + "/download?format=excel"))
			incompleteFile.IsSuccessStatusCode.ShouldBeFalse();
		var criteria = new HrReportTableQueryDto {
			Filters = [new() { Column = "employeeCode", Type = "startsWith", Value = JsonSerializer.SerializeToElement("2") }],
			Sorts = [new() { Column = "employeeCode", Direction = "desc" }] };

		using (var missing = await Client.PostAsJsonAsync(Root + "/" + incompleteRunId + "/rows/query", new HrReportTablePageQueryDto { Criteria = criteria }, JsonOptions))
			(await missing.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.ReportDesignInvalid);
		var expected = Enumerable.Range(0, 250).Select(i => i.ToString()).Where(code => code.StartsWith("2", StringComparison.Ordinal)).OrderByDescending(code => code, StringComparer.OrdinalIgnoreCase).ToList();
		var filtered = await PostAndReadAsync<HrReportResultPageDto>(Root + "/" + chunkedRunId + "/rows/query", new HrReportTablePageQueryDto { Page = 2, PageSize = 25, Criteria = criteria });
		filtered.TotalCount.ShouldBe(expected.Count);
		filtered.Rows.Select(row => row["employeeCode"]!.ToString()).ShouldBe(expected.Skip(25).Take(25));
		var exportRequest = new HrTableExportRequest { Table = "hr-generated-report", Query = JsonSerializer.SerializeToElement(new { runId = chunkedRunId, criteria }, JsonOptions), Columns = [new() { Id = "employeeCode", Label = "Code" }] };
		var export = await PostAndReadAsync<HrTableExportStatus>("/api/hr/table-exports", exportRequest);
		using (var services = Factory.Services.CreateScope())
			await services.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(new() { RunId = export.Id, TenantId = tenantId, AttemptId = await AttemptAsync(export.Id) });
		var filteredBytes = await Client.GetByteArrayAsync("/api/hr/table-exports/" + export.Id + "/download");
		using (var workbook = new XLWorkbook(new MemoryStream(filteredBytes)))
		{
			var sheet = workbook.Worksheets.First();
			var header = sheet.RowsUsed().Single(row => row.Cell(1).GetString() == "Code");
			var exported = sheet.RowsUsed().Where(row => row.RowNumber() > header.RowNumber()).Select(row => row.Cell(1).GetString()).Where(expected.Contains).ToList();
			exported.ShouldBe(expected);
		}
		using (var denied = Factory.CreateClient())
		{
			denied.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
			await denied.PostAsJsonAsync(Root + "/" + chunkedRunId + "/rows/query", new HrReportTablePageQueryDto { Criteria = criteria }, JsonOptions).ShouldDenyWithoutDataAsync("employeeId");
		}
		// A different tenant must not retrieve a captured run, even with the same action permissions.
		using var other = await Factory.CreateOtherSchoolAdminAsync();
		await other.GetAsync(Root + "/" + run.Id).ShouldDenyWithoutDataAsync("templateId");
	}
	[HrReportingPostgresFact]
	public async Task Filtered_page_should_bound_allocations_and_preserve_stable_ties_across_batches()
	{
		await PrepareIdentityAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var source = await PostAndReadAsync<HrReportRunDto>(Root, new HrReportCreateRunDto { TemplateId = "builtin:staff-directory", Revision = 1 });
		var id = Guid.NewGuid();
		var wide = Environment.GetEnvironmentVariable("HR_REPORTING_WIDE") == "1";
		var count = wide ? 60000 : 10000;
		using (var services = Factory.Services.CreateScope())
		{
			var provider = services.ServiceProvider;
			using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = provider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var runs = provider.GetRequiredService<IRepository<HrReportRun, Guid>>();
			var stored = await runs.GetAsync(source.Id);
			var run = new HrReportRun(id, tenantId, stored.OwnerUserId, "Large directory", stored.TemplateId, stored.Revision,
				stored.DataSource, stored.DefinitionJson, stored.ParametersJson, stored.ScopeJson, DateTimeOffset.UtcNow);
			var result = new HrReportingResult { Columns = HrReportingCatalogue.Datasets().Single(d => d.Id == "employee").Fields };
			run.Start(run.AttemptId, DateTimeOffset.UtcNow);
			run.Complete(run.AttemptId, count, JsonSerializer.Serialize(result, JsonOptions));
			await runs.InsertAsync(run, true);
			var pages = provider.GetRequiredService<IRepository<HrReportRunPage, Guid>>();
			foreach (var indices in Enumerable.Range(0, count).Chunk(HrReportingEngine.StoredPageSize))
			{
				var rows = indices.Select(i => new {
					employeeCode = $"ID{i:00000}", employeeName = wide ? Guid.NewGuid().ToString() : "Synthetic staff",
					department = i % 3 == 0 ? "South" : "North", designation = $"Grade {i % 7}",
					email = wide ? $"{Guid.NewGuid()}@example.invalid" : "example@example.invalid", status = "Active",
					dateOfJoining = "2026-01-01", mobileNo = "", gender = "", dateOfBirth = "", leavingDate = "", statusEffectiveDate = ""
				});
				await pages.InsertAsync(new(Guid.NewGuid(), tenantId, id, indices[0] / HrReportingEngine.StoredPageSize,
					JsonSerializer.Serialize(rows, JsonOptions), run.ExpiresAt));
			}
			await uow.CompleteAsync();
		}

		var criteria = new HrReportTableQueryDto {
			Filters = [new() { Column = "department", Type = "equals", Value = JsonSerializer.SerializeToElement("North") }],
			Sorts = [new() { Column = "designation", Direction = "desc" }, new() { Column = "department", Direction = "asc" }] };
		var expected = Enumerable.Range(0, count).Where(i => i % 3 != 0).OrderByDescending(i => i % 7).ToArray();
		async Task CheckPage(int page)
		{
			var request = new HrReportTablePageQueryDto { Page = page, PageSize = 50, Criteria = criteria };
			var response = await PostAndReadAsync<HrReportResultPageDto>($"{Root}/{id}/rows/query", request);
			response.TotalCount.ShouldBe(expected.Length);
			response.Rows.Select(x => x["employeeCode"]!.ToString()).ShouldBe(expected.Skip((page - 1) * 50).Take(50).Select(i => $"ID{i:00000}"));
		}
		await CheckPage(1);
		// A control page on the same endpoint includes authorization, scope, serialization
		// and the ordinary 50-row read. Measure the incremental cost of the full scan.
		var controls = new List<long>();
		var allocations = new List<long>();
		var durations = new List<double>();
		for (var sample = 0; sample < 20; sample++)
		{
			if (sample % 4 == 0)
			{
				var initial = GC.GetTotalAllocatedBytes(true);
				var request = new HrReportTablePageQueryDto { Page = 2, PageSize = 50, Criteria = new() };
				var control = await PostAndReadAsync<HrReportResultPageDto>($"{Root}/{id}/rows/query", request);
				controls.Add(GC.GetTotalAllocatedBytes(true) - initial);
				control.TotalCount.ShouldBe(count);
				control.Rows.Count.ShouldBe(50);
			}
			var before = GC.GetTotalAllocatedBytes(true);
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			await CheckPage(2);
			durations.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
			allocations.Add(GC.GetTotalAllocatedBytes(true) - before);
		}
		output.WriteLine($"Filtered {count} rows: {allocations.Min()} B minimum, control {controls.Min()} B, {string.Join(", ", durations.Select(x => x.ToString("F1")))} ms.");
		await CheckPage(134);
		await CheckPage(count / 50 + 1);
		async Task CheckExport(bool interrupt = false, bool retry = false)
		{
			var columns = new List<HrTableExportColumn> { new() { Id = "employeeCode", Label = "Code" } };
			if (wide)
				foreach (var field in new[] { "employeeName", "department", "designation", "email", "dateOfJoining" })
					columns.Add(new() { Id = field, Label = field });
			var export = await PostAndReadAsync<HrTableExportStatus>("/api/hr/table-exports", new HrTableExportRequest
			{
				Table = "hr-generated-report", Query = JsonSerializer.SerializeToElement(new { runId = id, criteria }, JsonOptions),
				Columns = columns
			});
			factory.SourceReads.RunId = id;
			factory.PageSaves.RunId = export.Id;
			factory.PageSaves.Batches = 0;
			factory.PageSaves.FailOnBatch = interrupt || retry ? 2 : null;
			factory.PageSaves.SerializationFailure = retry;
			factory.PageSaves.MeasureHeap = wide && !interrupt;
			var initialHeap = factory.PageSaves.MeasureHeap ? GC.GetTotalMemory(true) : 0;
			var reads = factory.SourceReads.Count;
			var timer = System.Diagnostics.Stopwatch.StartNew();
			var allocated = GC.GetTotalAllocatedBytes(true);
			using (var services = Factory.Services.CreateScope())
				await services.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(new()
					{ RunId = export.Id, TenantId = tenantId, AttemptId = await AttemptAsync(export.Id) });
			var sourceReads = factory.SourceReads.Count - reads;
			if (interrupt)
			{
				factory.PageSaves.Batches.ShouldBe(2);
				using var verify = Factory.Services.CreateScope();
				var provider = verify.ServiceProvider;
				using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(tenantId);
				using var uow = provider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
				var db = await provider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				(await db.Set<HrReportRunPage>().AnyAsync(x => x.RunId == export.Id)).ShouldBeFalse();
				var failed = await db.Set<HrReportRun>().SingleAsync(x => x.Id == export.Id);
				failed.Status.ShouldBe("Failed");
				failed.ExcelReady.ShouldBeFalse();
				await uow.CompleteAsync();
				return;
			}
			output.WriteLine($"Export {expected.Length} rows: {timer.ElapsedMilliseconds} ms, {GC.GetTotalAllocatedBytes(true) - allocated} B, {sourceReads} source reads.");
			if (wide) output.WriteLine($"Managed heap change at first save: {factory.PageSaves.FirstSaveHeap - initialHeap} B.");
			using (var book = new XLWorkbook(new MemoryStream(await Client.GetByteArrayAsync($"/api/hr/table-exports/{export.Id}/download"))))
			{
				var sheet = book.Worksheets.First();
				book.Worksheets.Last().CellsUsed().Any(cell => cell.GetString() == $"Rows: {expected.Length}").ShouldBeTrue();
				var header = sheet.RowsUsed().Single(row => row.Cell(1).GetString() == "Code");
				var codes = sheet.RowsUsed().Where(row => row.RowNumber() > header.RowNumber())
					.Select(row => row.Cell(1).GetString()).Where(code => code.StartsWith("ID", StringComparison.Ordinal));
				codes.ShouldBe(expected.Select(i => $"ID{i:00000}"));
			}
			if (retry)
			{
				factory.PageSaves.Batches.ShouldBe(2 + (expected.Length + 1999) / 2000);
				sourceReads.ShouldBeInRange(2, 16);
			}
			else sourceReads.ShouldBeInRange(1, 8);
		}
		await CheckExport();
		await CheckExport(retry: true);
		await CheckExport(interrupt: true);
		criteria.Sorts.Clear();
		expected = expected.Order().ToArray();
		await CheckPage(130);
		await CheckExport();
		await CheckExport(interrupt: true);
		output.WriteLine($"Peak tracked output pages: {factory.PageSaves.PeakPages}");
		factory.PageSaves.PeakPages.ShouldBeInRange(1, 10);
		criteria.Search = "id099";
		expected = expected.Where(i => i is >= 9900 and < 10000).ToArray();
		await CheckPage(2);
		// Allocation counters include the entire test host. Compare the quietest warm samples.
		(allocations.Min() - controls.Min()).ShouldBeLessThan(2500L * count);
	}
	private async Task RenderAgainAsync(Guid runId, Guid tenantId, string format)
	{
		using var services = Factory.Services.CreateScope();
		await services.ServiceProvider.GetRequiredService<HrReportingRenderJob>().ExecuteAsync(new() { RunId = runId, TenantId = tenantId, Format = format });
	}
	private async Task<Guid> AttemptAsync(Guid id)
	{
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var run = await services.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>().GetAsync(id);
		await uow.CompleteAsync(); return run.AttemptId;
	}
}
