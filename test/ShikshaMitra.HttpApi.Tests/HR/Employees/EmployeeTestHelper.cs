using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.Data;
using Volo.Abp.Identity;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

public static class EmployeeTestHelper
{
	// Limited staff writers can only delegate roles whose grants they also hold.
	public static async Task<Guid> CreateUnprivilegedRoleAsync(ShikshaMitraApiTestFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var role = new IdentityRole(Guid.NewGuid(), $"Draft staff {Guid.NewGuid():N}", tenantId);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Teaching);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await scope.ServiceProvider.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role);
		await unit.CompleteAsync();
		return role.Id;
	}

	public static async Task SetActiveStatusForTestAsync(ShikshaMitraApiTestFactory factory, Guid employeeId)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>()
			.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var manager = scope.ServiceProvider.GetRequiredService<EmployeeManager>();
		var repository = scope.ServiceProvider.GetRequiredService<IEmployeeRepository>();
		var employee = await manager.UpdateEmployeeStatusAsync(employeeId, EmployeeStatusType.Active, "Active employee search fixture");
		await repository.UpdateAsync(employee, autoSave: true);
		await unit.CompleteAsync();
	}

	public static async Task SetWorkShiftForTestAsync(
		ShikshaMitraApiTestFactory factory, Guid employeeId, Guid shiftId, DateOnly? effectiveFrom = null)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var shift = await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().GetAsync(shiftId);
		var from = effectiveFrom ?? EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(
			await services.GetRequiredService<IEmployeeRepository>().GetAsync(employeeId));
		var assignments = services.GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>();
		var initial = await assignments.GetListAsync(x => x.EmployeeId == employeeId);
		await assignments.DeleteManyAsync(initial, autoSave: true);
		await assignments.InsertAsync(new EmployeeShiftAssignment(Guid.NewGuid(), employeeId, shift, from));
		await unit.CompleteAsync();
	}

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	// xUnit runs different factories concurrently. Keep each fixture's IDs in its own execution context.
	private static readonly AsyncLocal<Guid> roleId = new();
	public static Guid DefaultRoleId { get => roleId.Value; set => roleId.Value = value; }
	private static readonly AsyncLocal<Guid> shiftId = new();
	public static Guid DefaultShiftId { get => shiftId.Value; set => shiftId.Value = value; }
	private static readonly AsyncLocal<Guid> academicYearId = new();
	public static Guid DefaultAcademicYearId { get => academicYearId.Value; set => academicYearId.Value = value; }
	private static readonly AsyncLocal<Guid> boardId = new();
	public static Guid DefaultBoardId { get => boardId.Value; set => boardId.Value = value; }
	private static readonly AsyncLocal<Guid> mediumId = new();
	public static Guid DefaultMediumId { get => mediumId.Value; set => mediumId.Value = value; }
	private static readonly AsyncLocal<Guid> mediumStageId = new();
	public static Guid DefaultMediumStageId { get => mediumStageId.Value; set => mediumStageId.Value = value; }
	public static DateOnly SchoolToday => DateOnly.FromDateTime(
		TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")));

	public static async Task<PersonalInfoResponse> CreateEmployeeAsync(
		HttpClient client,
		string? firstNameSuffix = null,
		bool isTeaching = true,
		DateTime? dateOfJoining = null,
		string? department = null,
		ShikshaMitraApiTestFactory? factory = null)
	{
		var personalInfo = BuildPersonalInfoRequest(firstNameSuffix);
		personalInfo.IsTeaching = isTeaching;
		personalInfo.Department = department;
		personalInfo.RoleId = factory != null && isTeaching
			? factory.SeededRoleId
			: await ResolveCompatibleRoleIdAsync(client, isTeaching);
		if (factory != null)
			personalInfo.InitialWorkShiftAssignment!.WorkShiftId = factory.SeededShiftId;
		if (dateOfJoining.HasValue)
		{
			personalInfo.Doj = dateOfJoining.Value;
			var joiningDate = DateOnly.FromDateTime(personalInfo.Doj);
			var initialShift = personalInfo.InitialWorkShiftAssignment!;
			if (initialShift.EffectiveFrom < joiningDate)
				initialShift.EffectiveFrom = joiningDate;
		}
		var jsonData = JsonSerializer.Serialize(personalInfo, JsonOptions);

		using var content = new MultipartFormDataContent();
		content.Add(new StringContent(jsonData), "data");

		var response = await client.PostAsync("/api/employees/personal-info", content);
		if (!response.IsSuccessStatusCode)
		{
			var payload = await response.Content.ReadAsStringAsync();
			throw new HttpRequestException(
				$"Employee create failed with {(int) response.StatusCode} {response.StatusCode}: {payload}",
				null,
				response.StatusCode);
		}

		var employee = await response.Content.ReadFromJsonAsync<PersonalInfoResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create test employee");
		await AssignDefaultAcademicPermissionAsync(client, employee, factory);
		return employee;
	}

	private static async Task<Guid> ResolveCompatibleRoleIdAsync(HttpClient client, bool isTeaching)
	{
		if (isTeaching)
		{
			return DefaultRoleId;
		}

		using var response = await client.GetAsync("/api/identity/roles?skipCount=0&maxResultCount=1000");
		response.EnsureSuccessStatusCode();
		using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

		Guid? bothGroupsRoleId = null;
		foreach (var role in document.RootElement.GetProperty("items").EnumerateArray())
		{
			var roleName = ReadString(role, "name");
			var extraProperties = role.GetProperty("extraProperties");
			var roleAudience = ReadString(extraProperties, EmployeeRoleAudience.ExtraPropertyName);
			if (!string.Equals(roleAudience, EmployeeRoleAudience.Employee, StringComparison.Ordinal) ||
				!ReadBoolean(extraProperties, EmployeeOnboardingRoleAssignment.ExtraPropertyName) ||
				EmployeeOnboardingRoleAssignment.IsReservedSystemRole(roleName))
			{
				continue;
			}

			var groupAudience = ReadString(extraProperties, EmployeeGroupAudience.ExtraPropertyName);
			if (!EmployeeGroupAudience.IsAssignableTo(groupAudience, EmployeeGroupType.NonTeaching))
			{
				continue;
			}

			var roleId = role.GetProperty("id").GetGuid();
			if (string.Equals(
					EmployeeGroupAudience.ResolveOrDefault(groupAudience),
					EmployeeGroupAudience.NonTeaching,
					StringComparison.Ordinal))
			{
				return roleId;
			}

			bothGroupsRoleId ??= roleId;
		}

		return bothGroupsRoleId
			?? throw new InvalidOperationException("No employee role is available for the non-teaching group.");
	}

	private static string? ReadString(JsonElement element, string propertyName) =>
		element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
			? property.GetString()
			: null;

	private static bool ReadBoolean(JsonElement element, string propertyName) =>
		element.TryGetProperty(propertyName, out var property) &&
		property.ValueKind is JsonValueKind.True;

	public static async Task<PersonalInfoResponse> CreateEmployeeWithPictureAsync(
		HttpClient client,
		string? firstNameSuffix = null)
	{
		var personalInfo = BuildPersonalInfoRequest(firstNameSuffix);
		var jsonData = JsonSerializer.Serialize(personalInfo, JsonOptions);

		using var content = new MultipartFormDataContent();
		content.Add(new StringContent(jsonData), "data");

		var imageBytes = BuildSyntheticJpeg();
		var imageContent = new ByteArrayContent(imageBytes);
		imageContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
		content.Add(imageContent, "profilePicture", "profile.jpg");

		var response = await client.PostAsync("/api/employees/personal-info", content);
		if (!response.IsSuccessStatusCode)
		{
			var payload = await response.Content.ReadAsStringAsync();
			throw new HttpRequestException(
				$"Employee create with picture failed with {(int) response.StatusCode} {response.StatusCode}: {payload}",
				null,
				response.StatusCode);
		}

		var employee = await response.Content.ReadFromJsonAsync<PersonalInfoResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create test employee with picture");
		await AssignDefaultAcademicPermissionAsync(client, employee);
		return employee;
	}

	public static async Task<Guid> CreateEmployeeAndGetIdAsync(
		HttpClient client,
		string? firstNameSuffix = null,
		DateTime? dateOfJoining = null)
	{
		var result = await CreateEmployeeAsync(client, firstNameSuffix, dateOfJoining: dateOfJoining);
		return result.Id;
	}

	public static async Task<DocumentCreateResponse> CreateDocumentConfigAsync(HttpClient client)
	{
		var suffix = Guid.NewGuid().ToString("N")[..6]
			.Aggregate("", (s, c) => s + (char.IsDigit(c) ? (char) ('a' + (c - '0')) : c));
		var request = new DocumentRequest
		{
			Title = $"Test Document {suffix}",
			DocumentSize = 5,
			DocumentTypes = new List<int> { 1, 2, 4 },
		};

		var response = await client.PostAsJsonAsync("/api/employees/documents", request, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<DocumentCreateResponse>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create document config");
	}

	public static PersonalInfoRequest BuildPersonalInfoRequest(string? firstNameSuffix = null)
	{
		return new PersonalInfoRequest
		{
			FirstName = TestDataHelper.UniqueName(firstNameSuffix ?? "Emp"),
			LastName = "TestDoe",
			MobileNo = TestDataHelper.UniquePhone(),
			Doj = DateTime.UtcNow.AddMonths(-6),
			IsTeaching = true,
			RoleId = DefaultRoleId,
			InitialWorkShiftAssignment = new InitialWorkShiftInput { WorkShiftId = DefaultShiftId, EffectiveFrom = SchoolToday },
			Email = TestDataHelper.UniqueEmail("emp"),
			PanNo = TestDataHelper.UniquePan(),
			AdharNo = TestDataHelper.UniqueAdhar(),
			Gender = 1,
			CasteType = 0,
			FamilyCaste = "General",
		};
	}

	public static PersonalInfoRequest BuildFullPersonalInfoRequest(string? firstNameSuffix = null)
	{
		return new PersonalInfoRequest
		{
			FirstName = TestDataHelper.UniqueName(firstNameSuffix ?? "Full"),
			MiddleName = "MiddleTest",
			LastName = "FullDoe",
			ShortName = "FD",
			Dob = new DateTime(1990, 5, 15, 0, 0, 0, DateTimeKind.Utc),
			Gender = 1,
			Religion = "Hindu",
			CasteType = 0,
			FamilyCaste = "Brahmin",
			MaritalStatus = 1,
			BloodGroup = 3,
			Email = TestDataHelper.UniqueEmail("full"),
			PanNo = TestDataHelper.UniquePan(),
			AdharNo = TestDataHelper.UniqueAdhar(),
			MobileNo = TestDataHelper.UniquePhone(),
			SecondaryMobileNo = TestDataHelper.UniquePhone(),
			Doj = DateTime.UtcNow.AddMonths(-12),
			IsTeaching = true,
			Department = "Science",
			RoleId = DefaultRoleId,
			InitialWorkShiftAssignment = new InitialWorkShiftInput { WorkShiftId = DefaultShiftId, EffectiveFrom = SchoolToday },
			Address1 = "123 Test Street",
			Address2 = "Block A",
			Address3 = "Near Park",
			Country = new CountryInfo { Name = "India", IsoCode = "IN" },
			State = new StateInfo { Name = "Maharashtra", IsoCode = "MH" },
			City = "Mumbai",
			PinCode = "400001",
		};
	}

	public static byte[] BuildSyntheticJpeg()
	{
		return
		[
			0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
			0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9
		];
	}

	private static async Task AssignDefaultAcademicPermissionAsync(
		HttpClient client, PersonalInfoResponse employee, ShikshaMitraApiTestFactory? factory = null)
	{
		var academicYearId = factory?.SeededAcademicYearId ?? DefaultAcademicYearId;
		var boardId = factory?.SeededBoardId ?? DefaultBoardId;
		var mediumId = factory?.SeededMediumId ?? DefaultMediumId;
		var stageId = factory?.SeededMediumStageId ?? DefaultMediumStageId;
		if (!employee.UserId.HasValue ||
			academicYearId == Guid.Empty ||
			boardId == Guid.Empty ||
			mediumId == Guid.Empty ||
			stageId == Guid.Empty)
		{
			return;
		}

		var response = await client.PostAsJsonAsync(
			"/api/app/user-scope/bulk-assign",
			new
			{
				userIds = new[] { employee.UserId.Value },
				academicYearId,
				scopes = new[]
				{
					new
					{
						educationBoardId = boardId,
						educationMediumId = mediumId,
						educationMediumStageId = stageId
					}
				},
				description = "HTTP API test default employee academic permission"
			},
			JsonOptions);

		if (!response.IsSuccessStatusCode)
		{
			var payload = await response.Content.ReadAsStringAsync();
			throw new HttpRequestException(
				$"Employee default academic permission failed with {(int) response.StatusCode} {response.StatusCode}: {payload}",
				null,
				response.StatusCode);
		}
	}
}
