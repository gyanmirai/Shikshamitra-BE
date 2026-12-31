using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed partial class FeeSettingsPerformanceApi_Tests
{
	[FeeSettingsPerformanceFact]
	public async Task Fee_structure_routes_meet_the_local_PostgreSQL_first_request_and_p95_target()
	{
		var data = await SeedAsync();
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("320 heads, 32 terms, 53 draft/published structures, 500 assigned students; first request and 20 warm samples per route.");
		using var control = await Client.GetAsync($"{Charges}?academicYearId={Factory.SeededAcademicYearId}&pageSize=1");
		control.IsSuccessStatusCode.ShouldBeTrue();

		await MeasureStructureReadsAsync(data, requireFirstUnderTarget: true);
		await MeasureStructureWritesAsync(data, requireFirstUnderTarget: true);
		await Read(Heads + "/active", _ => $"{Heads}/active?academicYearId={Factory.SeededAcademicYearId}");
		await Read("/api/finance/collection-policies/{id}", _ => $"/api/finance/collection-policies/{data.CollectionPolicyId}");
		await Read("/api/finance/refund-policies/{id}", _ => $"/api/finance/refund-policies/{data.RefundPolicyId}");
		await VerifyConcurrentMetadataGenerationAsync(data.TargetYears[^1]);

		static bool IsStructureRoute(string route) => route.Contains(" /api/fee-structures", StringComparison.Ordinal);
		var inventory = Inventory().Where(IsStructureRoute).ToHashSet(StringComparer.Ordinal);
		inventory.Except(covered).ShouldBeEmpty("missing fee structure routes");
		covered.Where(IsStructureRoute).Except(inventory).ShouldBeEmpty("unexpected fee structure routes");
		failures.ShouldBeEmpty("fee structure performance or response failures: " + string.Join(Environment.NewLine, failures));
	}

	private async Task VerifyConcurrentMetadataGenerationAsync(Guid academicYearId)
	{
		var url = $"{Metadata}/generate?academicYearId={academicYearId}";
		var responses = await Task.WhenAll(Client.PostAsync(url, null), Client.PostAsync(url, null));
		foreach (var response in responses)
		{
			using (response) response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		}
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var repository = scope.ServiceProvider.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>();
		(await repository.GetListAsync(item => item.AcademicYearId == academicYearId)).Count.ShouldBe(1);
		await unit.CompleteAsync();
	}

	private async Task MeasureStructureReadsAsync(Dataset d, bool requireFirstUnderTarget = false)
	{
		var year = Factory.SeededAcademicYearId;
		var standard = Factory.SeededStandardId;
		var workspace = $"feeStructureMetadataId={d.MetadataId}&standardId={standard}";
		var structure = d.Structures[0].Id;
		var term = d.Terms[0].Id;
		Task ReadStructure(string route, Func<int, string> actual) =>
			MeasurePrepared(HttpMethod.Get, route, i => Task.FromResult(Request(HttpMethod.Get, actual(i))),
				ReadConcurrency, requireFirstUnderTarget: requireFirstUnderTarget);
		await ReadStructure(Metadata, _ => $"{Metadata}?academicYearId={year}&pageSize=20");
		await ReadStructure(Structures + "/summaries", _ => $"{Structures}/summaries?standardId={standard}");
		await ReadStructure(Structures + "/{id:guid}", i => $"{Structures}/{d.Structures[i].Id}");
		await ReadStructure(Structures + "/catalogue", _ => $"{Structures}/catalogue?{workspace}");
		await ReadStructure(Structures + "/term-schedule", _ => $"{Structures}/term-schedule?{workspace}&paymentTermId={term}&versionId={d.TermVersionId}");
		await ReadStructure(Structures, _ => $"{Structures}?standardId={standard}");
		await ReadStructure(Structures + "/academic-year-months", _ => $"{Structures}/academic-year-months?academicYearId={year}");
		await ReadStructure(Structures + "/context", _ => $"{Structures}/context?{workspace}");
		await ReadStructure(Structures + "/{id}/copy-policies", _ => $"{Structures}/{structure}/copy-policies?{workspace}");
		await ReadStructure(Structures + "/settings", _ => $"{Structures}/settings?{workspace}");
	}

	private async Task MeasureStructureWritesAsync(Dataset d, bool requireFirstUnderTarget = false)
	{
		var standard = Factory.SeededStandardId;
		Task MeasureStructure(HttpMethod method, string route, Func<int, HttpRequestMessage> build,
			int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null) =>
			MeasurePrepared(method, route, i => Task.FromResult(build(i)), concurrency, scenario, expected, requireFirstUnderTarget);
		Task MeasureStructurePrepared(HttpMethod method, string route, Func<int, Task<HttpRequestMessage>> build,
			Func<HttpStatusCode, string, bool>? expected = null) =>
			MeasurePrepared(method, route, build, expected: expected, requireFirstUnderTarget: requireFirstUnderTarget);

		await MeasureStructure(HttpMethod.Post, Metadata + "/generate", i => Request(HttpMethod.Post, $"{Metadata}/generate?academicYearId={d.TargetYears[i]}"));

		await MeasureStructure(HttpMethod.Post, Structures + "/collection-policy-impact", _ => Request(HttpMethod.Post, Structures + "/collection-policy-impact",
			new CollectionPolicyAttachmentImpactRequest
			{
				FeeStructureMetadataId = d.MetadataId, CollectionPolicyId = d.CollectionPolicyId, FeeHeadIds = [d.Heads[0][0].Id]
			}), ReadConcurrency);
		await MeasureStructure(HttpMethod.Post, Structures + "/preview", i => Request(HttpMethod.Post, Structures + "/preview", new FeeStructurePreviewRequest
		{
			FeeStructureMetadataId = d.MetadataId, StandardId = standard, StandardFeeStructures = Candidate(d, $"Preview {i:D2}")
		}), ReadConcurrency);
		await MeasureStructure(HttpMethod.Post, Structures, i => Request(HttpMethod.Post, $"{Structures}?feeStructureMetadataId={d.MetadataId}",
			new StandardFeeStructureSaveRequest
			{
				RequestId = Guid.NewGuid(), StandardId = standard, StandardFeeStructures = Candidate(d, $"New structure {i:D2}")
			}), expected: (status, content) => StructureResponseValid(status, content, d));
		await MeasureStructurePrepared(HttpMethod.Put, Structures + "/{id}", async i =>
			{
				var structure = d.Structures[i + 1];
				var stamp = await StructureStampAsync(structure.Id);
				return Request(HttpMethod.Put, $"{Structures}/{structure.Id}",
					Candidate(d, $"Edited structure {i:D2}", structure.FeeStructureDetails.Single().Id, stamp));
			}, expected: (status, content) => StructureResponseValid(status, content, d));
		await MeasureStructurePrepared(HttpMethod.Patch, Structures + "/{id}", async i =>
			{
				var id = d.Structures[i + 1].Id;
				return Request(HttpMethod.Patch, $"{Structures}/{id}", new FeeStructurePatchRequest
				{
					RequestId = Guid.NewGuid(), ConcurrencyStamp = await StructureStampAsync(id),
					Changes = JsonSerializer.SerializeToElement(new { name = $"Patched structure {i:D2}" })
				});
			}, expected: (status, content) => StructureResponseValid(status, content, d));
		await MeasureStructurePrepared(HttpMethod.Post, Structures + "/{id}/publish", async i =>
			{
				var id = d.Structures[i + 1].Id;
				return Request(HttpMethod.Post, $"{Structures}/{id}/publish", new { concurrencyStamp = await StructureStampAsync(id) });
			}, expected: (status, content) => StructureResponseValid(status, content, d) &&
				JsonSerializer.Deserialize<FeeStructureCreateResponse>(content, JsonOptions)?.PublicationReview != null);
		await MeasureStructurePrepared(HttpMethod.Post, Structures + "/{id}/revisions", async i =>
			{
				var id = d.Structures[i + 1].Id;
				return Request(HttpMethod.Post, $"{Structures}/{id}/revisions", new { requestId = Guid.NewGuid(), concurrencyStamp = await StructureStampAsync(id) });
			}, expected: (status, content) => StructureResponseValid(status, content, d) &&
				JsonSerializer.Deserialize<FeeStructureCreateResponse>(content, JsonOptions)?.PreviousRevisionId != null);
		await MeasureStructurePrepared(HttpMethod.Put, Structures + "/class/{standardId:guid}/default", async i =>
			{
				var summaries = await GetAndReadAsync<FeeStructureSummaryDto[]>($"{Structures}/summaries?standardId={standard}");
				var current = summaries.SingleOrDefault(row => row.IsClassDefault)?.Id;
				var desired = d.Structures[i + 1].Id;
				if (desired == current)
					throw new InvalidOperationException("The benchmark requires a changed class default.");
				return Request(HttpMethod.Put, $"{Structures}/class/{standard}/default", new { structureId = desired, expectedStructureId = current });
			});
		// This legacy route always rejects direct locking. Measure the business rejection separately.
		await MeasureStructure(HttpMethod.Patch, Structures + "/{id}/lock", i => Request(HttpMethod.Patch, $"{Structures}/{d.DeleteDrafts[i].Id}/lock"),
			scenario: "expected legacy business rejection",
			expected: (status, content) => (int)status is >= 400 and < 500 &&
				content.Contains("Finance:FeeStructure:InvalidConfiguration", StringComparison.Ordinal));
		await MeasureStructure(HttpMethod.Delete, Structures + "/{id}", i => Request(HttpMethod.Delete, $"{Structures}/{d.DeleteDrafts[i].Id}"));
	}

	private static bool StructureResponseValid(HttpStatusCode status, string content, Dataset data) =>
		status == HttpStatusCode.OK && JsonSerializer.Deserialize<FeeStructureCreateResponse>(content, JsonOptions) is { } structure &&
		structure.Id != Guid.Empty && !string.IsNullOrWhiteSpace(structure.ConcurrencyStamp) &&
		structure.CollectionPolicyVersionId == data.CollectionVersionId &&
		structure.ProrationPolicyVersionId == data.ProrationVersionId &&
		structure.FeeHeads.Any(head => head.FeeHeadId == data.Heads[0][0].Id &&
			head.Amount == 1000m && head.PaymentTermVersionId == data.TermVersionId);
}
