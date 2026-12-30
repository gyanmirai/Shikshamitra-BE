using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingPostgres_Tests
{
	[HrReportingPostgresFact]
	public async Task Onboarding_column_pages_should_bound_application_reads_as_the_school_grows()
	{
		await PrepareIdentityAsync();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var prefix = "OB" + Guid.NewGuid().ToString("N")[..10];
		var start = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
		const int size = 20;
		const int concurrency = 2;
		const int samples = 20;
		var inserted = 0;
		var readsPerScale = new List<int>();
		foreach (var count in new[] { 500, 2_000, 10_000 })
		{
			foreach (var batch in Enumerable.Range(inserted, count - inserted).Chunk(500))
			{
				using var scope = Factory.Services.CreateScope();
				using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school);
				using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
				var repository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeApplication, Guid>>();
				await repository.InsertManyAsync(batch.Select(i => new EmployeeApplication(
					Guid.NewGuid(), school, $"{prefix}-{i}", Guid.NewGuid().ToString("N"), null,
					start.AddSeconds(i), start.AddDays(-1), "Synthetic", null, $"Candidate{i}",
					$"{prefix}{i}@example.invalid", null, "Teacher", "Academics")));
				await unit.CompleteAsync();
			}
			inserted = count;
			var threshold = count / 120 * 60;
			var matches = count - threshold;
			var criteria = new HrReportTableQueryDto
			{
				Filters = [
					new() { Column = "status", Type = "equals", Value = JsonSerializer.SerializeToElement(0) },
					new() { Column = "tokenExpiresAt", Type = "after", Value = JsonSerializer.SerializeToElement(start.AddSeconds(threshold)) }
				],
				Sorts = [new() { Column = "tokenExpiresAt", Direction = "desc" }]
			};
			async Task<double> ReadAsync(int offset)
			{
				var request = new HrOperationalTableQueryRequest
				{
					Table = "employee-onboarding-table", Query = JsonSerializer.SerializeToElement(new { search = prefix }),
					Offset = offset, Size = size, Criteria = criteria
				};
				var before = Stopwatch.GetTimestamp();
				using var response = await Client.PostAsJsonAsync("/api/hr/table-query", request, JsonOptions);
				var elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
				response.EnsureSuccessStatusCode();
				var page = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
				page.GetProperty("totalCount").GetInt32().ShouldBe(matches);
				page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("applicationNumber").GetString())
					.ShouldBe(Enumerable.Range(threshold, matches).Reverse().Skip(offset).Take(size).Select(i => $"{prefix}-{i}"));
				return elapsed;
			}

			var first = await ReadAsync(0);
			await ReadAsync(matches - 1);
			var offsets = new[] { 0, matches / 2, matches - size, matches - 3 };
			var timings = new List<double>();
			var reads = factory.SourceReads.OnboardingReads;
			var allocated = GC.GetTotalAllocatedBytes();
			for (var i = 0; i < samples; i += concurrency)
				timings.AddRange(await Task.WhenAll(Enumerable.Range(i, concurrency).Select(n => ReadAsync(offsets[n % offsets.Length]))));
			allocated = (GC.GetTotalAllocatedBytes() - allocated) / samples;
			reads = factory.SourceReads.OnboardingReads - reads;
			readsPerScale.Add(reads);
			timings.Sort();
			double Percentile(double p) => timings[(int)Math.Ceiling(p * samples) - 1];
			output.WriteLine($"Onboarding rows={count} samples={samples} concurrency={concurrency} firstMs={first:F1} " +
				$"p50={Percentile(.50):F1} p95={Percentile(.95):F1} p99={Percentile(.99):F1} " +
				$"applicationReads={(double)reads / samples:F1} allocatedBytes={allocated}");
		}
		// One scoped count, one matching count and one page, regardless of depth or population.
		readsPerScale.ShouldAllBe(reads => reads >= samples && reads <= 3 * samples);
	}
}
