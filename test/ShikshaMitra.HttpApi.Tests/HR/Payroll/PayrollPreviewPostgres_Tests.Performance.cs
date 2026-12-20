using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Shouldly;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	private async Task MeasureInteractiveAsync(string month, PayrollPreviewStatusDto run)
	{
		const int concurrency = 4;
		const int rounds = 25;
		var register = $"/api/payroll/run/register?month={month}";
		var preview = $"{Previews}/{run.Id}";
		foreach (var endpoint in new[] { "start-reuse", "status", "page", "register-rows", "register" })
		{
			async Task<double> SampleAsync(int index)
			{
				var page = index % (run.EmployeeCount / 25);
				var path = endpoint switch
				{
					"status" => preview,
					"page" => $"{preview}/employees?pageSize=25&page={page}",
					"register-rows" => $"{register}&rowsOnly=true&page={page}",
					_ => $"{register}&page={page}"
				};
				var started = Stopwatch.GetTimestamp();
				// HttpClient buffers the entire response by default. Validate outside the timer.
				using var response = endpoint == "start-reuse"
					? await Client.PostAsJsonAsync(Previews, new { month })
					: await Client.GetAsync(path);
				var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				response.StatusCode.ShouldBe(endpoint == "start-reuse" ? HttpStatusCode.Accepted : HttpStatusCode.OK);
				if (endpoint is "start-reuse" or "status")
				{
					var status = (await response.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
					status.Id.ShouldBe(run.Id);
					status.Status.ShouldBe("SUCCEEDED");
					status.IsCurrent.ShouldBeTrue();
				}
				else
				{
					var result = (await response.Content.ReadFromJsonAsync<RunPayrollResponse>(JsonOptions))!;
					result.PreviewRunId.ShouldBe(run.Id);
					result.CurrentPage.ShouldBe(page);
					if (endpoint != "register-rows") result.TotalCount.ShouldBe(run.EmployeeCount);
					(endpoint == "register-rows" ? result.RegisterRows!.Count : result.Items.Count).ShouldBe(25);
				}
				return elapsed;
			}

			var warmup = await SampleAsync(0);
			var samples = new double[rounds * concurrency];
			for (var offset = 0; offset < samples.Length; offset += concurrency)
			{
				var batch = await Task.WhenAll(Enumerable.Range(offset, concurrency).Select(SampleAsync));
				batch.CopyTo(samples, offset);
			}
			Array.Sort(samples);
			double Percentile(int p) => samples[(int)Math.Ceiling(samples.Length * p / 100d) - 1];
			output.WriteLine($"PERFORMANCE TestServer {month} staff={run.EmployeeCount} endpoint={endpoint} " +
				$"warmup={warmup:F1}ms n={samples.Length} concurrency={concurrency} errors=0 timeouts=0 " +
				$"p50={Percentile(50):F1}ms p95={Percentile(95):F1}ms p99={Percentile(99):F1}ms");
			Percentile(95).ShouldBeLessThan(1000, endpoint);
		}
	}
}
