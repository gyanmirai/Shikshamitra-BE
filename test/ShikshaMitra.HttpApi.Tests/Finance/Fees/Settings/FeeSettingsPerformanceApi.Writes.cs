using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed partial class FeeSettingsPerformanceApi_Tests
{
	private async Task WriteScenariosAsync(Dataset d)
	{
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		var standard = Factory.SeededStandardId;
		object HeadInput(string name, Guid category) => new
		{
			name, feeCategoryId = category, incomeCategoryId = d.IncomeId,
			isConcessionApplied = true, description = "Synthetic benchmark"
		};
		object CategoryInput(int i, bool update) => new
		{
			name = $"{(update ? "Edited" : "New")} category {i:D2}",
			description = "Synthetic benchmark",
			feeHeads = Enumerable.Range(0, 5).Select(j => new
			{
				id = update ? (Guid?)d.Heads[i + 1][j].Id : null,
				name = $"Benchmark {i:D2} head {j}",
				incomeCategoryId = d.IncomeId, isConcessionApplied = true, description = "Synthetic benchmark"
			}).ToArray()
		};
		object ChargeInput(string name, bool approval) => new
		{
			name, incomeCategoryId = d.IncomeId, isApprovalRequired = approval, description = "Synthetic benchmark"
		};
		object BookInput(string name, string prefix) => new
		{
			name, prefix, suffix = "", boardId = board, mediumId = Factory.SeededMediumId,
			mediumStageId = Factory.SeededMediumStageId, startingNumber = 1, endingNumber = 99999,
			description = "Synthetic benchmark"
		};
		var deactivate = new { isActive = false, deactivationReason = "Synthetic benchmark" };
		var deactivateCharge = new { isActive = false, reason = "Synthetic benchmark" };

		await Measure(HttpMethod.Post, Categories, i => Request(HttpMethod.Post, $"{Categories}?academicYearId={year}", CategoryInput(i, false)));
		await Measure(HttpMethod.Put, Categories + "/{id}", i => Request(HttpMethod.Put, $"{Categories}/{d.Categories[i + 1].Id}", CategoryInput(i, true)));
		await Measure(HttpMethod.Patch, Categories + "/{id}/status", i => Request(HttpMethod.Patch, $"{Categories}/{d.Categories[i + 1].Id}/status", deactivate));
		await Measure(HttpMethod.Delete, Categories + "/{id}", i => Request(HttpMethod.Delete, $"{Categories}/{d.Categories[i + 1].Id}"));

		// A separate set of active, unreferenced heads remains outside the category lifecycle above.
		await Measure(HttpMethod.Post, Heads, i => Request(HttpMethod.Post, $"{Heads}?academicYearId={year}", HeadInput($"New standalone head {i:D2}", d.Categories[0].Id)));
		await Measure(HttpMethod.Put, Heads + "/{feeHeadId}", i => Request(HttpMethod.Put, $"{Heads}/{d.Heads[i + 32][0].Id}", HeadInput($"Edited head {i:D2}", d.Categories[i + 32].Id)));
		await Measure(HttpMethod.Patch, Heads + "/{feeHeadId}/status", i => Request(HttpMethod.Patch, $"{Heads}/{d.Heads[i + 32][0].Id}/status", deactivate));
		await Measure(HttpMethod.Delete, Heads + "/{feeHeadId}", i => Request(HttpMethod.Delete, $"{Heads}/{d.Heads[i + 32][0].Id}"));

		await Measure(HttpMethod.Post, Charges, i => Request(HttpMethod.Post, $"{Charges}?academicYearId={year}", ChargeInput($"New charge {i:D2}", true)));
		await Measure(HttpMethod.Put, Charges + "/{chargeCategoryId}", i => Request(HttpMethod.Put, $"{Charges}/{d.Charges[i + 1].Id}", ChargeInput($"Revised charge {i:D2}", false)));
		await Measure(HttpMethod.Patch, Charges + "/{chargeCategoryId}/status", i => Request(HttpMethod.Patch, $"{Charges}/{d.Charges[i + 32].Id}/status", deactivateCharge));
		await Measure(HttpMethod.Put, Charges + "/{chargeCategoryId}/status", i => Request(HttpMethod.Put, $"{Charges}/{d.Charges[i + 32].Id}/status", new { isActive = true, reason = "Synthetic benchmark restore" }));
		await Measure(HttpMethod.Delete, Charges + "/{chargeCategoryId}", i => Request(HttpMethod.Delete, $"{Charges}/{d.Charges[i + 32].Id}"));

		await Measure(HttpMethod.Post, "/api/{academicYearId}/concession-types", i => Request(HttpMethod.Post,
			$"/api/{year}/concession-types", new { name = $"New concession {i:D2}", description = "Synthetic benchmark", documents = Array.Empty<object>() }));
		await MeasurePrepared(HttpMethod.Put, Concessions + "/{concessionTypeId:guid}", async i =>
			{
				var id = d.Concessions[i + 1].Id;
				var detail = await GetAndReadAsync<JsonElement>($"{Concessions}/{id}");
				return Request(HttpMethod.Put, $"{Concessions}/{id}", new
				{
					name = $"Updated concession {i:D2}", description = "Synthetic benchmark", documents = Array.Empty<object>(),
					concurrencyStamp = detail.GetProperty("data").GetProperty("concurrencyStamp").GetString()
				});
			});
		await MeasurePrepared(HttpMethod.Patch, Concessions + "/{concessionTypeId:guid}/status", async i =>
			{
				var id = d.Concessions[i + 1].Id;
				var detail = await GetAndReadAsync<JsonElement>($"{Concessions}/{id}");
				return Request(HttpMethod.Patch, $"{Concessions}/{id}/status", new
				{
					isActive = false, deactivationReason = "Synthetic benchmark",
					concurrencyStamp = detail.GetProperty("data").GetProperty("concurrencyStamp").GetString()
				});
			});
		await Measure(HttpMethod.Delete, Concessions + "/{concessionTypeId:guid}", i => Request(HttpMethod.Delete, $"{Concessions}/{d.Concessions[i + 1].Id}"));

		await Measure(HttpMethod.Post, Books, i => Request(HttpMethod.Post, $"{Books}?academicYearId={year}", BookInput($"New receipt book {i:D2}", $"N{i:D2}")));
		await Measure(HttpMethod.Put, Books + "/{receiptBookId}", i => Request(HttpMethod.Put, $"{Books}/{d.Books[i + 1].Id}", BookInput($"Edited receipt book {i:D2}", $"E{i:D2}")));
		await Measure(HttpMethod.Patch, Books + "/{receiptBookId}/status", i => Request(HttpMethod.Patch, $"{Books}/{d.Books[i + 1].Id}/status", new { isActive = false }));
		await Measure(HttpMethod.Delete, Books + "/{receiptBookId}", i => Request(HttpMethod.Delete, $"{Books}/{d.Books[i + 1].Id}"));

		await Measure(HttpMethod.Post, Terms + "/templates/preview", _ => Request(HttpMethod.Post, Terms + "/templates/preview",
			new PreviewPaymentTermTemplateDto { BoardId = board, TemplateKind = PaymentTermTemplateKind.Monthly }), ReadConcurrency);
		await Measure(HttpMethod.Post, Terms, i => Request(HttpMethod.Post, Terms, new CreatePaymentTermDto
		{
			AcademicYearId = year, BoardId = board, Name = $"New payment term {i:D2}", Code = $"NEW-{i:D2}",
			DemandGenerationRule = DemandGenerationRule.OnDueDate, Installments = Installments(d)
		}));
		await Measure(HttpMethod.Put, Terms + "/{paymentTermId}/draft", i => Request(HttpMethod.Put, $"{Terms}/{d.Terms[i + 1].Id}/draft",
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
			});
		await Measure(HttpMethod.Post, Terms + "/{paymentTermId}/revisions", i => Request(HttpMethod.Post, $"{Terms}/{d.Terms[i + 1].Id}/revisions",
			new CreateRevisionDto { ChangeReason = "Synthetic benchmark revision" }));
		await Measure(HttpMethod.Patch, Terms + "/{paymentTermId}/archive", i => Request(HttpMethod.Patch, $"{Terms}/{d.Terms[i + 1].Id}/archive",
			new ArchivePaymentTermDto { Reason = "Synthetic benchmark archive" }));
		await Measure(HttpMethod.Patch, Terms + "/{paymentTermId}/restore", i => Request(HttpMethod.Patch, $"{Terms}/{d.Terms[i + 1].Id}/restore"));
		await Measure(HttpMethod.Delete, Terms + "/{paymentTermId}", i => Request(HttpMethod.Delete, $"{Terms}/{d.Terms[i + 1].Id}"));
		await Measure(HttpMethod.Post, Terms + "/clone", i => Request(HttpMethod.Post, Terms + "/clone", new ClonePaymentTermsDto
		{
			SourceAcademicYearId = year, TargetAcademicYearId = d.TargetYears[i], PaymentTermIds = [d.Terms[0].Id]
		}), expected: (status, content) => (int)status is >= 200 and < 300 &&
			JsonSerializer.Deserialize<ClonePaymentTermsResultDto>(content, JsonOptions)?.ClonedTermIds.Count == 1);

		await Measure(HttpMethod.Post, Metadata + "/generate", i => Request(HttpMethod.Post, $"{Metadata}/generate?academicYearId={d.TargetYears[i]}"));

		await Measure(HttpMethod.Post, Structures + "/collection-policy-impact", _ => Request(HttpMethod.Post, Structures + "/collection-policy-impact",
			new CollectionPolicyAttachmentImpactRequest
			{
				FeeStructureMetadataId = d.MetadataId, CollectionPolicyId = d.CollectionPolicyId, FeeHeadIds = [d.Heads[0][0].Id]
			}), ReadConcurrency);
		await Measure(HttpMethod.Post, Structures + "/preview", i => Request(HttpMethod.Post, Structures + "/preview", new FeeStructurePreviewRequest
		{
			FeeStructureMetadataId = d.MetadataId, StandardId = standard, StandardFeeStructures = Candidate(d, $"Preview {i:D2}")
		}), ReadConcurrency);
		await Measure(HttpMethod.Post, Structures, i => Request(HttpMethod.Post, $"{Structures}?feeStructureMetadataId={d.MetadataId}",
			new StandardFeeStructureSaveRequest
			{
				RequestId = Guid.NewGuid(), StandardId = standard, StandardFeeStructures = Candidate(d, $"New structure {i:D2}")
			}));
		await MeasurePrepared(HttpMethod.Put, Structures + "/{id}", async i =>
			{
				var structure = d.Structures[i + 1];
				var stamp = await StructureStampAsync(structure.Id);
				return Request(HttpMethod.Put, $"{Structures}/{structure.Id}",
					Candidate(d, $"Edited structure {i:D2}", structure.FeeStructureDetails.Single().Id, stamp));
			});
		await MeasurePrepared(HttpMethod.Patch, Structures + "/{id}", async i =>
			{
				var id = d.Structures[i + 1].Id;
				return Request(HttpMethod.Patch, $"{Structures}/{id}", new FeeStructurePatchRequest
				{
					RequestId = Guid.NewGuid(), ConcurrencyStamp = await StructureStampAsync(id),
					Changes = JsonSerializer.SerializeToElement(new { name = $"Patched structure {i:D2}" })
				});
			});
		await MeasurePrepared(HttpMethod.Post, Structures + "/{id}/publish", async i =>
			{
				var id = d.Structures[i + 1].Id;
				return Request(HttpMethod.Post, $"{Structures}/{id}/publish", new { concurrencyStamp = await StructureStampAsync(id) });
			});
		await MeasurePrepared(HttpMethod.Post, Structures + "/{id}/revisions", async i =>
			{
				var id = d.Structures[i + 1].Id;
				return Request(HttpMethod.Post, $"{Structures}/{id}/revisions", new { requestId = Guid.NewGuid(), concurrencyStamp = await StructureStampAsync(id) });
			});
		await MeasurePrepared(HttpMethod.Put, Structures + "/class/{standardId:guid}/default", async i =>
			{
				var summaries = await GetAndReadAsync<FeeStructureSummaryDto[]>($"{Structures}/summaries?standardId={standard}");
				var current = summaries.SingleOrDefault(row => row.IsClassDefault)?.Id;
				var desired = d.Structures[i + 1].Id;
				if (desired == current)
					throw new InvalidOperationException("The benchmark requires a changed class default.");
				return Request(HttpMethod.Put, $"{Structures}/class/{standard}/default", new { structureId = desired, expectedStructureId = current });
			});
		// This legacy route always rejects direct locking. Measure the business rejection separately.
		await Measure(HttpMethod.Patch, Structures + "/{id}/lock", i => Request(HttpMethod.Patch, $"{Structures}/{d.DeleteDrafts[i].Id}/lock"),
			scenario: "expected legacy business rejection",
			expected: (status, content) => (int)status is >= 400 and < 500 &&
				content.Contains("Finance:FeeStructure:InvalidConfiguration", StringComparison.Ordinal));
		await Measure(HttpMethod.Delete, Structures + "/{id}", i => Request(HttpMethod.Delete, $"{Structures}/{d.DeleteDrafts[i].Id}"));
	}

	private async Task<string> StructureStampAsync(Guid id)
	{
		var detail = await GetAndReadAsync<FeeStructureCreateResponse>($"{Structures}/{id}");
		return detail.ConcurrencyStamp ?? throw new InvalidOperationException("A draft or published structure requires its concurrency stamp.");
	}

	private static System.Collections.Generic.List<CreatePaymentTermInstallmentDto> Installments(Dataset d) =>
	[
		new()
		{
			Sequence = 1, Name = "Annual", CoverageStartDate = d.Start, CoverageEndDate = d.End,
			DemandDate = d.Start, DueDate = d.Start, AllocationPercentage = 100m, DemandEnabled = true
		}
	];
}
