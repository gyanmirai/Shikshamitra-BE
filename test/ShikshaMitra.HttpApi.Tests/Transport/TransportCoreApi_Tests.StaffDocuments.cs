using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Documents;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Transport_Staff_Documents_Use_Hr_Storage_With_Scoped_Upload_And_Metadata()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var mediumId = Factory.SeededMediumId;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "TransportDocuments");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var before = await FindDrivingLicenceDefinitionAsync();
		var search = Uri.EscapeDataString(employee.FirstName);
		var optionsPath = $"/api/transport/staff/employees?academicMediumId={mediumId}&role=0&search={search}&pageNumber=1&pageSize=1";
		var conductorOptionsPath = $"/api/transport/staff/employees?academicMediumId={mediumId}&role=1&search={search}&pageNumber=1&pageSize=1";
		var unrelatedRole = await GetAndReadAsync<Result<PagedResultDto<TransportOptionDto>>>(optionsPath);
		unrelatedRole.Data!.TotalCount.ShouldBe(0);

		await SetHrRoleForTransportLookupAsync(employee.Id, "Bus Conductor");
		var conductors = await GetAndReadAsync<Result<PagedResultDto<TransportOptionDto>>>(conductorOptionsPath);
		conductors.Data!.Items.Single().Id.ShouldBe(employee.Id);
		var wrongRole = await GetAndReadAsync<Result<PagedResultDto<TransportOptionDto>>>(optionsPath);
		wrongRole.Data!.TotalCount.ShouldBe(0);

		await SetHrRoleForTransportLookupAsync(employee.Id, "Driver");
		var candidates = await GetAndReadAsync<Result<PagedResultDto<TransportOptionDto>>>(optionsPath);
		candidates.Data!.Items.Single().Id.ShouldBe(employee.Id);
		var driversExcluded = await GetAndReadAsync<Result<PagedResultDto<TransportOptionDto>>>(conductorOptionsPath);
		driversExcluded.Data!.TotalCount.ShouldBe(0);

		var staff = (await CreateTransportStaffAsync(mediumId, employee.Id, TransportStaffRole.Driver)).Data!;
		var duplicatesExcluded = await GetAndReadAsync<Result<PagedResultDto<TransportOptionDto>>>(optionsPath);
		duplicatesExcluded.Data!.TotalCount.ShouldBe(0);
		var draft = (await GetAndReadAsync<Result<TransportStaffDocumentChecklistDto>>(
			$"/api/transport/staff/employee-documents?academicMediumId={mediumId}&staffId={staff.Id}")).Data!;
		draft.Documents.Single().Status.ShouldBe("Missing");
		var drivingLicenceId = draft.Documents.Single().DocumentTypeId;
		draft.Documents.Single().IsRequired.ShouldBeTrue();
		((await FindDrivingLicenceDefinitionAsync())?.Id).ShouldBe(before?.Id);
		draft.LicenceStatus.ShouldBe("Current");

		var listPath = $"/api/transport/staff?academicMediumId={mediumId}&search={search}&licenceStatus=Current&pageNumber=1&pageSize=1";
		var pending = await GetAndReadAsync<Result<PagedResultDto<TransportStaffDto>>>($"{listPath}&documentStatus=Pending");
		pending.Data!.Items.Single().Id.ShouldBe(staff.Id);

		var path = $"/api/transport/staff/employee-documents?academicMediumId={mediumId}&staffId={staff.Id}";
		const string menu = ShikshaMitraSubModulePermissions.TransportStaffManagement;
		const string upload = ShikshaMitraSubmodulePermissions.Transport.TransportStaffManagement.UploadDocuments;
		using var reader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, menu);
		var metadata = (await reader.GetFromJsonAsync<Result<TransportStaffDocumentChecklistDto>>(path, JsonOptions))!.Data!;
		metadata.CanUpload.ShouldBeFalse();
		metadata.CanPreview.ShouldBeFalse();
		using var deniedFile = BuildTransportStaffUpload(drivingLicenceId);
		using var denied = await reader.PostAsync(path, deniedFile);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var writer = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		writer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{menu},{upload}");
		using var wrongDocument = BuildTransportStaffUpload(Guid.NewGuid());
		using var invalid = await writer.PostAsync(path, wrongDocument);
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var allowedFile = BuildTransportStaffUpload(drivingLicenceId);
		using var saved = await writer.PostAsync(path, allowedFile);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK);
		var uploaded = (await saved.Content.ReadFromJsonAsync<Result<TransportStaffDocumentChecklistDto>>(JsonOptions))!.Data!;
		uploaded.CanUpload.ShouldBeTrue();
		uploaded.Documents.Single().Status.ShouldBe("OnFile");
		uploaded.Documents.Single().FileName.ShouldBeNull();
		uploaded.Documents.Single().DocumentId.ShouldBeNull();
		var hrDefinition = await FindDrivingLicenceDefinitionAsync();
		hrDefinition!.Id.ShouldBe(drivingLicenceId);
		if (before is null)
			hrDefinition.IsRequired.ShouldBeFalse();

		using var duplicateFile = BuildTransportStaffUpload(drivingLicenceId);
		using var duplicate = await writer.PostAsync(path, duplicateFile);
		duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var documents = await GetAndReadAsync<EmployeeDocumentListResponse>($"/api/employees/{employee.Id}/documents");
		documents.Items.Count(item => item.FileName == "transport-licence.pdf").ShouldBe(1);

		using var protectedPreview = await writer.GetAsync(
			$"/api/transport/staff/employee-documents/{drivingLicenceId}/file?academicMediumId={mediumId}&staffId={staff.Id}");
		protectedPreview.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var allowedPreview = await Client.GetAsync(
			$"/api/transport/staff/employee-documents/{drivingLicenceId}/file?academicMediumId={mediumId}&staffId={staff.Id}");
		allowedPreview.StatusCode.ShouldBe(HttpStatusCode.OK);

		var ready = await GetAndReadAsync<Result<PagedResultDto<TransportStaffDto>>>($"{listPath}&documentStatus=OnFile");
		ready.Data!.Items.Single().Id.ShouldBe(staff.Id);
		var otherMediumId = await GetOtherMediumIdAsync(mediumId);
		using var otherMedium = await writer.GetAsync(
			$"/api/transport/staff/employee-documents?academicMediumId={otherMediumId}&staffId={staff.Id}");
		otherMedium.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	private async Task SetHrRoleForTransportLookupAsync(Guid employeeId, string roleName)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unitOfWork = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var roles = services.GetRequiredService<IIdentityRoleRepository>();
		var role = await roles.FindByNormalizedNameAsync(roleName.ToUpperInvariant())
			?? await roles.InsertAsync(new IdentityRole(Guid.NewGuid(), roleName, tenantId), autoSave: true);
		var employee = await services.GetRequiredService<IEmployeeRepository>().GetAsync(employeeId);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		db.Entry(employee).Property(item => item.RoleId).CurrentValue = role.Id;
		await unitOfWork.CompleteAsync();
	}

	private async Task<DocumentSetting?> FindDrivingLicenceDefinitionAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unitOfWork = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var settings = services.GetRequiredService<IDocumentSettingRepository>();
		var definition = await settings.FindAsync(item => item.DocumentName == "Driving Licence");
		await unitOfWork.CompleteAsync();
		return definition;
	}

	private static MultipartFormDataContent BuildTransportStaffUpload(Guid documentTypeId)
	{
		var form = new MultipartFormDataContent();
		var file = new ByteArrayContent(MinimalPdfBytes);
		file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
		form.Add(file, "file", "transport-licence.pdf");
		form.Add(new StringContent(documentTypeId.ToString("D")), "documentTypeId");
		return form;
	}
}
