using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Finance.Charges;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public class ChargeEligibleStudentsApi_Tests(ShikshaMitraApiTestFactory factory) : ChargeApiTestsBase(factory)
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Charge_reads_exclude_a_student_moved_between_scope_and_projection(bool eligible)
	{
		var (student, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var category = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		await ChargeTestHelper.CreateChargeAsync(Client, student, category);
		using var teacher = CreateClientAs(Guid.NewGuid());
		var otherDivision = await ChargeAndConcessionQueryProbe.RestrictToSeededDivisionAsync(Factory, teacher, newUser: true);
		var url = eligible
			? $"{BaseUrl}/eligible-students?academicYearId={Factory.SeededAcademicYearId}" +
				$"&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}" +
				$"&classIds={Factory.SeededStandardId}&chargeCategoryId={category}&charged=true"
			: $"{BaseUrl}/lines?academicYearId={Factory.SeededAcademicYearId}&pageSize=100";
		var before = await teacher.GetFromJsonAsync<LookupResponse>(url, JsonOptions);
		before!.Items.ShouldContain(item => item.StudentId == student);
		using var request = new HttpRequestMessage(HttpMethod.Get, url);
		using var probe = new ChargeAndConcessionQueryProbe(Factory.Services, request, _ => { });
		probe.MoveBeforeRead(student, otherDivision, sql =>
			sql.Contains("\"AppStudents\"") && sql.Contains("\"FirstName\"") &&
			(eligible || sql.Contains("\"Finance_Charges\"")));
		using var response = await teacher.SendAsync(request);
		response.EnsureSuccessStatusCode();
		probe.Moved.ShouldBeTrue();
		var after = await response.Content.ReadFromJsonAsync<LookupResponse>(JsonOptions);
		after!.Items.ShouldNotContain(item => item.StudentId == student);
		if (eligible)
		{
			after.CandidateStudentIds.ShouldNotContain(student);
			after.MatchingStudentIds.ShouldNotContain(student);
			after.MatchingStudentNames.ContainsKey(student).ShouldBeFalse();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Eligible_student_page_keeps_live_scope_assignment_and_category_checks()
	{
		var (student, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var category = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		await ChargeTestHelper.CreateChargeAsync(Client, student, category);
		using var request = new HttpRequestMessage(HttpMethod.Get,
			$"{BaseUrl}/eligible-students?academicYearId={Factory.SeededAcademicYearId}" +
			$"&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}" +
			$"&classIds={Factory.SeededStandardId}&chargeCategoryId={category}&charged=true&page=1&pageSize=10");
		var pages = new List<bool>();
		using var probe = new ChargeAndConcessionQueryProbe(Factory.Services, request, sql =>
		{
			if (sql.Contains("\"AppStudents\"") && sql.Contains("\"FirstName\"") && sql.Contains("LIMIT"))
				pages.Add(sql.Contains("\"Finance_StudentFeeStructures\"") && sql.Contains("\"Finance_Charges\"") &&
					sql.IndexOf("\"AppStudents\"", StringComparison.Ordinal) != sql.LastIndexOf("\"AppStudents\"", StringComparison.Ordinal));
		});
		using var response = await Client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		var result = await response.Content.ReadFromJsonAsync<LookupResponse>(JsonOptions);
		result!.Items.Single().StudentId.ShouldBe(student);
		result.MatchingStudentIds.ShouldContain(student);
		pages.ShouldNotBeEmpty();
		pages.ShouldAllBe(scoped => scoped);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Charge_line_count_and_page_keep_student_placement_scope_in_both_statements()
	{
		await CreatePendingChargeAsync();
		using var request = new HttpRequestMessage(HttpMethod.Get,
			$"{BaseUrl}/lines?academicYearId={Factory.SeededAcademicYearId}&page=1&pageSize=10");
		var reads = new List<bool>();
		using var probe = new ChargeAndConcessionQueryProbe(Factory.Services, request, sql =>
		{
			// One student join supplies display names. A separate scoped student query checks current placement.
			if (sql.Contains("\"Finance_Charges\"") && sql.Contains("\"AppStudents\""))
				reads.Add(sql.IndexOf("\"AppStudents\"", StringComparison.Ordinal) != sql.LastIndexOf("\"AppStudents\"", StringComparison.Ordinal));
		});
		using var response = await Client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		var result = await response.Content.ReadFromJsonAsync<ChargeLineListResponse>(JsonOptions);
		result!.Items.ShouldNotBeEmpty();
		reads.Count.ShouldBe(2);
		reads.ShouldAllBe(scoped => scoped);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Lookup_pages_eligible_students_without_losing_the_full_audience()
	{
		var (first, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var (second, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var (unassigned, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var query = $"{BaseUrl}/eligible-students?academicYearId={Factory.SeededAcademicYearId}" +
			$"&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}" +
			$"&classIds={Factory.SeededStandardId}&page=1&pageSize=1";
		var response = await Client.GetAsync(query);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var data = await response.Content.ReadFromJsonAsync<LookupResponse>(JsonOptions);
		data.ShouldNotBeNull();
		data.Items.Count.ShouldBe(1);
		data.CandidateStudentIds.ShouldContain(first);
		data.CandidateStudentIds.ShouldContain(second);
		data.CandidateStudentIds.ShouldNotContain(unassigned);
		data.MatchingStudentIds.Count.ShouldBe(data.TotalCount);
		data.MatchingStudentNames.Keys.ShouldContain(first);
		data.MatchingStudentNames[first].ShouldNotBeNullOrWhiteSpace();
		data.TotalCount.ShouldBeGreaterThanOrEqualTo(2);
		var secondPage = await Client.GetFromJsonAsync<LookupResponse>(
			query.Replace("page=1", "page=2"), JsonOptions);
		secondPage.ShouldNotBeNull();
		secondPage.CandidateStudentIds.ShouldBe(data.CandidateStudentIds);
		secondPage.Items.Single().StudentId.ShouldNotBe(data.Items.Single().StudentId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Lookup_search_filters_rows_without_shrinking_the_confirmed_audience()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var url = $"{BaseUrl}/eligible-students?academicYearId={Factory.SeededAcademicYearId}" +
			$"&boardId={Factory.SeededBoardId}&educationMediumId={Factory.SeededMediumId}" +
			$"&classIds={Factory.SeededStandardId}&search=NO_SUCH_STUDENT_{Guid.NewGuid():N}";
		var result = await Client.GetFromJsonAsync<LookupResponse>(url, JsonOptions);
		result.ShouldNotBeNull();
		result.CandidateStudentIds.ShouldContain(studentId);
		result.MatchingStudentIds.ShouldBeEmpty();
		result.MatchingStudentNames.ShouldBeEmpty();
		result.Items.ShouldBeEmpty();
		result.TotalCount.ShouldBe(0);
	}

	public sealed class LookupResponse
	{
		public List<LookupItem> Items { get; set; } = [];
		public List<Guid> CandidateStudentIds { get; set; } = [];
		public List<Guid> MatchingStudentIds { get; set; } = [];
		public Dictionary<Guid, string> MatchingStudentNames { get; set; } = [];
		public int TotalCount { get; set; }
	}

	public sealed class LookupItem
	{
		public Guid StudentId { get; set; }
	}
}
