using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class NotificationInfoApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string BaseUrl = "/api/attendance/notifications";
	private const string View = ShikshaMitraSubmodulePermissions.HR.Notification.View;
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	[Fact]
	public async Task Filter_delivery_outcomes_before_counting_and_paging_within_the_school()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);
		var oldest = new DateTimeOffset(2026, 1, 6, 7, 0, 0, TimeSpan.Zero);
		await SeedAsync(School, time: oldest.AddMinutes(-1));
		await SeedAsync(Guid.NewGuid(), time: oldest, failed: true);
		var first = await SeedAsync(School, time: oldest, failed: true);
		var next = await SeedAsync(School, time: oldest.AddMinutes(1), failed: true);
		const string request = BaseUrl + "?deliveryStatus=FAILED&Sorting=NotificationTime%20asc&MaxResultCount=1";
		foreach (var (offset, expected) in new[] { (0, first), (1, next) })
		{
			var page = await GetAndReadAsync<PagedResultDto<NotificationInfoDto>>($"{request}&SkipCount={offset}");
			page.TotalCount.ShouldBe(2);
			page.Items.Single().Id.ShouldBe(expected.Id);
			page.Items.Single().DeliveryStatus.ShouldBe("FAILED");
		}
		using var invalid = await Client.GetAsync($"{BaseUrl}?deliveryStatus=INVALID");
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task School_Wide_Viewer_Can_Read_Only_Current_Tenant_History()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var instant = new DateTimeOffset(2099, 1, 1, 1, 0, 0, TimeSpan.Zero);
		var own = await SeedAsync(School, time: instant);
		var tied = await SeedAsync(School, time: instant.ToOffset(TimeSpan.FromHours(5.5)));
		var other = await SeedAsync(Guid.NewGuid());
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);

		using var list = await Client.GetAsync($"{BaseUrl}?SkipCount=0&MaxResultCount=100&Sorting=NotificationTime%20desc,%20Id%20desc");
		list.StatusCode.ShouldBe(HttpStatusCode.OK);
		var page = await list.Content.ReadFromJsonAsync<PagedResultDto<NotificationInfoDto>>(JsonOptions);
		page.ShouldNotBeNull();
		page.Items.Select(row => row.Id).ShouldContain(own.Id);
		page.Items.Select(row => row.Id).ShouldNotContain(other.Id);
		page.Items.Take(2).Select(row => row.Id).ShouldBe(new[] { own.Id, tied.Id }.OrderDescending());

		var row = await GetAndReadAsync<NotificationInfoDto>($"{BaseUrl}/{own.Id}");
		row.ReceiverName.ShouldBe(own.ReceiverName);
		using var foreign = await Client.GetAsync($"{BaseUrl}/{other.Id}");
		foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Invalid_history_sort_returns_a_validation_error()
	{
		using var emptySchool = await Factory.CreateOtherSchoolAdminAsync();
		emptySchool.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);
		using var list = await emptySchool.GetAsync($"{BaseUrl}?Sorting=SentAt%20desc");
		list.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData("deliveryStatus")]
	[InlineData("attendanceDate")]
	public async Task Email_history_sort_fields_are_supported(string field)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var list = await Client.GetAsync($"{BaseUrl}?Sorting={field}%20desc");
		list.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task School_Wide_Scope_With_Add_Alone_Does_Not_Grant_View()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Notification.Add);
		await AssertDeniedAsync(Client);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task View_Requires_School_Wide_Scope(bool yearOnly)
	{
		var userId = Guid.NewGuid();
		using var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);
		await AssertDeniedAsync(client, userId, yearOnly);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Host_Cannot_Read_School_History()
	{
		Client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);
		await AssertDeniedAsync(Client);
	}

	private async Task AssertDeniedAsync(HttpClient client, Guid? userId = null, bool yearOnly = false)
	{
		var existing = await SeedAsync(School, userId, yearOnly);
		using var list = await client.GetAsync(BaseUrl);
		using var detail = await client.GetAsync($"{BaseUrl}/{existing.Id}");
		(list.StatusCode, detail.StatusCode).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
	}

	private async Task<NotificationInfo> SeedAsync(Guid tenantId, Guid? userId = null, bool yearOnly = false,
		DateTimeOffset? time = null, bool failed = false)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		if (userId is Guid id)
		{
			db.Add(new IdentityUser(id, $"viewer-{id:N}", $"{id:N}@example.test", tenantId));
			if (yearOnly)
				db.Add(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: id,
					academicYearId: Factory.SeededAcademicYearId));
		}
		var row = new NotificationInfo
		{
			ReceiverName = $"Synthetic staff {Guid.NewGuid():N}",
			ReceiverRole = "Staff",
			NotificationTime = time ?? DateTimeOffset.UtcNow
		};
		if (failed)
		{
			var instant = row.NotificationTime.UtcDateTime;
			row = NotificationInfo.Queue(tenantId, Guid.NewGuid(), Guid.NewGuid(), DateOnly.FromDateTime(instant),
				EmployeeAttendanceStatusType.Present, row.ReceiverName, instant);
			row.TryClaim(instant, true).ShouldBeTrue();
			row.RecordOutcome(1, instant, false, false);
		}
		db.Add(row).Property(item => item.TenantId).CurrentValue = tenantId;
		await unit.CompleteAsync();
		return row;
	}
}
