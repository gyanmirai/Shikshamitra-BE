using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Student_profile_reads_postgres_keep_payloads_and_bound_repeated_queries()
	{
		Client.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		var fixture = await SeedInlineFormPostgresAsync(rollNumber: 103);
		var photo = new byte[] { 0xff, 0xd8, 0xff, 0xd9 };
		var blob = $"student-record-photo/{TenantId}/{fixture.StudentId}/test.jpg";
		var unassignedUser = await InTenantAsync(async services =>
		{
			var userId = Guid.NewGuid();
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
				new IdentityUser(userId, $"profile-{userId:N}", $"profile-{userId:N}@example.test", TenantId), autoSave: true);
			var students = services.GetRequiredService<IStudentRepository>();
			var student = await students.GetAsync(fixture.StudentId);
			await services.GetRequiredService<IBlobContainer>().SaveAsync(blob, photo);
			student.SetPhotoBlobName(blob);
			await students.UpdateAsync(student, autoSave: true);
			return userId;
		});

		var root = $"/api/students/records/{fixture.StudentId}";
		var year = $"?academicYearId={factory.SeededAcademicYearId}";
		var routes = new[]
		{
			(Name: "details", Url: root + "/details" + year, QueryLimit: 120),
			(Name: "form-snapshot", Url: root + "/details/form-snapshot", QueryLimit: 105),
			(Name: "profile", Url: root + "/profile" + year, QueryLimit: 58),
			(Name: "photo", Url: root + "/photo", QueryLimit: 40)
		};
		var database = new NpgsqlConnectionStringBuilder(factory.ConnectionString).Database.ShouldNotBeNull();
		var reference = new Dictionary<string, byte[]>();
		foreach (var route in routes)
		{
			using var response = await Client.GetAsync(route.Url);
			response.StatusCode.ShouldBe(HttpStatusCode.OK);
			if (route.Name == "photo") response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("image/jpeg");
			reference.Add(route.Name, await response.Content.ReadAsByteArrayAsync());
		}

		using var details = JsonDocument.Parse(reference["details"]);
		details.RootElement.GetProperty("data").GetProperty("formSources")[0]
			.GetProperty("submissionId").GetGuid().ShouldBe(fixture.SubmissionId);
		using var snapshot = JsonDocument.Parse(reference["form-snapshot"]);
		snapshot.RootElement.GetProperty("snapshot").GetString().ShouldNotBeNullOrWhiteSpace();
		var captured = snapshot.RootElement.GetProperty("data").GetProperty("sources")[0];
		captured.GetProperty("submissionId").GetGuid().ShouldBe(fixture.SubmissionId);
		captured.GetProperty("values").GetProperty("NOTES").GetString().ShouldBe("Original submitted note");
		using var profile = JsonDocument.Parse(reference["profile"]);
		var summary = profile.RootElement.GetProperty("data");
		summary.GetProperty("studentId").GetGuid().ShouldBe(fixture.StudentId);
		summary.GetProperty("academicYearId").GetGuid().ShouldBe(factory.SeededAcademicYearId);
		summary.GetProperty("recordsAccess").GetString().ShouldBe("Full");
		reference["photo"].ShouldBe(photo);

		var repeatedEligibilityReads = 0;
		for (var sample = 0; sample < 7; sample++)
		{
			foreach (var route in routes)
			{
				using var capture = new SelectCommandCapture(string.Empty, database);
				var timer = Stopwatch.StartNew();
				using var response = await Client.GetAsync(route.Url);
				var body = await response.Content.ReadAsByteArrayAsync();
				timer.Stop();
				response.StatusCode.ShouldBe(HttpStatusCode.OK);
				body.ShouldBe(reference[route.Name]);
				var reads = capture.Commands.ToArray();
				output.WriteLine(FormattableString.Invariant(
					$"student-profile-perf route={route.Name} httpMs={timer.Elapsed.TotalMilliseconds:F2} reads={reads.Length}"));
				reads.Length.ShouldBeLessThanOrEqualTo(route.QueryLimit, $"SELECT budget for {route.Name}");
				if (route.Name == "details")
					repeatedEligibilityReads = Math.Max(repeatedEligibilityReads, reads.Count(sql =>
						sql.Contains("FROM \"AppStudentRecordRenewalCases\"", StringComparison.Ordinal)));
			}
		}
		repeatedEligibilityReads.ShouldBeLessThanOrEqualTo(1);

		var view = ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View;
		var changeView = ShikshaMitraSubmodulePermissions.Students.Records_Changes.View;
		var changeAdd = ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create;
		foreach (var route in routes)
		{
			using var denied = await GetWithPermissionsAsync(route.Url, changeView, changeAdd);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
		foreach (var changePermission in new[] { changeView, changeAdd })
		{
			using var denied = await GetWithPermissionsAsync(root + "/details/form-snapshot", view, changePermission);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		using var unassigned = CreateClientAs(unassignedUser);
		unassigned.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		unassigned.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, view);
		using var deniedPhoto = await unassigned.GetAsync(root + "/photo");
		deniedPhoto.IsSuccessStatusCode.ShouldBeFalse();
		(await deniedPhoto.Content.ReadAsStringAsync()).ShouldContain(UserScopeErrorCodes.AccessDenied);

		using var readOnly = await GetWithPermissionsAsync(root + "/details" + year, view, changeAdd);
		readOnly.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var protectedDetails = JsonDocument.Parse(await readOnly.Content.ReadAsByteArrayAsync());
		var data = protectedDetails.RootElement.GetProperty("data");
		data.GetProperty("formSources")[0].GetProperty("formEditableFieldCodes").GetArrayLength().ShouldBe(0);
		var general = data.GetProperty("structuredSections").EnumerateArray()
			.Single(section => section.GetProperty("section").GetString() == "general");
		general.GetProperty("isMasked").GetBoolean().ShouldBeTrue();

		async Task<HttpResponseMessage> GetWithPermissionsAsync(string url, params string[] permissions)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, url);
			request.Headers.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(',', permissions));
			return await Client.SendAsync(request);
		}
	}
}
