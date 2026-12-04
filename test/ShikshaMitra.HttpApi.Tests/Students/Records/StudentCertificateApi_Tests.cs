using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Records;

public sealed class StudentCertificateApiTestFactory : ShikshaMitraApiTestFactory
{
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		// SQLite shares a single connection. Leave it available for the explicit issuance transaction.
		builder.ConfigureTestServices(services => services.PostConfigure<AbpUnitOfWorkDefaultOptions>(
			options => options.TransactionBehavior = UnitOfWorkTransactionBehavior.Disabled));
	}
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public class StudentCertificateApi_Tests : ShikshaMitraApiTestBase, IClassFixture<StudentCertificateApiTestFactory>
{
	private const string BaseUrl = "/api/students/records/certificates";
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

	public StudentCertificateApi_Tests(StudentCertificateApiTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Live_Preview_Data_Without_Persisting_Certificate()
	{
		var student = await SeedCertificateStudentAsync("CertPreview");
		var issueDate = new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero);

		var placeholdersResponse = await Client.GetAsync($"{BaseUrl}/placeholders");
		placeholdersResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await placeholdersResponse.Content.ReadAsStringAsync());
		var placeholders = await placeholdersResponse.Content.ReadFromJsonAsync<Result<List<string>>>(JsonOptions);
		placeholders.ShouldNotBeNull();
		placeholders.Data.ShouldNotBeNull().ShouldContain("StudentName");
		placeholders.Data.ShouldContain("Reason");

		var templateResponse = await Client.PutAsJsonAsync(
			$"{BaseUrl}/templates/{StudentCertificateType.Bonafide}",
			new StudentCertificateTemplateDto
			{
				CertificateType = StudentCertificateType.Bonafide,
				HeaderContent = "Certificate {{CertificateNo}} for {{StudentName}}",
				FooterContent = "Reason: {{Reason}}",
				LogoUrl = "https://static.example.test/school-logo.png",
				SchoolAddress = "Main Campus"
			},
			JsonOptions);
		templateResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await templateResponse.Content.ReadAsStringAsync());

		var previewResponse = await Client.PostAsJsonAsync(
			$"{BaseUrl}/preview",
			new StudentCertificatePreviewRequestDto
			{
				StudentId = student.StudentId,
				CertificateType = StudentCertificateType.Bonafide,
				IssueDate = issueDate,
				IncludeBranding = true,
				CertificateFields = new Dictionary<string, string?>
				{
					["Reason"] = "Scholarship application"
				}
			},
			JsonOptions);

		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await previewResponse.Content.ReadAsStringAsync());
		var preview = await previewResponse.Content.ReadFromJsonAsync<Result<StudentCertificateResponseDto>>(JsonOptions);
		preview.ShouldNotBeNull();
		preview.Data.ShouldNotBeNull();
		preview.Data.CertificateId.ShouldBeNull();
		preview.Data.CertificateNo.ShouldStartWith("CERT-BON-2026-");
		preview.Data.Status.ShouldBe("Draft");
		preview.Data.Student.StudentId.ShouldBe(student.StudentId);
		preview.Data.Student.StudentName.ShouldContain(student.FirstName);
		preview.Data.CertificateData["Reason"].ShouldBe("Scholarship application");
		preview.Data.PlaceholderValues["Reason"].ShouldBe("Scholarship application");
		preview.Data.Template.RenderedHeaderContent.ShouldContain(student.FirstName);
		preview.Data.Template.RenderedHeaderContent.ShouldContain(preview.Data.CertificateNo);
		preview.Data.Template.RenderedFooterContent.ShouldContain("Scholarship application");
		preview.Data.Template.LogoUrl.ShouldBe("https://static.example.test/school-logo.png");
		preview.Data.Template.SchoolAddress.ShouldBe("Main Campus");
		preview.Data.Organization.LogoUrl.ShouldBe("https://static.example.test/school-logo.png");
		preview.Data.Organization.Address.ShouldBe("Main Campus");

		var historyResponse = await Client.GetAsync($"{BaseUrl}/students/{student.StudentId}/history");
		historyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await historyResponse.Content.ReadAsStringAsync());
		var history = await historyResponse.Content.ReadFromJsonAsync<Result<List<StudentCertificateHistoryDto>>>(JsonOptions);
		history.ShouldNotBeNull();
		history.Data.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Generate_History_Duplicate_And_Pdf_Separately()
	{
		var student = await SeedCertificateStudentAsync("CertGenerate");
		var issueDate = new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero);
		var generated = await GenerateCertificateAsync(student.StudentId, StudentCertificateType.Character, issueDate, "Conduct verification");
		generated.CertificateNo.ShouldStartWith("CERT-CHA-2026-");
		generated.Status.ShouldBe("Generated");

		var historyResponse = await Client.GetAsync($"{BaseUrl}/students/{student.StudentId}/history");
		historyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await historyResponse.Content.ReadAsStringAsync());
		var history = await historyResponse.Content.ReadFromJsonAsync<Result<List<StudentCertificateHistoryDto>>>(JsonOptions);
		history.ShouldNotBeNull();
		history.Data.ShouldHaveSingleItem();
		history.Data[0].CertificateId.ShouldBe(generated.CertificateId!.Value);
		history.Data[0].SupportedActions.ShouldContain("Duplicate");
		history.Data[0].SupportedActions.ShouldContain("Download");

		var duplicateResponse = await Client.PostAsJsonAsync(
			$"{BaseUrl}/{generated.CertificateId}/duplicate",
			new StudentDocumentActionDto { Reason = "Replacement certificate requested" }, JsonOptions);
		duplicateResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await duplicateResponse.Content.ReadAsStringAsync());
		var duplicate = await duplicateResponse.Content.ReadFromJsonAsync<Result<StudentCertificateResponseDto>>(JsonOptions);
		duplicate.ShouldNotBeNull();
		duplicate.Data.ShouldNotBeNull();
		duplicate.Data.CertificateId.ShouldNotBe(generated.CertificateId);
		duplicate.Data.CertificateNo.ShouldStartWith($"CERT-CHA-{duplicate.Data.IssueDate.Year}-");
		duplicate.Data.CertificateNo.ShouldNotBe(generated.CertificateNo);
		duplicate.Data.CertificateData["Reason"].ShouldBe("Conduct verification");

		var updatedHistoryResponse = await Client.GetAsync($"{BaseUrl}/students/{student.StudentId}/history");
		updatedHistoryResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await updatedHistoryResponse.Content.ReadAsStringAsync());
		var updatedHistory = await updatedHistoryResponse.Content.ReadFromJsonAsync<Result<List<StudentCertificateHistoryDto>>>(JsonOptions);
		updatedHistory.ShouldNotBeNull();
		updatedHistory.Data.ShouldNotBeNull().Count.ShouldBe(2);

		var pdfResponse = await Client.GetAsync($"{BaseUrl}/{generated.CertificateId}/pdf");
		pdfResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await pdfResponse.Content.ReadAsStringAsync());
		pdfResponse.Content.Headers.ContentType?.MediaType.ShouldBe("application/pdf");
		var pdfBytes = await pdfResponse.Content.ReadAsByteArrayAsync();
		pdfBytes.Length.ShouldBeGreaterThan(100);
		pdfBytes.Take(4).ToArray().ShouldBe(new byte[] { 0x25, 0x50, 0x44, 0x46 });
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Enforce_Student_Scope_For_Certificate_Actions()
	{
		var student = await SeedCertificateStudentAsync("CertScope");
		var generated = await GenerateCertificateAsync(
			student.StudentId,
			StudentCertificateType.Character,
			new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero),
			"Scope seed");

		using var scopedClient = CreateClientAs(await SeedUnscopedActorAsync());

		var previewResponse = await scopedClient.PostAsJsonAsync(
			$"{BaseUrl}/preview",
			new StudentCertificatePreviewRequestDto
			{
				StudentId = student.StudentId,
				CertificateType = StudentCertificateType.Character,
				IssueDate = new DateTimeOffset(2026, 6, 21, 0, 0, 0, TimeSpan.Zero),
				CertificateFields = new Dictionary<string, string?>
				{
					["Reason"] = "Scope preview"
				}
			},
			JsonOptions);
		await ShouldBeScopeDeniedAsync(previewResponse);

		var generateResponse = await scopedClient.PostAsJsonAsync(
			BaseUrl,
			new CreateStudentCertificateDto
			{
				StudentId = student.StudentId,
				CertificateType = StudentCertificateType.Character,
				IssueDate = new DateTimeOffset(2026, 6, 22, 0, 0, 0, TimeSpan.Zero),
				IdempotencyKey = Guid.NewGuid().ToString("N"),
				CertificateFields = new Dictionary<string, string?>
				{
					["Reason"] = "Scope generate"
				}
			},
			JsonOptions);
		await ShouldBeScopeDeniedAsync(generateResponse);

		var historyResponse = await scopedClient.GetAsync($"{BaseUrl}/students/{student.StudentId}/history");
		await ShouldBeScopeDeniedAsync(historyResponse);

		var getResponse = await scopedClient.GetAsync($"{BaseUrl}/{generated.CertificateId}");
		await ShouldBeScopeDeniedAsync(getResponse);

		var duplicateResponse = await scopedClient.PostAsJsonAsync($"{BaseUrl}/{generated.CertificateId}/duplicate",
			new StudentDocumentActionDto { Reason = "Replacement certificate requested" }, JsonOptions);
		await ShouldBeScopeDeniedAsync(duplicateResponse);

		var pdfResponse = await scopedClient.GetAsync($"{BaseUrl}/{generated.CertificateId}/pdf");
		await ShouldBeScopeDeniedAsync(pdfResponse);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Stored_Certificate_Snapshot_After_Student_And_Template_Change()
	{
		var student = await SeedCertificateStudentAsync("CertSnapshot");
		var issueDate = new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero);
		await UpsertTemplateAsync(
			StudentCertificateType.Bonafide,
			"Stored {{CertificateNo}} for {{StudentName}}",
			"Stored reason {{Reason}} on {{IssueDate}}",
			"https://static.example.test/original-logo.png",
			"Original Campus");

		var generated = await GenerateCertificateAsync(
			student.StudentId,
			StudentCertificateType.Bonafide,
			issueDate,
			"Stored snapshot");

		await RenameStudentAsync(student.StudentId, "MutatedCertificateName");
		await UpsertTemplateAsync(
			StudentCertificateType.Bonafide,
			"Mutated {{CertificateNo}} for {{StudentName}}",
			"Mutated reason {{Reason}}",
			"https://static.example.test/mutated-logo.png",
			"Mutated Campus");

		var stored = await GetCertificateAsync(generated.CertificateId!.Value);
		stored.CertificateNo.ShouldBe(generated.CertificateNo);
		stored.CertificateData["StudentName"].ShouldBe(generated.CertificateData["StudentName"]);
		stored.Student.StudentName.ShouldBe(generated.Student.StudentName);
		stored.Student.StudentName.ShouldNotContain("MutatedCertificateName");
		stored.Template.HeaderContent.ShouldBe("Stored {{CertificateNo}} for {{StudentName}}");
		stored.Template.RenderedHeaderContent.ShouldBe(generated.Template.RenderedHeaderContent);
		stored.Template.LogoUrl.ShouldBe("https://static.example.test/original-logo.png");
		stored.Template.SchoolAddress.ShouldBe("Original Campus");
		stored.Organization.LogoUrl.ShouldBe("https://static.example.test/original-logo.png");
		stored.Organization.Address.ShouldBe("Original Campus");

		var pdfResponse = await Client.GetAsync($"{BaseUrl}/{generated.CertificateId}/pdf");
		pdfResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await pdfResponse.Content.ReadAsStringAsync());

		var duplicateResponse = await Client.PostAsJsonAsync($"{BaseUrl}/{generated.CertificateId}/duplicate",
			new StudentDocumentActionDto { Reason = "Replacement certificate requested" }, JsonOptions);
		duplicateResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await duplicateResponse.Content.ReadAsStringAsync());
		var duplicate = await duplicateResponse.Content.ReadFromJsonAsync<Result<StudentCertificateResponseDto>>(JsonOptions);
		duplicate.ShouldNotBeNull();
		duplicate.Data.ShouldNotBeNull();
		duplicate.Data.CertificateId.ShouldNotBe(generated.CertificateId);
		duplicate.Data.CertificateNo.ShouldNotBe(generated.CertificateNo);
		duplicate.Data.Student.StudentName.ShouldBe(generated.Student.StudentName);
		duplicate.Data.CertificateData["StudentName"].ShouldBe(generated.CertificateData["StudentName"]);
		duplicate.Data.CertificateData["Reason"].ShouldBe("Stored snapshot");
		duplicate.Data.CertificateData["CertificateNo"].ShouldBe(duplicate.Data.CertificateNo);
		duplicate.Data.CertificateData["IssueDate"].ShouldBe(duplicate.Data.IssueDate.ToString("yyyy-MM-dd"));
		duplicate.Data.Template.HeaderContent.ShouldBe("Stored {{CertificateNo}} for {{StudentName}}");
		duplicate.Data.Template.RenderedHeaderContent.ShouldContain(duplicate.Data.CertificateNo);
		duplicate.Data.Template.RenderedHeaderContent.ShouldContain(generated.Student.StudentName);
		duplicate.Data.Template.RenderedHeaderContent.ShouldNotContain("MutatedCertificateName");
		duplicate.Data.Template.LogoUrl.ShouldBe("https://static.example.test/original-logo.png");
		duplicate.Data.Organization.Address.ShouldBe("Original Campus");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Generate_Distinct_Certificate_Numbers_For_Repeated_Requests()
	{
		var student = await SeedCertificateStudentAsync("CertRepeated");
		var issueDate = new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero);
		var exitId = await SeedApprovedExitAsync(student.StudentId, student.EnrollmentId, issueDate.UtcDateTime);
		var certificateNumbers = new List<string>();
		for (var index = 0; index < 3; index++)
		{
			var issued = await GenerateCertificateAsync(student.StudentId, StudentCertificateType.Leaving, issueDate,
				$"Leaving certificate request {index + 1}", exitId);
			issued.TransitionId.ShouldBe(exitId);
			certificateNumbers.Add(issued.CertificateNo);
		}

		certificateNumbers.Distinct().Count().ShouldBe(3);
		certificateNumbers.ShouldAllBe(number => number.StartsWith("CERT-LC-2026-", StringComparison.Ordinal));
	}

	private async Task<StudentCertificateResponseDto> GenerateCertificateAsync(
		Guid studentId,
		StudentCertificateType certificateType,
		DateTimeOffset issueDate,
		string reason,
		Guid? transitionId = null)
	{
		var response = await Client.PostAsJsonAsync(
			BaseUrl,
			new CreateStudentCertificateDto
			{
				StudentId = studentId,
				CertificateType = certificateType,
				IssueDate = issueDate,
				IdempotencyKey = Guid.NewGuid().ToString("N"),
				TransitionId = transitionId,
				CertificateFields = new Dictionary<string, string?>
				{
					["Reason"] = reason
				}
			},
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var body = await response.Content.ReadFromJsonAsync<Result<StudentCertificateResponseDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Data.ShouldNotBeNull();
		body.Data.CertificateId.ShouldNotBeNull();
		return body.Data;
	}

	private async Task<StudentCertificateResponseDto> GetCertificateAsync(Guid certificateId)
	{
		var response = await Client.GetAsync($"{BaseUrl}/{certificateId}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var body = await response.Content.ReadFromJsonAsync<Result<StudentCertificateResponseDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Data.ShouldNotBeNull();
		return body.Data;
	}

	private async Task UpsertTemplateAsync(
		StudentCertificateType certificateType,
		string headerContent,
		string footerContent,
		string logoUrl,
		string schoolAddress)
	{
		var templateResponse = await Client.PutAsJsonAsync(
			$"{BaseUrl}/templates/{certificateType}",
			new StudentCertificateTemplateDto
			{
				CertificateType = certificateType,
				HeaderContent = headerContent,
				FooterContent = footerContent,
				LogoUrl = logoUrl,
				SchoolAddress = schoolAddress
			},
			JsonOptions);

		templateResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await templateResponse.Content.ReadAsStringAsync());
	}

	private Task<(Guid StudentId, string FirstName, Guid EnrollmentId)> SeedCertificateStudentAsync(string firstName) =>
		InTestTenantAsync(async services =>
		{
			var student = new Student(Guid.NewGuid(), TenantId, firstName, null, "Student", Factory.SeededAcademicYearId,
				Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId,
				Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, autoSave: true);
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), TenantId, student.Id, Factory.SeededAcademicYearId,
				Factory.SeededStandardId, Factory.SeededDivisionId);
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(enrollment, autoSave: true);
			return (student.Id, firstName, enrollment.Id);
		});

	private Task<Guid> SeedUnscopedActorAsync() => InTestTenantAsync(async services =>
	{
		var id = Guid.NewGuid();
		var name = $"certificate-unscoped-{id:N}";
		await services.GetRequiredService<IRepository<IdentityUser, Guid>>()
			.InsertAsync(new IdentityUser(id, name, $"{name}@example.test", TenantId), autoSave: true);
		return id;
	});

	private Task<Guid> SeedApprovedExitAsync(Guid studentId, Guid enrollmentId, DateTime effectiveDate) =>
		InTestTenantAsync(async services =>
		{
			var yearId = Factory.SeededAcademicYearId;
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TenantId, yearId, Guid.NewGuid().ToString("N"), "{}", "[]");
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, autoSave: true);
			var exit = new StudentRecordTransition(Guid.NewGuid(), TenantId, batch.Id, studentId, yearId, enrollmentId,
				"Withdraw", "School transfer verified", effectiveDate, "{}", "{}", null, StudentRecordsPolicy.Starter().ToJson(),
				"[]", Guid.Parse(TestAuthHandler.TestUserId), approvalStageCount: 0);
			await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(exit, autoSave: true);
			return exit.Id;
		});

	private async Task<T> InTestTenantAsync<T>(Func<IServiceProvider, Task<T>> action)
	{
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var uow = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var result = await action(services.ServiceProvider);
		await uow.CompleteAsync();
		return result;
	}

	private async Task RenameStudentAsync(Guid studentId, string firstName)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var studentRepository = scope.ServiceProvider.GetRequiredService<IStudentRepository>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var student = await studentRepository.GetInquiryForUpdateAsync(studentId)
			              ?? throw new InvalidOperationException($"Student not found: {studentId}");

			student.UpdateGeneralInformation(firstName, student.MiddleName, student.LastName);

			await studentRepository.UpdateAsync(student, autoSave: false);
			await uow.CompleteAsync();
		}
	}

	private static async Task ShouldBeScopeDeniedAsync(HttpResponseMessage response)
	{
		var content = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBeOneOf(new[] { HttpStatusCode.BadRequest, HttpStatusCode.Forbidden }, content);
		content.ShouldContain("UserScope:AccessDenied");
	}
}
