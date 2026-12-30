using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Concessions.Dtos;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.ConcessionRequests;

[Collection(ConcessionPerformanceCollection.Name)]
public partial class ConcessionPerformanceApi_Tests(ConcessionPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ConcessionRequestApiTestsBase(factory), IClassFixture<ConcessionPerformanceApiTestFactory>
{
	private const int Samples = 20;
	private const int Iterations = Samples + 1;
	private const int ReadConcurrency = 4;
	private static readonly byte[] EvidencePdf = CreateEvidencePdf();
	private readonly Dictionary<string, double> p95ByRoute = new(StringComparer.Ordinal);
	private readonly List<string> incompleteMetrics = [];
	private sealed record Sample(double Elapsed, double? App, double? Db, double? DbOpen, long? Commands,
		HttpStatusCode? Status, bool Timeout, byte[] Body);

	[ConcessionPerformanceFact]
	public async Task Measure_all_concession_request_routes()
	{
		var roster = await SeedRosterAsync();
		var year = Factory.SeededAcademicYearId;
		var draftPayers = roster.Payers.Take(Iterations).ToArray();
		var createPayers = roster.Payers.Skip(Iterations).Take(Iterations).ToArray();
		var rejectPayers = roster.Payers.Skip(Iterations * 2).Take(Iterations).ToArray();
		var deletePayers = roster.Payers.Skip(Iterations * 3).Take(Iterations).ToArray();
		using var checker = await CreateScopedCheckerClientAsync(managesRequester: true);
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, {HistoricalRequests} historical requests, " +
			$"{roster.Payers.Count} independent command payers, 12 installments per student, cold host + seed prerequisites={factory.ColdHostMilliseconds:F1}ms.");

		var worklist = $"{BaseUrl}/concession-applications?academicYearId={year}&boardId={Factory.SeededBoardId}" +
			$"&educationMediumId={Factory.SeededMediumId}&pageSize=25";
		var applications = await MeasureAsync("GET /api/concession-request/concession-applications",
			i => Client.GetAsync($"{worklist}&page={i % 4 + 1}"), ReadConcurrency);
		Read<ConcessionApplicationsDto>(applications[0]).TotalCount.ShouldBeGreaterThanOrEqualTo(HistoricalRequests);
		var searched = await MeasureAsync("GET /api/concession-request/concession-applications [search and sort]",
			i => Client.GetAsync($"{worklist}&page={i % 4 + 1}&search=ConcessionPerf&sortBy=studentIdentity&sortOrder=asc"), ReadConcurrency);
		Read<ConcessionApplicationsDto>(searched[0]).Items.ShouldNotBeEmpty();
		var review = await MeasureAsync("GET /api/concession-request/concession-applications [awaiting review]",
			i => checker.GetAsync($"{worklist}&page={i % 4 + 1}&tab=pending&awaitingMyReview=true"), ReadConcurrency);
		Read<ConcessionApplicationsDto>(review[0]).Items.ShouldNotBeEmpty();
		var typeRequests = await MeasureAsync("GET /api/concession-request/types/{typeId}/requests",
			i => Client.GetAsync($"{BaseUrl}/types/{roster.TypeId}/requests?academicYearId={year}&page={i % 4 + 1}&pageSize=25"), ReadConcurrency);
		Read<PagedResultDto<ConcessionTypeUsageRequestDto>>(typeRequests[0]).TotalCount.ShouldBeGreaterThanOrEqualTo(HistoricalRequests);
		var requestContexts = await MeasureAsync("GET /api/concession-request/context", i => Client.GetAsync(
			$"{BaseUrl}/context?academicYearId={year}&studentId={draftPayers[i].StudentId}&studentFeeStructureId={draftPayers[i].AssignmentId}" +
			$"&concessionPolicyId={roster.PolicyId}&concessionPolicyVersionId={roster.VersionId}"), ReadConcurrency);
		Read<ConcessionRequestContextDto>(requestContexts[0]).EligibleDueFees.Count.ShouldBe(12);
		await MeasureAsync("GET /api/concession-request/context [initial selection]", i => Client.GetAsync(
			$"{BaseUrl}/context?academicYearId={year}&studentId={draftPayers[i].StudentId}"), ReadConcurrency);
		var creates = await MeasureAsync("POST /api/concession-request/preview", i => Client.PostAsJsonAsync(
			$"{BaseUrl}/preview?academicYearId={year}", PreviewInput(roster, createPayers[i]), JsonOptions), ReadConcurrency);
		var created = (await MeasureAsync("POST /api/concession-request", i =>
		{
			var command = DraftInput(roster, createPayers[i]);
			command.PreviewFingerprint = Read<ConcessionRequestPreviewDto>(creates[i]).PreviewFingerprint;
			return Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={year}", command, JsonOptions);
		})).Select(Detail).ToArray();
		created.ShouldAllBe(x => x.Status == ConcessionRequestStatus.Pending);
		await MeasureAsync("POST /api/concession-requests/{id}/cancel", i => Client.PostAsJsonAsync(
			$"{ConcessionRequestsBaseUrl}/{created[i].ConcessionRequestId}/cancel", new CancelConcessionRequestDto
			{
				Reason = "Synthetic benchmark cancellation", RequestConcurrencyStamp = created[i].ConcurrencyStamp,
				IdempotencyKey = NewKey(),
			}, JsonOptions));

		var drafts = (await MeasureAsync("POST /api/concession-request/drafts", i => Client.PostAsJsonAsync(
			$"{BaseUrl}/drafts?academicYearId={year}", DraftInput(roster, draftPayers[i]), JsonOptions)))
			.Select(Detail).ToArray();
		var updated = (await MeasureAsync("PUT /api/concession-request/{id}", i => Client.PutAsJsonAsync(
			$"{BaseUrl}/{drafts[i].ConcessionRequestId}?academicYearId={year}", new UpdateConcessionRequestDto
			{
				StudentId = draftPayers[i].StudentId, StudentFeeStructureId = draftPayers[i].AssignmentId,
				ConcessionTypeId = roster.TypeId, ConcessionPolicyId = roster.PolicyId, ConcessionPolicyVersionId = roster.VersionId,
				FeeHeadConcessions = [new FeeHeadConcessionDto { FeeHeadId = roster.HeadId }],
				ConcurrencyStamp = drafts[i].ConcurrencyStamp, IdempotencyKey = NewKey(), Remarks = "Updated synthetic evidence",
			}, JsonOptions))).Select(Detail).ToArray();

		var stagedUrls = (await MeasureAsync("POST /api/concession-request/types/{typeId}/documents/{documentId}/file",
			_ => UploadAsync(roster))).Select(bytes => Read<ConcessionDocumentFileUploadResponseDto>(bytes).Url).ToArray();
		await MeasureAsync("GET /api/concession-request/staged-documents/{uploadId}/file",
			i => Client.GetAsync(stagedUrls[i]), ReadConcurrency);
		await MeasureAsync("PUT /api/concession-request/{id}/documents", i => Client.PutAsJsonAsync(
			$"{BaseUrl}/{updated[i].ConcessionRequestId}/documents", new UploadConcessionDocumentsDto
			{
				ConcurrencyStamp = updated[i].ConcurrencyStamp, IdempotencyKey = NewKey(),
				Documents = [new UploadConcessionDocumentEntryDto { DocumentId = roster.DocumentId, Url = stagedUrls[i], Status = 1 }],
			}, JsonOptions), expected: HttpStatusCode.NoContent);
		await MeasureAsync("GET /api/concession-request/{id}/documents/{documentId}/file", i => Client.GetAsync(
			$"{BaseUrl}/{updated[i].ConcessionRequestId}/documents/{roster.DocumentId}/file"), ReadConcurrency);
		var documented = (await MeasureAsync("GET /api/concession-request/{id}",
			i => Client.GetAsync($"{BaseUrl}/{updated[i].ConcessionRequestId}"), ReadConcurrency)).Select(Detail).ToArray();

		var submitPreviews = await PrepareAsync(async i =>
		{
			var input = PreviewInput(roster, draftPayers[i]);
			input.RequestId = documented[i].ConcessionRequestId;
			using var response = await Client.PostAsJsonAsync($"{BaseUrl}/preview?academicYearId={year}", input, JsonOptions);
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<ConcessionRequestPreviewDto>(JsonOptions))!;
		});
		var submitted = (await MeasureAsync("POST /api/concession-request/{id}/submit", i => Client.PostAsJsonAsync(
			$"{BaseUrl}/{documented[i].ConcessionRequestId}/submit", new SubmitConcessionRequestDto
			{
				ConcurrencyStamp = documented[i].ConcurrencyStamp, PreviewFingerprint = submitPreviews[i].PreviewFingerprint,
				IdempotencyKey = NewKey(),
			}, JsonOptions))).Select(Detail).ToArray();
		submitted.ShouldAllBe(x => x.Status == ConcessionRequestStatus.Pending);
		var studentHistory = await MeasureAsync("GET /api/concession-requests/{studentId}", i => Client.GetAsync(
			$"{ConcessionRequestsBaseUrl}/{draftPayers[i].StudentId}?academicYearId={year}&page=1&pageSize=10"), ReadConcurrency);
		Read<StudentConcessionRequestsDto>(studentHistory[0]).Items.ShouldNotBeEmpty();
		var contexts = (await MeasureAsync("GET /api/concession-request/{id}/approval-context", i => checker.GetAsync(
			$"{BaseUrl}/{submitted[i].ConcessionRequestId}/approval-context"), ReadConcurrency))
			.Select(Read<ConcessionApprovalContextDto>).ToArray();
		var approvalPreviews = (await MeasureAsync("POST /api/concession-requests/{id}/approval-preview",
			i => checker.PostAsJsonAsync($"{ConcessionRequestsBaseUrl}/{submitted[i].ConcessionRequestId}/approval-preview",
				new PreviewConcessionApprovalDto
				{
					RequestConcurrencyStamp = contexts[i].RequestConcurrencyStamp, PreviewFingerprint = contexts[i].PreviewFingerprint,
				}, JsonOptions), ReadConcurrency)).Select(Read<ConcessionApprovalPreviewDto>).ToArray();
		var approvals = await MeasureAsync("POST /api/concession-requests/{id}/approve", i => checker.PostAsJsonAsync(
			$"{ConcessionRequestsBaseUrl}/{submitted[i].ConcessionRequestId}/approve", new ApproveConcessionRequestDto
			{
				RequestConcurrencyStamp = approvalPreviews[i].RequestConcurrencyStamp,
				PreviewFingerprint = approvalPreviews[i].PreviewFingerprint, IdempotencyKey = NewKey(),
			}, JsonOptions));
		approvals.Select(Read<ConcessionApprovalResponseDto>).ShouldAllBe(x => x.Status == ConcessionRequestStatus.Approved);
		var reversalContexts = await PrepareAsync(i => checker.GetFromJsonAsync<ConcessionApprovalContextDto>(
			$"{BaseUrl}/{submitted[i].ConcessionRequestId}/approval-context", JsonOptions)!);
		var reversalLines = reversalContexts.Select(context =>
		{
			var line = context!.FeeHeadGroups.SelectMany(group => group.DueFeeLines)
				.First(x => x.ConcessionDueFeeAllocationId.HasValue && x.ReversibleConcessionAmount > 0m);
			return new ConcessionReversalLineInputDto
			{
				ConcessionDueFeeAllocationId = line.ConcessionDueFeeAllocationId!.Value,
				ConcurrencyStamp = line.ConcurrencyStamp, Amount = Math.Min(1m, line.ReversibleConcessionAmount),
			};
		}).ToArray();
		await MeasureAsync("POST /api/concession-requests/{id}/reversal-preview", i => checker.PostAsJsonAsync(
			$"{ConcessionRequestsBaseUrl}/{submitted[i].ConcessionRequestId}/reversal-preview", new PreviewConcessionReversalDto
			{
				RequestConcurrencyStamp = reversalContexts[i]!.RequestConcurrencyStamp, Lines = [reversalLines[i]],
			}, JsonOptions), ReadConcurrency);
		await MeasureAsync("POST /api/concession-requests/{id}/reverse", i => checker.PostAsJsonAsync(
			$"{ConcessionRequestsBaseUrl}/{submitted[i].ConcessionRequestId}/reverse", new ReverseConcessionRequestDto
			{
				RequestConcurrencyStamp = reversalContexts[i]!.RequestConcurrencyStamp, Lines = [reversalLines[i]],
				Reason = "Synthetic benchmark reversal", IdempotencyKey = NewKey(),
			}, JsonOptions));

		var rejected = await PrepareAsync(i => ConcessionRequestTestHelper.CreateDraftAsync(Client, DraftInput(roster, rejectPayers[i])));
		await MeasureAsync("POST /api/concession-requests/{id}/reject", i => checker.PostAsJsonAsync(
			$"{ConcessionRequestsBaseUrl}/{rejected[i].ConcessionRequestId}/reject", new RejectConcessionRequestDto
			{
				RequestConcurrencyStamp = rejected[i].ConcurrencyStamp, Message = "Synthetic benchmark rejection", IdempotencyKey = NewKey(),
			}, JsonOptions));
		var deleted = await PrepareAsync(i => ConcessionRequestTestHelper.CreateDraftAsync(Client, DraftInput(roster, deletePayers[i])));
		await MeasureAsync("DELETE /api/concession-request/{id}", i => DeleteAsync(deleted[i]), expected: HttpStatusCode.NoContent);
		var paid = await PrepareAsync(_ => SeedPaidApprovedAsync(roster));
		var refunds = await MeasureAsync("POST /api/concession-request/{id}/refund-requests", i => Client.PostAsJsonAsync(
			$"{BaseUrl}/{paid[i].Id}/refund-requests", new CreateConcessionRefundRequestsDto
			{
				RequestConcurrencyStamp = paid[i].ConcurrencyStamp, IdempotencyKey = NewKey(),
			}, JsonOptions));
		refunds.Select(Detail).ShouldAllBe(x => x.RefundRequests.Count > 0);

		p95ByRoute.Count.ShouldBe(26);
		if (Environment.GetEnvironmentVariable("CONCESSION_PERF_ENFORCE_TARGET") == "1")
		{
			incompleteMetrics.ShouldBeEmpty("All scenarios must record server, database and command metrics.");
			foreach (var (route, p95) in p95ByRoute)
				p95.ShouldBeLessThan(1000, route);
		}
	}

	private static CreateConcessionDraftDto DraftInput(Roster roster, Payer payer) => new()
	{
		StudentId = payer.StudentId, StudentFeeStructureId = payer.AssignmentId, ConcessionTypeId = roster.TypeId,
		ConcessionPolicyId = roster.PolicyId, ConcessionPolicyVersionId = roster.VersionId,
		FeeHeadConcessions = [new FeeHeadConcessionDto { FeeHeadId = roster.HeadId }], IdempotencyKey = NewKey(),
	};

	private static ConcessionRequestPreviewInputDto PreviewInput(Roster roster, Payer payer) => new()
	{
		StudentId = payer.StudentId, StudentFeeStructureId = payer.AssignmentId, ConcessionTypeId = roster.TypeId,
		ConcessionPolicyId = roster.PolicyId, ConcessionPolicyVersionId = roster.VersionId,
		FeeHeadConcessions = [new FeeHeadConcessionDto { FeeHeadId = roster.HeadId }],
	};

	private async Task<HttpResponseMessage> UploadAsync(Roster roster)
	{
		using var content = new MultipartFormDataContent();
		using var file = new ByteArrayContent(EvidencePdf);
		file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
		content.Add(file, "file", "synthetic-evidence.pdf");
		return await Client.PostAsync($"{BaseUrl}/types/{roster.TypeId}/documents/{roster.DocumentId}/file", content);
	}

	private static byte[] CreateEvidencePdf()
	{
		// A valid blank-page PDF with comments padding the synthetic evidence to about 64 KiB.
		var pdf = new StringBuilder("%PDF-1.4\n");
		for (var i = 0; i < 512; i++) pdf.Append('%').Append('x', 126).Append('\n');
		var objects = new[]
		{
			"<< /Type /Catalog /Pages 2 0 R >>",
			"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
			"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> >>",
		};
		var offsets = new List<int>();
		for (var i = 0; i < objects.Length; i++)
		{
			offsets.Add(pdf.Length);
			pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
		}
		var xref = pdf.Length;
		pdf.Append("xref\n0 4\n0000000000 65535 f \n");
		foreach (var offset in offsets) pdf.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
		pdf.Append($"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
		return Encoding.ASCII.GetBytes(pdf.ToString());
	}

	private async Task<HttpResponseMessage> DeleteAsync(ConcessionRequestDetailDto draft)
	{
		using var request = new HttpRequestMessage(HttpMethod.Delete, $"{BaseUrl}/{draft.ConcessionRequestId}")
		{
			Content = JsonContent.Create(new DeleteConcessionRequestDto
				{ RequestConcurrencyStamp = draft.ConcurrencyStamp, IdempotencyKey = NewKey() }, options: JsonOptions),
		};
		return await Client.SendAsync(request);
	}

	private static async Task<T[]> PrepareAsync<T>(Func<int, Task<T>> prepare)
	{
		var result = new T[Iterations];
		for (var i = 0; i < result.Length; i++) result[i] = await prepare(i);
		return result;
	}

	private async Task<byte[][]> MeasureAsync(string route, Func<int, Task<HttpResponseMessage>> invoke,
		int concurrency = 1, HttpStatusCode expected = HttpStatusCode.OK)
	{
		async Task<Sample> TakeSampleAsync(int i)
		{
			var started = Stopwatch.GetTimestamp();
			try
			{
				using var response = await invoke(i);
				var body = await response.Content.ReadAsByteArrayAsync();
				var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				var timings = new Dictionary<string, double>(StringComparer.Ordinal);
				if (response.Headers.TryGetValues("Server-Timing", out var headers))
					foreach (var header in headers.SelectMany(x => x.Split(',')))
					{
						var parts = header.Trim().Split(";dur=", 2, StringSplitOptions.None);
						if (parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
							timings[parts[0]] = ms;
					}
				double? Metric(string key) => timings.TryGetValue(key, out var value) ? value : null;
				long? commands = response.Headers.TryGetValues("X-Test-Db-Command-Count", out var counts) &&
					long.TryParse(counts.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
					? count : null;
				return new Sample(elapsed, Metric("app"), Metric("db"), Metric("db-open"), commands, response.StatusCode, false, body);
			}
			catch (TaskCanceledException)
			{
				return new Sample(Stopwatch.GetElapsedTime(started).TotalMilliseconds, null, null, null, null, null, true, []);
			}
			catch (HttpRequestException)
			{
				return new Sample(Stopwatch.GetElapsedTime(started).TotalMilliseconds, null, null, null, null, null, false, []);
			}
		}

		var first = await TakeSampleAsync(0);
		var samples = new Sample[Samples];
		for (var offset = 0; offset < Samples; offset += concurrency)
		{
			var batch = await Task.WhenAll(Enumerable.Range(offset + 1, Math.Min(concurrency, Samples - offset)).Select(TakeSampleAsync));
			batch.CopyTo(samples, offset);
		}
		var durations = samples.Select(x => x.Elapsed).Order().ToArray();
		double Percentile(double p) => durations[(int)Math.Ceiling(durations.Length * p) - 1];
		string MetricP95(Func<Sample, double?> metric)
		{
			var available = samples.Select(metric).OfType<double>().Order().ToArray();
			return available.Length == Samples ? available[(int)Math.Ceiling(available.Length * .95) - 1].ToString("F1", CultureInfo.InvariantCulture) : "unavailable";
		}
		var errors = samples.Count(x => x.Status != expected);
		var timeouts = samples.Count(x => x.Timeout);
		var p95 = Percentile(.95);
		output.WriteLine($"{route}: first={first.Elapsed:F1}ms, first-status={first.Status}, first-db={first.Db:F1}ms, first-queries={first.Commands}, " +
			$"n={Samples}, concurrency={concurrency}, p50={Percentile(.5):F1}ms, p95={p95:F1}ms, p99={Percentile(.99):F1}ms, " +
			$"app-p95={MetricP95(s => s.App)}ms, db-p95={MetricP95(s => s.Db)}ms, db-open-p95={MetricP95(s => s.DbOpen)}ms, " +
			$"queries-p95={MetricP95(s => s.Commands)}, errors={errors}/{Samples} ({(double)errors / Samples:P0}), " +
			$"timeouts={timeouts}/{Samples} ({(double)timeouts / Samples:P0})");
		first.Status.ShouldBe(expected, $"{route}: first serialized response failed");
		errors.ShouldBe(0, $"{route}: measured error or timeout");
		if (samples.Prepend(first).Any(s => !s.App.HasValue || !s.Db.HasValue || !s.DbOpen.HasValue || !s.Commands.HasValue))
			incompleteMetrics.Add(route);
		p95ByRoute.Add(route, p95);
		return new[] { first.Body }.Concat(samples.Select(x => x.Body)).ToArray();
	}

	private T Read<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes, JsonOptions)!;
	private ConcessionRequestDetailDto Detail(byte[] bytes) => Read<ApiDataResponseDto<ConcessionRequestDetailDto>>(bytes).Data!;
	private static string NewKey() => Guid.NewGuid().ToString("N");
}
