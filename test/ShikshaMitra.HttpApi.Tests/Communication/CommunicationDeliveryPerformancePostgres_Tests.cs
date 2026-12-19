using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Communication;

public sealed class CommunicationDeliveryPostgresFactAttribute : FactAttribute
{
	public const string ConnectionVariable = "COMMUNICATION_DELIVERY_TEST_POSTGRES";

	public CommunicationDeliveryPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
			Skip = "Set COMMUNICATION_DELIVERY_TEST_POSTGRES to a new empty loopback communication_tests_* database.";
	}
}

public class CommunicationDeliveryPerformancePostgres_Tests(ITestOutputHelper output)
{
	[CommunicationDeliveryPostgresFact]
	public async Task Weekly_summary_translates_and_reconciles_under_representative_volume()
	{
		using var factory = new PerformanceFactory();
		using var client = factory.CreateClient();
		var year = factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		const int total = 12_000;
		const int inPeriod = 4_200;
		var url = $"/api/communication/dashboard/delivery-performance?academicYearId={year}";
		var coldStart = Stopwatch.GetTimestamp();
		var baseline = (await client.GetFromJsonAsync<CommunicationDeliveryPerformanceDto>(url))!;
		var coldMilliseconds = Stopwatch.GetElapsedTime(coldStart).TotalMilliseconds;
		var zone = TimeZoneInfo.FindSystemTimeZoneById(baseline.TimeZone);
		var start = TimeZoneInfo.ConvertTimeToUtc(baseline.FromDate.ToDateTime(TimeOnly.MinValue), zone);

		using (var scope = factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var campaignId = Guid.NewGuid();
			db.Add(new CommunicationCampaign(campaignId, tenantId)
			{
				AcademicYearId = year, CampaignType = "Notification",
				Title = "Synthetic performance campaign", Body = "Sample delivery benchmark"
			});
			await db.SaveChangesAsync();
			db.ChangeTracker.Clear();

			for (var batch = 0; batch < total; batch += 600)
			{
				for (var index = batch; index < Math.Min(batch + 600, total); index++)
				{
					var date = index < inPeriod ? start.AddDays(index % 7).AddHours(1) : start.AddDays(-1 - index % 90);
					var status = (index % 10) switch
					{
						0 => CommunicationDeliveryStatus.Failed,
						1 => CommunicationDeliveryStatus.Sent,
						_ => CommunicationDeliveryStatus.Delivered
					};
					db.Add(new DeliveryAttempt(Guid.NewGuid(), tenantId)
					{
						CampaignId = campaignId, CreationTime = date,
						Channel = (CommunicationChannelType)(index % 5), Status = status, Destination = "sample"
					});
				}
				await db.SaveChangesAsync();
				db.ChangeTracker.Clear();
			}
			await uow.CompleteAsync();
		}

		var warm = (await client.GetFromJsonAsync<CommunicationDeliveryPerformanceDto>(url))!;
		(warm.Totals.Attempts - baseline.Totals.Attempts).ShouldBe(inPeriod);
		(warm.Totals.Confirmed - baseline.Totals.Confirmed).ShouldBe(3_360);
		(warm.Totals.Exceptions - baseline.Totals.Exceptions).ShouldBe(420);
		(warm.Totals.Unconfirmed - baseline.Totals.Unconfirmed).ShouldBe(420);
		warm.Daily.Sum(day => day.Attempts).ShouldBe(warm.Totals.Attempts);
		warm.Channels.Sum(channel => channel.Attempts).ShouldBe(warm.Totals.Attempts);

		await Parallel.ForEachAsync(Enumerable.Range(0, 8),
			new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (_, ct) =>
			{
				var result = (await client.GetFromJsonAsync<CommunicationDeliveryPerformanceDto>(url, ct))!;
				result.Totals.Attempts.ShouldBe(warm.Totals.Attempts);
			});
		var durations = new double[40];
		await Parallel.ForEachAsync(Enumerable.Range(0, durations.Length),
			new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (index, ct) =>
			{
				var started = Stopwatch.GetTimestamp();
				var result = (await client.GetFromJsonAsync<CommunicationDeliveryPerformanceDto>(url, ct))!;
				durations[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				result.Totals.Attempts.ShouldBe(warm.Totals.Attempts);
			});

		Array.Sort(durations);
		var p95 = durations[(int)Math.Ceiling(durations.Length * .95) - 1];
		output.WriteLine($"PostgreSQL synthetic school: {total} attempts ({inPeriod} during the week), {durations.Length} requests, concurrency 4. " +
			$"p50={durations[durations.Length / 2]:F1} ms, p95={p95:F1} ms, p99={durations[^1]:F1} ms, error count=0. " +
			$"Initial request={coldMilliseconds:F1} ms; client is the in-process HTTP test host.");
	}

	private sealed class PerformanceFactory : ShikshaMitraApiTestFactory
	{
		protected override bool IncludeHrFixtures => false;

		protected override void ConfigureTestDatabase(IServiceCollection services)
		{
			var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(CommunicationDeliveryPostgresFactAttribute.ConnectionVariable));
			if (settings.Host is not ("127.0.0.1" or "localhost" or "::1") ||
				settings.Database?.StartsWith("communication_tests_", StringComparison.Ordinal) != true)
				throw new InvalidOperationException("Use a disposable loopback communication_tests_* database.");
			services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
				context.DbContextOptions.UseNpgsql(settings.ConnectionString)));
			using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
				.UseNpgsql(settings.ConnectionString).Options);
			database.GetService<IRelationalDatabaseCreator>().CreateTables();
		}
	}
}
