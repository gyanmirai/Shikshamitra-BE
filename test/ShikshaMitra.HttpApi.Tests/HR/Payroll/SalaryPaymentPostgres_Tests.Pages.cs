using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.HR.Payroll;

internal sealed class SalaryPageProbe : DbCommandInterceptor
{
	public ConcurrentQueue<int> BankRows { get; } = new();
	public ConcurrentQueue<int> PayrollRows { get; } = new();

	public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData data, InterceptionResult result)
	{
		var sql = command.CommandText;
		if (sql.StartsWith("SELECT", StringComparison.Ordinal))
		{
			if (sql.Contains("AppEmployeePayrollDetails", StringComparison.Ordinal)) BankRows.Enqueue(data.ReadCount);
			if (sql.Contains("HR_SalarySlips", StringComparison.Ordinal)) PayrollRows.Enqueue(data.ReadCount);
		}
		return result;
	}
}

public partial class SalaryPaymentPostgres_Tests
{
	private async Task MeasurePageSizesAsync(SalaryPaymentPostgresFactory factory, HttpClient api, string month, Guid employeeId)
	{
		const int seed = 6;
		const int size = 25;
		var start = 1;
		var waves = Environment.GetEnvironmentVariable("SALARY_PAYMENT_BENCHMARK") == "1" ? 50 : 2;
		var counts = new List<int>();
		var returned = new List<int>();
		var url = $"{Root}?monthYear={month}&status=unpaid&skipCount=0&maxResultCount={size}";
		foreach (var population in new[] { 100, 500, 1000, 1006 })
		{
			await InTenantAsync(factory, async services =>
			{
				var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				await CopyPayslipAsync(db, employeeId, start, population - seed);
			});
			start = population - seed + 1;
			if (population == 1006) break;

			factory.PageProbe.BankRows.Clear();
			factory.PageProbe.PayrollRows.Clear();
			await MeasureAsync(population, "page", url);
			// EF counts the final unsuccessful Read() as well.
			factory.PageProbe.BankRows.ShouldNotBeEmpty();
			factory.PageProbe.BankRows.ShouldAllBe(n => n <= size + 1);
			factory.PageProbe.PayrollRows.ShouldNotBeEmpty();
			factory.PageProbe.PayrollRows.ShouldAllBe(n => n <= size + 1);
			await MeasureAsync(population, "masked", url + "&sorting=maskedAccountNumber%20desc" +
				"&filters[0].column=sheetIssue&filters[0].type=equals&filters[0].value=Ready");
		}
		counts.ShouldAllBe(x => x < 40);
		counts.Max().ShouldBeLessThanOrEqualTo(counts.Min() + 2, "The first page must not issue extra SQL per staff member.");
		returned.ShouldAllBe(x => x == size, "One page should never contain the entire month.");

		async Task MeasureAsync(int population, string kind, string path)
		{
			var before = factory.Barrier.ReadCounts.Selects;
			var first = await SampleAsync(path);
			counts.Add(factory.Barrier.ReadCounts.Selects - before);
			first.Error.ShouldBeFalse();
			using var payload = JsonDocument.Parse(first.Body);
			returned.Add(payload.RootElement.GetProperty("items").GetArrayLength());
			var samples = new List<(double Elapsed, bool Error, bool Timeout)>();
			for (var i = 0; i < waves; i++)
			{
				foreach (var sample in await Task.WhenAll(SampleAsync(path), SampleAsync(path)))
					samples.Add((sample.Elapsed, sample.Error, sample.Timeout));
			}
			var times = samples.Select(x => x.Elapsed).Order().ToArray();
			double P(double percentile) => times[(int)Math.Ceiling(percentile * times.Length) - 1];
			output.WriteLine($"Salary {kind} staff={population} returned={returned[^1]} firstMs={first.Elapsed:F1} selects={counts[^1]} bytes={first.Body.Length} " +
				$"n={times.Length} concurrency=2 p50={P(.50):F1} p95={P(.95):F1} p99={P(.99):F1} " +
				$"errors={samples.Count(x => x.Error)} timeouts={samples.Count(x => x.Timeout)}");
			samples.ShouldAllBe(x => !x.Error);
		}
		async Task<(double Elapsed, byte[] Body, bool Error, bool Timeout)> SampleAsync(string path)
		{
			var watch = Stopwatch.StartNew();
			try
			{
				using var response = await api.GetAsync(path);
				var bytes = await response.Content.ReadAsByteArrayAsync();
				return (watch.Elapsed.TotalMilliseconds, bytes, !response.IsSuccessStatusCode, false);
			}
			catch (OperationCanceledException) { return (watch.Elapsed.TotalMilliseconds, [], true, true); }
			catch (HttpRequestException) { return (watch.Elapsed.TotalMilliseconds, [], true, false); }
		}
	}
}
