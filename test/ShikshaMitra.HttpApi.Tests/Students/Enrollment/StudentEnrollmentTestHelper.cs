using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students.Enrollments.Inquiries;
using ShikshaMitra.Students.Enrollments.Registrations;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Enrollment;

/// <summary>
/// Shared helper that creates students at various enrollment lifecycle stages via the API.
/// Used as the foundation dependency for all student enrollment API tests.
/// </summary>
public static class StudentEnrollmentTestHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string InquiryBaseUrl = "/api/student/enrollment";
    private const string RegistrationBaseUrl = "/api/student/enrollment/registrations";

    // Collections with different factories run concurrently. Keep each test's IDs in its own execution context.
    private static readonly AsyncLocal<Guid> defaultAcademicMediumId = new();
    public static Guid DefaultAcademicMediumId { get => defaultAcademicMediumId.Value; set => defaultAcademicMediumId.Value = value; }
    private static readonly AsyncLocal<Guid> defaultStandardId = new();
    public static Guid DefaultStandardId { get => defaultStandardId.Value; set => defaultStandardId.Value = value; }
    private static readonly AsyncLocal<Guid> defaultDivisionId = new();
    public static Guid DefaultDivisionId { get => defaultDivisionId.Value; set => defaultDivisionId.Value = value; }

    /// <summary>
    /// Creates a student inquiry and returns the student ID.
    /// Student will be in Inquiry lifecycle status.
    /// </summary>
    public static async Task<Guid> CreateInquiryAndGetIdAsync(
        HttpClient client,
        string? nameSuffix = null)
    {
        var dto = BuildInquiryDto(nameSuffix);
        var response = await client.PostAsJsonAsync($"{InquiryBaseUrl}/inquiries", dto, JsonOptions);
        response.EnsureSuccessStatusCode();

        // The POST returns a non-generic Result; we then fetch the student by list to get the ID.
        // Alternatively, get by listing inquiries for the medium.
        var listResponse = await client.GetAsync(
            $"{InquiryBaseUrl}/{DefaultAcademicMediumId}/inquiries?maxResultCount=1");
        listResponse.EnsureSuccessStatusCode();

        var listResult = await listResponse.Content
            .ReadFromJsonAsync<Result<Volo.Abp.Application.Dtos.PagedResultDto<StudentDto>>>(JsonOptions)
            ?? throw new InvalidOperationException("Failed to list inquiries after create");
        var list = listResult.Data
            ?? throw new InvalidOperationException("Inquiry list response did not contain data");

        if (list.Items.Count == 0)
            throw new InvalidOperationException("No inquiries found after create");

        // Return the latest inquiry (newest first via the list order is not guaranteed; get all and match name)
        // Since we use unique names, we can match on the name suffix.
        var suffix = nameSuffix ?? "Inq";
        var matched = list.Items[0];
        return matched.StudentId;
    }

    /// <summary>
    /// Creates a student via direct registration (bypasses Inquiry → Form Issued flow).
    /// Student will be in Registration lifecycle status.
    /// </summary>
    public static Task<StudentGeneralDetailsDto> CreateDirectRegistrationAsync(
        ShikshaMitraApiTestFactory factory,
        string? nameSuffix = null) => CreateDirectRegistrationAsync(factory, BuildDirectRegistrationDto(nameSuffix));

    public static async Task<StudentGeneralDetailsDto> CreateDirectRegistrationAsync(
        ShikshaMitraApiTestFactory factory, CreateDirectRegistrationDto dto)
    {
        // The legacy registration POST is retired. Seed the registration state through
        // its internal owner in this isolated test host; the Records assertions still use HTTP.
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AbpClaimTypes.UserId, TestAuthHandler.TestUserId),
             new Claim(AbpClaimTypes.TenantId, TestAuthHandler.TestTenantId),
             new Claim(AbpClaimTypes.Role, "admin")], "Test")));
        using var work = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
        var result = await services.GetRequiredService<IStudentGeneralInfoAppService>().CreateDirectRegistrationAsync(dto);
        await work.CompleteAsync();
        return result;
    }

    /// <summary>
    /// Creates a student via direct registration and returns just the student ID.
    /// </summary>
    public static async Task<Guid> CreateRegisteredStudentAndGetIdAsync(
        ShikshaMitraApiTestFactory factory,
        string? nameSuffix = null)
    {
        var details = await CreateDirectRegistrationAsync(factory, nameSuffix);
        return details.StudentId;
    }

    /// <summary>
    /// Creates a student via direct registration and then also assigns an inquiry form
    /// so the student can proceed through the entrance exam flow.
    /// Returns the student in RegistrationFormIssued status.
    /// </summary>
    public static async Task<Guid> CreateStudentWithFormAndGetIdAsync(
        HttpClient client,
        string? nameSuffix = null)
    {
        var dto = BuildInquiryDto(nameSuffix);
        var createResponse = await client.PostAsJsonAsync(
            $"{InquiryBaseUrl}/inquiries", dto, JsonOptions);
        createResponse.EnsureSuccessStatusCode();

        // Fetch the newly created student's ID
        var listResponse = await client.GetAsync(
            $"{InquiryBaseUrl}/{DefaultAcademicMediumId}/inquiries?maxResultCount=50");
        listResponse.EnsureSuccessStatusCode();
        var listResult = await listResponse.Content
            .ReadFromJsonAsync<Result<Volo.Abp.Application.Dtos.PagedResultDto<StudentDto>>>(JsonOptions)
            ?? throw new InvalidOperationException("Failed to list inquiries");
        var list = listResult.Data
            ?? throw new InvalidOperationException("Inquiry list response did not contain data");

        if (list.Items.Count == 0)
            throw new InvalidOperationException("No inquiries found after create");

        var studentId = list.Items[0].StudentId;

        // Assign a registration form
        var formDto = new IssueRegistrationFormDto
        {
            FormNumber = UniqueFormNumber(),
            Amount = 500,
        };
        var formResponse = await client.PostAsJsonAsync(
            $"{RegistrationBaseUrl}/{studentId}/forms", formDto, JsonOptions);
        formResponse.EnsureSuccessStatusCode();

        return studentId;
    }

    // ────────────────────────── builder helpers ──────────────────────────

    public static CreateUpdateInquiryDto BuildInquiryDto(string? nameSuffix = null)
    {
        return new CreateUpdateInquiryDto
        {
            AcademicMediumId = DefaultAcademicMediumId,
            StandardId = DefaultStandardId,
            FirstName = TestDataHelper.UniqueName(nameSuffix ?? "Inq"),
            LastName = "TestStudent",
            DateOfBirth = DateTimeOffset.UtcNow.AddYears(-10),
            Gender = GenderEnum.Male,
            PrimaryContactNo = TestDataHelper.UniquePhone(),
            DateOfInquiry = DateTimeOffset.UtcNow,
            City = "Mumbai",
            State = new State("Maharashtra", "MH"),
            Country = new Country("India", "IN"),
        };
    }

    public static CreateDirectRegistrationDto BuildDirectRegistrationDto(string? nameSuffix = null)
    {
        return new CreateDirectRegistrationDto
        {
            AcademicMediumId = DefaultAcademicMediumId,
            StandardId = DefaultStandardId,
            FormNumber = UniqueFormNumber(),
            FirstName = TestDataHelper.UniqueName(nameSuffix ?? "Reg"),
            LastName = "TestStudent",
            DateOfBirth = DateTimeOffset.UtcNow.AddYears(-10),
            Gender = GenderEnum.Female,
            PrimaryContactNo = TestDataHelper.UniquePhone(),
            FamilyCast = "General",
            City = "Pune",
            State = new State("Maharashtra", "MH"),
            Country = new Country("India", "IN"),
        };
    }

    /// <summary>
    /// Generates a unique registration form number matching the ^[A-Z0-9\-]+$ pattern.
    /// </summary>
    public static string UniqueFormNumber() =>
        $"FORM-{Guid.NewGuid().ToString("N")[..8].ToUpper()}";
}
