using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_Licence_Number_Is_Reserved_For_Its_Employee_Across_Academic_Media()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var mediumId = Factory.SeededMediumId;
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		var first = await EmployeeTestHelper.CreateEmployeeAsync(Client, "FirstLicensedDriver");
		var second = await EmployeeTestHelper.CreateEmployeeAsync(Client, "SecondLicensedDriver");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, first.Id);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, second.Id);
		var suffix = Guid.NewGuid().ToString("N")[..10];
		var licence = $"DL-{suffix}";
		await CreateTransportStaffAsync(mediumId, first.Id, TransportStaffRole.Driver, licence);

		var duplicate = new CreateUpdateTransportStaffDto
		{
			EmployeeId = second.Id,
			Role = TransportStaffRole.Driver,
			LicenceNo = $" dl {suffix.ToUpperInvariant()} ",
			LicenseExpiryDate = DateTime.UtcNow.Date.AddYears(2)
		};
		using var rejected = await Client.PostAsJsonAsync($"/api/transport/staff?academicMediumId={otherMediumId}", duplicate, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().ShouldBe("TR:Staff:050009");

		var secondStaff = (await CreateTransportStaffAsync(otherMediumId, second.Id, TransportStaffRole.Driver)).Data!;
		using var rejectedEdit = await Client.PutAsJsonAsync($"/api/transport/staff/{secondStaff.Id}?academicMediumId={otherMediumId}", duplicate, JsonOptions);
		rejectedEdit.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await rejectedEdit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().ShouldBe("TR:Staff:050009");

		var sameEmployee = new CreateUpdateTransportStaffDto
		{
			EmployeeId = first.Id,
			Role = TransportStaffRole.Driver,
			LicenceNo = licence,
			LicenseExpiryDate = DateTime.UtcNow.Date.AddYears(2)
		};
		using var sameYear = await Client.PostAsJsonAsync($"/api/transport/staff?academicMediumId={otherMediumId}", sameEmployee, JsonOptions);
		sameYear.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var otherYear = await CreateOtherTransportYearAsync();
		using var laterYear = await Client.PostAsJsonAsync($"/api/transport/staff?academicYearId={otherYear}", sameEmployee, JsonOptions);
		laterYear.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_Licence_Expiry_Rejects_New_Past_Dates_And_Preserves_An_Existing_Expired_Driver()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var mediumId = Factory.SeededMediumId;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "DriverLicenceExpiry");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var licence = $"DL-{Guid.NewGuid():N}";
		var past = DateTime.UtcNow.Date.AddYears(-1);
		var input = new CreateUpdateTransportStaffDto
		{
			EmployeeId = employee.Id,
			Role = TransportStaffRole.Driver,
			LicenseNo = licence,
			LicenceExpiryDate = past
		};
		using var rejected = await Client.PostAsJsonAsync($"/api/transport/staff?academicMediumId={mediumId}", input, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().ShouldBe("TR:Staff:050010");

		var staff = (await CreateTransportStaffAsync(mediumId, employee.Id, TransportStaffRole.Driver, licence)).Data!;
		var path = $"/api/transport/staff/{staff.Id}?academicMediumId={mediumId}";
		using var rejectedEdit = await Client.PutAsJsonAsync(path, input, JsonOptions);
		rejectedEdit.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await rejectedEdit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().ShouldBe("TR:Staff:050010");

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unitOfWork = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var repository = services.GetRequiredService<IRepository<TransportStaff, Guid>>();
			var existing = await repository.GetAsync(staff.Id);
			existing.UpdateDetails(employee.Id, TransportStaffRole.Driver, licence, past, null, null);
			await repository.UpdateAsync(existing);
			await unitOfWork.CompleteAsync();
		}

		input.Remarks = "Licence renewal pending";
		using var saved = await Client.PutAsJsonAsync(path, input, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK);

		var schoolToday = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")).Date;
		input.LicenceExpiryDate = DateTime.SpecifyKind(schoolToday, DateTimeKind.Utc);
		using var renewed = await Client.PutAsJsonAsync(path, input, JsonOptions);
		renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
	}
}
