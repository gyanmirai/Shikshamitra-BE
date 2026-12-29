using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;
using JsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class SalaryPaymentContract_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Payment_examples_match_the_MVC_serializer_and_all_wire_codes()
	{
		var web = factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
		var strict = new JsonSerializerOptions(web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
		var example = JsonNode.Parse(File.ReadAllText(ExamplePath()))!;
		example["version"]!.GetValue<int>().ShouldBe(1);
		var page = RoundTrip<SalaryPaymentMonthDto>("page");
		var selection = RoundTrip<SalaryPaymentSelectionDto>("selected");
		var query = RoundTrip<SalaryPaymentQueryDto>("query");
		var request = RoundTrip<SalaryPaymentSelectionInput>("selection");
		var bank = RoundTrip<CreateSalaryBankSheetDto>("bank");
		var opened = RoundTrip<OpenSalaryPaymentExceptionDto>("open");
		var confirmed = RoundTrip<ResolveSalaryPaymentExceptionDto>("confirmed");
		// Omitted paidAt means no transfer was made. It is not a zero timestamp.
		var unpaid = example["unpaid"].Deserialize<ResolveSalaryPaymentExceptionDto>(strict)!;
		unpaid.PaidAt.ShouldBeNull();
		unpaid.Resolution.ShouldBe("UNPAID");
		confirmed.PaidAt.ShouldNotBeNull();
		confirmed.DocumentId.ShouldBe(opened.DocumentId);
		unpaid.DocumentId.ShouldBe(opened.DocumentId);
		page.MonthYear.ShouldBe(example["monthYear"]!.GetValue<string>());
		request.MonthYear.ShouldBe(page.MonthYear);
		query.Filters.Single().Maximum.ShouldBe(request.Filters.Single().Maximum);
		var selected = selection.Items.Single();
		request.DocumentIds!.Single().ShouldBe(selected.DocumentId);
		bank.BankRevisions[selected.DocumentId].ShouldBe(selected.BankRevision);
		page.Items.Single(row => row.DocumentId == opened.DocumentId).PaymentException!.CanResolve.ShouldBeTrue();
		page.Summary.ReviewNetPay.ShouldBe(page.Items.Single(row => row.SheetIssue == SalaryBankSheetIssues.ExceptionPending).NetPay);
		AssertValues(typeof(SalaryBankSheetIssues), "issues");
		AssertValues(typeof(SalaryPaymentOutcomes), "outcomes");

		T RoundTrip<T>(string name) where T : class
		{
			var sample = example[name];
			var typed = sample.Deserialize<T>(strict)!;
			var actual = JsonSerializer.SerializeToNode(typed, web);
			JsonNode.DeepEquals(sample, actual).ShouldBeTrue($"The {name} example no longer matches the MVC contract.");
			return typed;
		}

		void AssertValues(Type codes, string name) =>
			codes.GetFields().Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!)
				.Order(StringComparer.Ordinal).ToArray().ShouldBe(example[name].Deserialize<string[]>(web)!);
	}

	private static string ExamplePath([CallerFilePath] string file = "") =>
		Path.Combine(Path.GetDirectoryName(file)!, "salary-payments.v1.json");
}
