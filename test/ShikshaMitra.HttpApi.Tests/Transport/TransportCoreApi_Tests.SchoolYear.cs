using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_day_accepts_year_only_and_preserves_legacy_scope_validation()
	{
		var yearId = Factory.SeededAcademicYearId;
		var mediumId = Factory.SeededMediumId;
		const string path = "/api/transport/attendance";
		var yearOnly = await GetAndReadAsync<Result<TransportAttendanceDayDto>>($"{path}?academicYearId={yearId}");
		yearOnly.Data.ShouldNotBeNull();

		var legacy = await GetAndReadAsync<Result<TransportAttendanceDayDto>>(
			$"{path}?academicYearId={yearId}&academicMediumId={mediumId}&date={yearOnly.Data.Date:yyyy-MM-dd}");
		legacy.Data.ShouldNotBeNull();
		legacy.Data.Date.ShouldBe(yearOnly.Data.Date);
		legacy.Data.Trips.Select(trip => trip.ScheduledTripId).ShouldBe(yearOnly.Data.Trips.Select(trip => trip.ScheduledTripId));

		using var missingYear = await Client.GetAsync($"{path}?academicMediumId={mediumId}");
		missingYear.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var mismatchedScope = await Client.GetAsync($"{path}?academicYearId={Guid.NewGuid()}&academicMediumId={mediumId}");
		mismatchedScope.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task School_year_transport_shares_capacity_and_roster_across_boards_without_overwriting_student_medium()
	{
		var yearId = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var prefix = $"Ride{Guid.NewGuid():N}"[..16];
		var routeId = Guid.NewGuid();
		var stopId = Guid.NewGuid();
		var tripId = Guid.NewGuid();
		var studentIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
		Guid secondMediumId;
		DateOnly serviceDate;

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
			serviceDate = DateOnly.FromDateTime(year.StartDate);
			var boards = services.GetRequiredService<IRepository<EducationBoard, Guid>>();
			var firstBoard = await boards.GetAsync(Factory.SeededBoardId);
			var secondBoard = await (await boards.GetQueryableAsync()).FirstOrDefaultAsync(board =>
				board.AcademicYearId == yearId && board.Id != firstBoard.Id);
			if (secondBoard == null)
			{
				var otherType = firstBoard.Type == EducationBoardType.CBSE ? EducationBoardType.GSEB : EducationBoardType.CBSE;
				secondBoard = await services.GetRequiredService<EducationBoardManager>().CreateAsync(yearId, otherType,
					year.StartDate, year.EndDate);
				await boards.InsertAsync(secondBoard, autoSave: true);
			}
			var secondMedium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(secondBoard.Id, $"School year {prefix}");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(secondMedium, autoSave: true);
			var secondStage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(secondMedium.Id, "Primary");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(secondStage, autoSave: true);
			secondMediumId = secondMedium.Id;

			var students = services.GetRequiredService<IRepository<Student, Guid>>();
			for (var i = 0; i < studentIds.Length; i++)
			{
				var other = i == 1;
				await students.InsertAsync(new Student(studentIds[i], tenantId, prefix, null, $"Rider {i}", yearId,
					other ? secondBoard.Id : firstBoard.Id, other ? secondMediumId : Factory.SeededMediumId,
					other ? secondStage.Id : Factory.SeededMediumStageId, status: StudentLifeCycleStatusEnum.Admission));
			}

			var route = new TransportRoute(routeId, tenantId, Factory.SeededMediumId, prefix, $"YR{Guid.NewGuid():N}"[..10],
				"Pickup", 5m, null, null, "Neighborhood", "School", null, null, null, null);
			route.SetAcademicYear(yearId);
			var stop = new TransportStop(stopId, tenantId, secondMediumId, prefix, "Gate", null, null, 3m, null, null, null, null);
			stop.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route);
			await services.GetRequiredService<IRepository<TransportStop, Guid>>().InsertAsync(stop);
			await services.GetRequiredService<IRepository<TransportRouteStop, Guid>>().InsertAsync(new TransportRouteStop(
				Guid.NewGuid(), tenantId, routeId, stopId, 1, null, null, null));
			var trip = new TransportScheduledTrip(tripId, tenantId, Factory.SeededMediumId, routeId, "Pickup", "Pickup",
				[0, 1, 2, 3, 4, 5, 6], new TimeOnly(7, 0), new TimeOnly(8, 0), 2, null, null, null, false);
			trip.SetAcademicYear(yearId);
			trip.Publish(DateTime.UtcNow);
			await services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>().InsertAsync(trip);
			await services.GetRequiredService<IRepository<TransportScheduledTripStop, Guid>>().InsertAsync(
				new TransportScheduledTripStop(Guid.NewGuid(), tenantId, tripId, stopId, 1, null, null));
			await uow.CompleteAsync();
		}

		var query = $"?academicYearId={yearId}";
		var dashboardBefore = await GetAndReadAsync<Result<TransportDashboardOverviewDto>>(
			$"/api/transport/dashboard/overview{query}");
		var candidates = await GetAndReadAsync<Result<PagedResultDto<TransportMemberCandidateDto>>>(
			$"/api/transport/member-candidates{query}&memberType=0&search={prefix}&pageSize=10");
		candidates.Data!.Items.Select(candidate => candidate.SourceId).ShouldContain(studentIds[0]);
		candidates.Data.Items.Select(candidate => candidate.SourceId).ShouldContain(studentIds[1]);
		var approvalIds = new List<Guid>();
		for (var i = 0; i < studentIds.Length; i++)
		{
			var application = await PostAndReadAsync<Result<TransportApplicationDto>>($"/api/transport/applications{query}",
				new CreateUpdateTransportApplicationDto
				{
					MemberType = TransportMemberType.Student,
					StudentId = studentIds[i],
					PreferredRouteId = routeId,
					RequestedPickupStopId = stopId,
					PickupType = "Pickup",
					RequestedStartDate = serviceDate
				});
			using var approved = await Client.PutAsJsonAsync($"/api/transport/applications/{application.Data!.Id}/status{query}",
				new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Approved }, JsonOptions);
			if (i == 2)
			{
				approved.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
				(await approved.Content.ReadAsStringAsync()).ShouldContain(TransportErrorCodes.ApplicationCapacityExceeded);
				continue;
			}
			approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
			var result = (await approved.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions))!.Data!;
			result.AssignedRouteId.ShouldBe(routeId);
			result.AcademicYearId.ShouldBe(yearId);
			result.AcademicMediumId.ShouldBe(i == 1 ? secondMediumId : Factory.SeededMediumId);
			approvalIds.Add(result.MemberId!.Value);
		}

		var routes = await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(
			$"/api/transport/applications/route-options{query}&pickupType=Pickup&pickupStopId={stopId}");
		var option = routes.Data!.Single(row => row.RouteId == routeId);
		option.Capacity.ShouldBe(2);
		option.OccupiedSeats.ShouldBe(2);
		option.RemainingSeats.ShouldBe(0);

		var assignments = await GetAndReadAsync<Result<PagedResultDto<TransportMemberRouteAssignmentDto>>>(
			$"/api/transport/members/{approvalIds[1]}/assignments{query}");
		var assignment = assignments.Data!.Items.Single();
		assignment.AcademicYearId.ShouldBe(yearId);
		assignment.AcademicMediumId.ShouldBe(secondMediumId);

		var studentAllocation = await PostAndReadAsync<Result<TransportReportPreviewDto>>("/api/transport/report-workspace/preview",
			new TransportReportRequestDto { ReportType = "StudentAllocation", AcademicYearId = yearId, RouteId = routeId, AsOf = serviceDate });
		studentAllocation.Data!.TotalCount.ShouldBe(2);
		var reportStudentNames = studentAllocation.Data.Rows.Select(row =>
			string.Join(' ', row["student"]!.Split(' ', StringSplitOptions.RemoveEmptyEntries))).ToArray();
		reportStudentNames.ShouldContain($"{prefix} Rider 0");
		reportStudentNames.ShouldContain($"{prefix} Rider 1");
		var routeCapacity = await PostAndReadAsync<Result<TransportReportPreviewDto>>("/api/transport/report-workspace/preview",
			new TransportReportRequestDto { ReportType = "RouteCapacity", AcademicYearId = yearId, RouteId = routeId, AsOf = serviceDate });
		var reportRow = routeCapacity.Data!.Rows.Single();
		reportRow["capacity"].ShouldBe("2");
		reportRow["occupiedseats"].ShouldBe("2");
		reportRow["availableseats"].ShouldBe("0");
		var dashboardAfter = await GetAndReadAsync<Result<TransportDashboardOverviewDto>>($"/api/transport/dashboard/overview{query}");
		dashboardAfter.Data!.Totals.StudentMembers.ShouldBe(dashboardBefore.Data!.Totals.StudentMembers + 2);
		dashboardAfter.Data.Totals.Members.ShouldBe(dashboardBefore.Data.Totals.Members + 2);
		var sharedRoute = dashboardAfter.Data.RouteCapacity.Single(row => row.RouteId == routeId);
		sharedRoute.Capacity.ShouldBe(2);
		sharedRoute.OccupiedSeats.ShouldBe(2);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var planner = services.GetRequiredService<TransportAttendancePlanningReader>();
			var roster = await planner.BuildRosterAsync(await planner.GetPlanAsync(yearId, serviceDate, tripId), serviceDate);
			roster.Riders.Select(rider => rider.MemberId).Order().ShouldBe(approvalIds.Order());
			await uow.CompleteAsync();
		}
	}
}
