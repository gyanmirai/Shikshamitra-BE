using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;

namespace ShikshaMitra.Finance.Fees.Settings;

public sealed partial class FeeSettingsPerformanceApi_Tests
{
	private async Task MeasureCategoryWritesAsync(Dataset data, bool requireFirstUnderTarget = false)
	{
		var year = Factory.SeededAcademicYearId;
		object CategoryInput(int i, bool update) => new
		{
			name = $"{(update ? "Edited" : "New")} category {i:D2}",
			description = "Synthetic benchmark",
			feeHeads = Enumerable.Range(0, 5).Select(j => new
			{
				id = update ? (Guid?)data.Heads[i + 1][j].Id : null,
				name = $"Benchmark {i:D2} head {j}",
				incomeCategoryId = data.IncomeId, isConcessionApplied = true, description = "Synthetic benchmark"
			}).ToArray()
		};
		bool Expected(HttpStatusCode status, string content) => status == HttpStatusCode.OK &&
			JsonSerializer.Deserialize<FeeCategoryResponse>(content, JsonOptions) is { } category &&
			category.AcademicYearId == year && category.FeeHeads.Count == 5 && !category.IsUsedInDownstream &&
			category.FeeHeads.All(head => head.IncomeCategoryId == data.IncomeId &&
				head.IncomeCategoryName == "Benchmark income" && head.IncomeAccountHeadId == data.AccountId &&
				head.IncomeAccountHeadName == "Benchmark income account" && head.FeeCategoryId == category.Id &&
				head.Dependencies is { IsBlocked: false } && !head.IsUsedInDownstream);

		await MeasurePrepared(HttpMethod.Post, Categories, i => Task.FromResult(Request(HttpMethod.Post,
			$"{Categories}?academicYearId={year}", CategoryInput(i, false))),
			expected: Expected, requireFirstUnderTarget: requireFirstUnderTarget);
		await MeasurePrepared(HttpMethod.Put, Categories + "/{id}", i => Task.FromResult(Request(HttpMethod.Put,
			$"{Categories}/{data.Categories[i + 1].Id}", CategoryInput(i, true))),
			expected: Expected, requireFirstUnderTarget: requireFirstUnderTarget);
	}

	private async Task WriteScenariosAsync(Dataset d)
	{
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		object HeadInput(string name, Guid category) => new
		{
			name, feeCategoryId = category, incomeCategoryId = d.IncomeId,
			isConcessionApplied = true, description = "Synthetic benchmark"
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

		await MeasureCategoryWritesAsync(d);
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

		await MeasurePaymentTermCreateAsync(d);
		await MeasurePaymentTermWritesAsync(d);

		await MeasureStructureWritesAsync(d);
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
