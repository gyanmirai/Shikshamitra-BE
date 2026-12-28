using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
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
	public async Task Student_discontinuation_requires_permissions_preview_and_preserves_scheduled_service()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var studentId = Guid.NewGuid();
		var memberId = Guid.NewGuid();
		var assignmentId = Guid.NewGuid();
		Guid yearId;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync(UniqueName("Discontinuation year"),
				DateTime.UtcNow.Date.AddDays(-60), DateTime.UtcNow.Date.AddDays(60));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			yearId = year.Id;
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(yearId, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Discontinuation stage");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var student = new Student(studentId, tenantId, "Discontinuation", null, "Fixture", yearId, board.Id, medium.Id, stage.Id,
				status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var eligibility = new StudentRecordLegacyOverride(Guid.NewGuid(), tenantId, studentId, Guid.Parse(TestAuthHandler.TestUserId),
				"Verified historical enrollment in the discontinuation fixture", null);
			eligibility.Decide(Guid.NewGuid(), true, "Reviewed fixture", DateTime.UtcNow);
			await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(eligibility);
			var stop = new TransportStop(Guid.NewGuid(), tenantId, medium.Id, "Fixture Stop", "Fixture stop", null, null, 2, null, null, null, null);
			stop.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportStop, Guid>>().InsertAsync(stop);
			var route = new TransportRoute(Guid.NewGuid(), tenantId, medium.Id, "Discontinue fixture", "DC-FIXTURE", "Pickup", 3,
				null, null, "Fixture stop", "School", null, null, null, null);
			route.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route);
			var start = DateTime.UtcNow.Date.AddDays(-5);
			var member = new TransportMember(memberId, tenantId, medium.Id, TransportMemberType.Student, studentId, null,
				"Discontinuation fixture", null, null, null, null, null, null, null);
			member.SetAcademicYear(yearId);
			member.Activate(route.Id, stop.Id, start, null);
			await services.GetRequiredService<IRepository<TransportMember, Guid>>().InsertAsync(member);
			var source = new TransportMemberRouteAssignment(assignmentId, tenantId, medium.Id, memberId, route.Id, stop.Id, null, start, null, null);
			source.SetAcademicYear(yearId);
			source.RecordServiceStops(stop.Id, null, null);
			await services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(source);
			await unit.CompleteAsync();
		}
		var profileUrl = $"/api/transport/student-profile/{studentId}?academicYearId={yearId}";
		var actionUrl = $"/api/transport/student-profile/{studentId}/discontinue";
		var profile = (await Client.GetFromJsonAsync<Result<TransportStudentProfileDto>>(profileUrl, JsonOptions))!.Data!;
		var lastDay = profile.AsOfDate.AddDays(5);
		var command = new TransportDiscontinuationInput(yearId, assignmentId, lastDay, "Student no longer requires the bus", Guid.NewGuid());
		using var denied = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",", new[]
		{
			ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View, ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View,
			ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add, ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View
		}));
		using (var forbids = await denied.PostAsJsonAsync(actionUrl + "/preview", command, JsonOptions)) forbids.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var forbids = await denied.PostAsJsonAsync(actionUrl, command, JsonOptions)) forbids.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var badDate = await Client.PostAsJsonAsync(actionUrl + "/preview", command with { LastServiceDate = profile.AsOfDate.AddDays(-1) }, JsonOptions))
			badDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var previewResponse = await Client.PostAsJsonAsync(actionUrl + "/preview", command, JsonOptions);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var preview = (await previewResponse.Content.ReadFromJsonAsync<Result<TransportDiscontinuationResult>>(JsonOptions))!.Data!;
		preview.CanConfirm.ShouldBeTrue();
		preview.FinanceStatus.ShouldBe("NoFee");
		preview.PreviewToken.ShouldNotBeNullOrWhiteSpace();
		command = command with { PreviewToken = preview.PreviewToken };
		using (var stale = await Client.PostAsJsonAsync(actionUrl, command with { Reason = "Changed after preview" }, JsonOptions))
			stale.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var confirmation = await Client.PostAsJsonAsync(actionUrl, command, JsonOptions);
		confirmation.StatusCode.ShouldBe(HttpStatusCode.OK);
		var result = (await confirmation.Content.ReadFromJsonAsync<Result<TransportDiscontinuationResult>>(JsonOptions))!.Data!;
		result.EffectiveEndDate.ShouldBe(lastDay.AddDays(1));
		result.PreviewToken.ShouldBeNull();
		using var replay = await Client.PostAsJsonAsync(actionUrl, command, JsonOptions);
		replay.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await replay.Content.ReadFromJsonAsync<Result<TransportDiscontinuationResult>>(JsonOptions))!.Data.ShouldBe(result);
		var scheduled = (await Client.GetFromJsonAsync<Result<TransportStudentProfileDto>>(profileUrl, JsonOptions))!.Data!;
		scheduled.Assignment!.Status.ShouldBe("Active");
		scheduled.Assignment.EffectiveTo.ShouldBe(lastDay.AddDays(1));
		scheduled.Assignment.Discontinuation!.LastServiceDate.ShouldBe(lastDay);
		using (var legacy = await Client.PutAsJsonAsync($"/api/transport/members/{memberId}/status?academicYearId={yearId}",
			new ChangeTransportMemberStatusDto { Status = TransportMemberStatus.Inactive }, JsonOptions)) legacy.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using (var overlapping = await Client.PostAsJsonAsync($"/api/transport/applications?academicYearId={yearId}",
			new CreateUpdateTransportApplicationDto { StudentId = studentId, MemberType = TransportMemberType.Student,
				ApplicationType = TransportApplicationType.StopChange, MemberId = memberId, PickupType = "Pickup" }, JsonOptions))
			overlapping.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			(await services.GetRequiredService<IRepository<TransportMember, Guid>>().GetAsync(memberId)).Status.ShouldBe(TransportMemberStatus.Active);
			(await services.GetRequiredService<IRepository<FinanceAuditEvent, Guid>>().GetListAsync(row => row.Id == command.RequestId)).ShouldHaveSingleItem();
			await unit.CompleteAsync();
		}
	}
}
