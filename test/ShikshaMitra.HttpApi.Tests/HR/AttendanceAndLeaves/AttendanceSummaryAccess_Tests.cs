using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Threading;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceSummaryAccess_Tests(EarlyRegisterFactory factory)
	: AttendanceApiTestBase(factory), IClassFixture<EarlyRegisterFactory>
{
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly string Day = SeededAttendanceCalendar.WorkingDay.ToString("yyyy-MM-dd");
	private static readonly string Url = $"/api/hr/attendance/register/grouped?startDate={Day}&endDate={Day}&maxResultCount=5";

	[Fact]
	public async Task Cancelled_proof_stops_resolution_and_a_different_school_never_uses_it()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var read = AttendanceSummaryRead.Begin(services.GetRequiredService<IUnitOfWorkManager>());
		var actor = Guid.NewGuid();
		var user = Substitute.For<ICurrentUser>();
		user.Id.Returns(actor);
		user.TenantId.Returns(School);
		var cancellation = Substitute.For<ICancellationTokenProvider>();
		var token = new CancellationToken(canceled: true);
		cancellation.Token.Returns(token);
		var grants = Substitute.For<IUserScopeResolutionRepository>();
		grants.HasActiveTenantWideAssignmentAsync(actor, token).Returns(Task.FromCanceled<bool>(token));
		var resolver = Substitute.For<IUserScopeService>();
		var access = new Lazy<HrUserScopeAccessService>(() =>
			ActivatorUtilities.CreateInstance<HrUserScopeAccessService>(read.ServiceProvider, resolver));
		var reader = ActivatorUtilities.CreateInstance<AttendanceRegisterReader>(read.ServiceProvider, user, cancellation, grants, access);
		var input = new GetGroupedAttendanceRegisterInput { StartDate = Day, EndDate = Day, IncludeDays = false };
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ValidateScopeAsync(input));
		Assert.False(access.IsValueCreated);
		await resolver.DidNotReceiveWithAnyArgs().GetUserScopeAsync(default);

		user.TenantId.Returns(Guid.NewGuid());
		cancellation.Token.Returns(CancellationToken.None);
		var restricted = new UserScopeContext { UserId = actor, TenantId = School, MediumStageIds = [Factory.SeededMediumStageId] };
		resolver.GetUserScopeAsync(actor).Returns(restricted);
		Assert.Same(restricted, (await reader.ValidateScopeAsync(input)).Scope);
		await grants.ReceivedWithAnyArgs(1).HasActiveTenantWideAssignmentAsync(default);
	}

	[Fact]
	public async Task Year_roster_only_skips_the_scoped_query_for_school_wide_access()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var read = AttendanceSummaryRead.Begin(services.GetRequiredService<IUnitOfWorkManager>());
		var query = new Lazy<HrEmployeeScopeQueryService>(read.ServiceProvider.GetRequiredService<HrEmployeeScopeQueryService>);
		var reader = ActivatorUtilities.CreateInstance<AttendanceRegisterRowReader>(read.ServiceProvider, query);
		var day = SeededAttendanceCalendar.WorkingDay;
		var input = new GetGroupedAttendanceRegisterInput { AcademicYearId = Factory.SeededAcademicYearId, IncludeDays = false };
		var full = await reader.LoadBatchesAsync(input, day, day,
			new UserScopeContext { TenantId = School, HasWildcardAcademicYear = true }, aggregate: true);
		Assert.NotEmpty(full.EmployeeIds);
		Assert.False(query.IsValueCreated);

		var restricted = await reader.LoadBatchesAsync(input, day, day,
			new UserScopeContext { TenantId = School, MediumStageIds = [Guid.NewGuid()] }, aggregate: true);
		Assert.True(query.IsValueCreated);
		Assert.Empty(restricted.EmployeeIds);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task School_assignment_matches_full_resolution_and_rechecks_live_authority(bool viaRole)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var (user, role, grant) = await AddOperatorAsync(db, viaRole);
		using var client = CreateClientAs(user.Id);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, role.Name);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View);
		var summary = Url + "&includeDays=false";
		var connection = db.Database.GetDbConnection();
		GroupedAttendanceRegisterResponse actual;
		using (var hierarchy = new SelectCommandCapture("ReportingManagerId", connection: connection))
		using (var grants = new SelectCommandCapture("UserScopeAssignments", connection: connection))
		{
			actual = (await client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(summary, JsonOptions))!;
			Assert.NotEmpty(actual.Items);
			Assert.Empty(hierarchy.Commands);
			Assert.Single(grants.Commands);
		}

		// A grouped export uses identical filters outside the summary unit and must retain full scope.
		GroupedAttendanceRegisterResponse expansion;
		using (services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new(AbpClaimTypes.UserId, user.Id.ToString()), new(AbpClaimTypes.TenantId, School.ToString())], "Test"))))
		using (var hierarchy = new SelectCommandCapture("ReportingManagerId", connection: connection))
		{
			var timing = new Lazy<AttendanceRegisterTimingReader>(() => services.GetRequiredService<AttendanceRegisterTimingReader>());
			var reader = ActivatorUtilities.CreateInstance<AttendanceRegisterReader>(services, timing);
			var control = await reader.GetGroupedAsync(
				new GetGroupedAttendanceRegisterInput { StartDate = Day, EndDate = Day, IncludeDays = false, MaxResultCount = 5 });
			Assert.NotEmpty(hierarchy.Commands);
			Assert.Equal(JsonSerializer.Serialize(control, JsonOptions), JsonSerializer.Serialize(actual, JsonOptions));
			Assert.False(timing.IsValueCreated);
			expansion = await reader.GetGroupedAsync(new GetGroupedAttendanceRegisterInput
				{ StartDate = Day, EndDate = Day, IncludeDays = true, EmployeeId = control.Items[0].EmployeeId, MaxResultCount = 5 });
			Assert.True(timing.IsValueCreated);
			Assert.Single(Assert.Single(expansion.Items).Days);
		}

		var employeeUrl = $"{Url}&includeDays=true&employeeId={actual.Items[0].EmployeeId}";
		var models = new ConcurrentQueue<IModel>();
		using (var reads = new SelectCommandCapture("AppEmployeeAttendances", connection: connection) { OnModel = models.Enqueue })
		using (var hierarchy = new SelectCommandCapture("ReportingManagerId", connection: connection))
		using (var grants = new SelectCommandCapture("UserScopeAssignments", connection: connection))
		{
			var detail = await client.GetFromJsonAsync<GroupedAttendanceRegisterResponse>(employeeUrl, JsonOptions);
			Assert.Equal(JsonSerializer.Serialize(expansion, JsonOptions), JsonSerializer.Serialize(detail, JsonOptions));
			Assert.Empty(hierarchy.Commands);
			Assert.Single(grants.Commands);
			Assert.NotEmpty(models);
			Assert.All(models, model => Assert.Null(model.FindEntityType(typeof(HrReportRun))));
		}

		using (var hierarchy = new SelectCommandCapture("ReportingManagerId", connection: connection))
		{
			using var detail = await client.GetAsync(Url + "&includeDays=true");
			detail.EnsureSuccessStatusCode();
			Assert.NotEmpty(hierarchy.Commands);
		}
		using var blocked = CreateClientAs(user.Id);
		blocked.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "no-view");
		using var forbidden = await blocked.GetAsync(summary);
		Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
		using var forbiddenDetail = await blocked.GetAsync(employeeUrl);
		Assert.Equal(HttpStatusCode.Forbidden, forbiddenDetail.StatusCode);

		// Keep the original role claim while removing the database membership or deactivating the direct grant.
		if (viaRole) user.Roles.Clear();
		else grant.Deactivate();
		db.Add(new UserScopeAssignment(Guid.NewGuid(), School, user.Id, educationMediumStageId: Factory.SeededMediumStageId));
		await db.SaveChangesAsync();
		using var fallback = new SelectCommandCapture("ReportingManagerId", connection: connection);
		using var denied = await client.GetAsync($"{summary}&educationMediumStageIds[0]={Guid.NewGuid()}");
		Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
		Assert.Contains(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, await denied.Content.ReadAsStringAsync());
		Assert.NotEmpty(fallback.Commands);
		fallback.Commands.Clear();
		using var deniedDetail = await client.GetAsync($"{employeeUrl}&educationMediumStageIds[0]={Guid.NewGuid()}");
		Assert.Equal(HttpStatusCode.Forbidden, deniedDetail.StatusCode);
		Assert.Contains(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, await deniedDetail.Content.ReadAsStringAsync());
		Assert.NotEmpty(fallback.Commands);
	}

	[Fact]
	public async Task Membership_from_another_school_cannot_grant_the_summary()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var (user, role, _) = await AddOperatorAsync(db, viaRole: true);
		db.Entry(user.Roles.Single()).Property(x => x.TenantId).CurrentValue = Guid.NewGuid();
		await db.SaveChangesAsync();
		Assert.False(await services.GetRequiredService<IUserScopeResolutionRepository>().HasActiveTenantWideAssignmentAsync(user.Id));
		using var client = CreateClientAs(user.Id);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, role.Name);
		using var denied = await client.GetAsync(Url + "&includeDays=false");
		Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
		Assert.Contains(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, await denied.Content.ReadAsStringAsync());
	}

	private static async Task<(IdentityUser, IdentityRole, UserScopeAssignment)> AddOperatorAsync(
		ShikshaMitraDbContext db, bool viaRole)
	{
		var name = $"summary-{Guid.NewGuid():N}";
		var role = new IdentityRole(Guid.NewGuid(), name, School);
		var user = new IdentityUser(Guid.NewGuid(), name, name + "@example.invalid", School);
		user.AddRole(role.Id);
		var assignment = viaRole
			? new UserScopeAssignment(Guid.NewGuid(), School, roleName: role.Name)
			: new UserScopeAssignment(Guid.NewGuid(), School, user.Id);
		db.AddRange(user, role, assignment);
		await db.SaveChangesAsync();
		return (user, role, assignment);
	}
}
