using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using Shouldly;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed partial class FeeSettingsPerformanceApi_Tests
{
	[FeeSettingsPerformanceFact]
	public async Task Payment_term_routes_meet_the_local_PostgreSQL_first_request_and_p95_target()
	{
		var data = await SeedAsync();
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("32 terms and 53 draft/published structures; first per-route sample and 20 warm samples.");
		using var control = await Client.GetAsync($"{Charges}?academicYearId={Factory.SeededAcademicYearId}&pageSize=1");
		control.IsSuccessStatusCode.ShouldBeTrue();

		await MeasurePaymentTermListAsync(requireFirstUnderTarget: true);
		var createdTerms = await MeasurePaymentTermCreateAsync(data, requireFirstUnderTarget: true);
		await MeasurePaymentTermReadsAsync(data, requireFirstUnderTarget: true, createdTerms);
		await MeasurePaymentTermWritesAsync(data, requireFirstUnderTarget: true);

		var inventory = Inventory().Where(route => route.Contains(Terms, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
		inventory.Except(covered).ShouldBeEmpty("missing payment-term routes");
		covered.Except(inventory).ShouldBeEmpty("unexpected payment-term routes");
		failures.ShouldBeEmpty("payment-term performance or response failures: " + string.Join(Environment.NewLine, failures));
	}

	private Task MeasurePaymentTermListAsync(bool requireFirstUnderTarget = false)
	{
		var pageSize = requireFirstUnderTarget ? 10 : 20;
		var url = $"{Terms}?academicYearId={Factory.SeededAcademicYearId}&boardId={Factory.SeededBoardId}&maxResultCount={pageSize}";
		if (requireFirstUnderTarget) url += "&includeArchived=true";
		return MeasurePrepared(HttpMethod.Get, Terms, _ => Task.FromResult(Request(HttpMethod.Get, url)),
			ReadConcurrency, expected: (status, content) => status == HttpStatusCode.OK &&
				JsonSerializer.Deserialize<PagedResultDto<PaymentTermListDto>>(content, JsonOptions) is { TotalCount: 32 } page && page.Items.Count == pageSize,
			requireFirstUnderTarget: requireFirstUnderTarget);
	}

	private async Task<List<Guid>> MeasurePaymentTermCreateAsync(Dataset d, bool requireFirstUnderTarget = false)
	{
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		var created = new List<Guid>();
		await MeasurePrepared(HttpMethod.Post, Terms, i => Task.FromResult(Request(HttpMethod.Post, Terms, new CreatePaymentTermDto
		{
			AcademicYearId = year, BoardId = board, Name = $"New payment term {i:D2}", Code = $"NEW-{i:D2}",
			DemandGenerationRule = DemandGenerationRule.OnDueDate, Installments = Installments(d)
		})), expected: (status, content) =>
		{
			if (status != HttpStatusCode.OK || JsonSerializer.Deserialize<PaymentTermDto>(content, JsonOptions) is not { } term ||
				term.Id == Guid.Empty || term.AcademicYearId != year || term.BoardId != board ||
				string.IsNullOrWhiteSpace(term.AcademicYearName) || string.IsNullOrWhiteSpace(term.BoardName) ||
				term.Status != PaymentTermLifecycleStatus.Draft || term.IsUsedInFeeStructures || !term.CanDirectEdit ||
				term.VersionCount != 1 || term.TotalInstallments != 1 || term.Versions.Count != 1 ||
				term.Versions[0].Status != PaymentTermVersionStatus.Draft || term.Versions[0].Installments.Count != 1)
				return false;
			created.Add(term.Id);
			return true;
		}, requireFirstUnderTarget: requireFirstUnderTarget);
		return created;
	}

	private async Task MeasurePaymentTermReadsAsync(Dataset d, bool requireFirstUnderTarget = false, IReadOnlyList<Guid>? createdTerms = null)
	{
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		var term = d.Terms[0].Id;
		Task ReadTerm(string route, Func<int, string> url, Func<HttpStatusCode, string, bool>? expected = null) =>
			MeasurePrepared(HttpMethod.Get, route, i => Task.FromResult(Request(HttpMethod.Get, url(i))), ReadConcurrency,
				expected: expected, requireFirstUnderTarget: requireFirstUnderTarget);

		await ReadTerm(Terms + "/{paymentTermId}/usage", _ => $"{Terms}/{term}/usage");
		await ReadTerm(Terms + "/default-impact", _ => $"{Terms}/default-impact?academicYearId={year}&boardId={board}");
		await ReadTerm(Terms + "/{paymentTermId}", i => $"{Terms}/{d.Terms[i].Id}");
		// Newly created terms have real request-audit creator IDs. This also exercises creator name hydration.
		var historyIds = createdTerms is { Count: Samples + 1 } ? createdTerms : d.Terms.Select(t => t.Id).ToArray();
		var historyPageSize = requireFirstUnderTarget ? 50 : 20;
		await ReadTerm(Terms + "/{paymentTermId}/versions", i => $"{Terms}/{historyIds[i]}/versions?maxResultCount={historyPageSize}",
			(status, content) => status == HttpStatusCode.OK &&
				JsonSerializer.Deserialize<PagedResultDto<PaymentTermVersionHistoryDto>>(content, JsonOptions) is { TotalCount: 1 } page &&
				page.Items.Count == 1 && page.Items[0].VersionNumber == 1 &&
				page.Items[0].ChangeAction is "created" or "published" &&
				(!page.Items[0].CreatorId.HasValue || !string.IsNullOrWhiteSpace(page.Items[0].CreatedByName)));
		await ReadTerm(Terms + "/{paymentTermId}/impact-preview", _ => $"{Terms}/{term}/impact-preview");
		await ReadTerm(Terms + "/fee-structure-schedule-preview/{feeStructureId}", i => $"{Terms}/fee-structure-schedule-preview/{d.Structures[i].Id}");
		await MeasurePrepared(HttpMethod.Get, Terms, _ => Task.FromResult(Request(HttpMethod.Get,
			$"{Terms}?academicYearId={year}&boardId={board}&search=Benchmark%20term%2000&maxResultCount=20")),
			ReadConcurrency, scenario: "referenced term", requireFirstUnderTarget: requireFirstUnderTarget);
	}

	private async Task MeasurePaymentTermWritesAsync(Dataset d, bool requireFirstUnderTarget = false)
	{
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		Task Write(HttpMethod method, string route, Func<int, HttpRequestMessage> request, int concurrency = 1,
			Func<HttpStatusCode, string, bool>? expected = null) =>
			MeasurePrepared(method, route, i => Task.FromResult(request(i)), concurrency,
				expected: expected, requireFirstUnderTarget: requireFirstUnderTarget);
		await Write(HttpMethod.Post, Terms + "/templates/preview", _ => Request(HttpMethod.Post, Terms + "/templates/preview",
			new PreviewPaymentTermTemplateDto { BoardId = board, TemplateKind = PaymentTermTemplateKind.Monthly }), ReadConcurrency);
		await Write(HttpMethod.Put, Terms + "/{paymentTermId}/draft", i => Request(HttpMethod.Put, $"{Terms}/{d.Terms[i + 1].Id}/draft",
			new UpdatePaymentTermDraftDto
			{
				Name = $"Edited payment term {i:D2}", Code = d.Terms[i + 1].Code,
				DemandGenerationRule = DemandGenerationRule.OnDueDate, Installments = Installments(d)
			}));
		await MeasurePrepared(HttpMethod.Post, Terms + "/{paymentTermId}/versions/{versionId}/publish", async i =>
		{
			var id = d.Terms[i + 1].Id;
			var current = await GetAndReadAsync<PaymentTermDto>($"{Terms}/{id}");
			var draft = current.Versions.Single(v => v.Status == PaymentTermVersionStatus.Draft);
			return Request(HttpMethod.Post, $"{Terms}/{id}/versions/{draft.Id}/publish");
		}, requireFirstUnderTarget: requireFirstUnderTarget);
		await Write(HttpMethod.Post, Terms + "/{paymentTermId}/revisions", i => Request(HttpMethod.Post, $"{Terms}/{d.Terms[i + 1].Id}/revisions",
			new CreateRevisionDto { ChangeReason = "Synthetic benchmark revision" }));
		await Write(HttpMethod.Patch, Terms + "/{paymentTermId}/archive", i => Request(HttpMethod.Patch, $"{Terms}/{d.Terms[i + 1].Id}/archive",
			new ArchivePaymentTermDto { Reason = "Synthetic benchmark archive" }));
		await Write(HttpMethod.Patch, Terms + "/{paymentTermId}/restore", i => Request(HttpMethod.Patch, $"{Terms}/{d.Terms[i + 1].Id}/restore"));
		await Write(HttpMethod.Delete, Terms + "/{paymentTermId}", i => Request(HttpMethod.Delete, $"{Terms}/{d.Terms[i + 1].Id}"));
		await Write(HttpMethod.Post, Terms + "/clone", i => Request(HttpMethod.Post, Terms + "/clone", new ClonePaymentTermsDto
		{
			SourceAcademicYearId = year, TargetAcademicYearId = d.TargetYears[i], PaymentTermIds = [d.Terms[0].Id]
		}), expected: (status, content) => (int)status is >= 200 and < 300 &&
			JsonSerializer.Deserialize<ClonePaymentTermsResultDto>(content, JsonOptions)?.ClonedTermIds.Count == 1);
	}
}
