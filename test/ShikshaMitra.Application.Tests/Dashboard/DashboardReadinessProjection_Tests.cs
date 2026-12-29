using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Dashboard;
using ShikshaMitra.Students.Records;
using Shouldly;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.Application.Tests.Dashboard;

public class DashboardReadinessProjection_Tests
{
	[Fact]
	public async Task Leaving_leadership_stops_before_the_next_provider_and_skips_other_templates()
	{
		using var cancellation = new CancellationTokenSource();
		var resolved = new List<string>();
		var first = Substitute.For<IDashboardSummarySliceProvider>();
		first.ApplyAsync(Arg.Any<DashboardSummarySliceContext>()).Returns(_ =>
		{
			cancellation.Cancel();
			return Task.CompletedTask;
		});
		IDashboardSummarySliceProvider Resolve(string name)
		{
			resolved.Add(name);
			return first;
		}
		var pipeline = DashboardSummarySlicePipeline.CreateForTesting([
			new("teacher", 10, "kpis", "Unavailable.", () => Resolve("teacher"), "teacher"),
			new("staff", 20, "kpis", "Unavailable.", () => Resolve("staff"), "leadership", "financeHr"),
			new("calendar", 30, "calendar", "Unavailable.", () => Resolve("calendar"))
		]);
		var permissions = Substitute.For<IPermissionChecker>();
		var focus = new DashboardFocusReader(permissions, null!, null!, null!, NullLogger<DashboardFocusReader>.Instance);
		var reader = new DashboardSummaryReader(pipeline, permissions,
			NullLogger<DashboardSummaryReader>.Instance, focus, null!, Substitute.For<ICurrentUser>());

		await Should.ThrowAsync<OperationCanceledException>(() =>
			reader.GetSummaryAsync(new() { DashboardTemplate = "leadership" }, new DateTime(2026, 12, 1), cancellation.Token));

		resolved.ShouldHaveSingleItem().ShouldBe("staff");
	}

	[Fact]
	public async Task Leadership_widgets_check_distinct_permissions_once_and_observe_new_grants_on_the_next_read()
	{
		const string studentView = ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View;
		const string examView = ShikshaMitraSubmodulePermissions.Academics.Examination_ScheduleExam.View;
		const string feeView = ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View;
		var granted = new HashSet<string>(StringComparer.Ordinal) { studentView, examView };
		var batches = new List<string[]>();
		var permissions = Substitute.For<IPermissionChecker>();
		permissions.IsGrantedAsync(Arg.Any<string>()).Returns(call => granted.Contains(call.Arg<string>()));
		permissions.IsGrantedAsync(Arg.Any<string[]>()).Returns(call =>
		{
			var names = call.Arg<string[]>();
			batches.Add(names);
			var result = new MultiplePermissionGrantResult(names);
			foreach (var name in names)
				result.Result[name] = granted.Contains(name) ? PermissionGrantResult.Granted : PermissionGrantResult.Prohibited;
			return Task.FromResult(result);
		});
		var user = Substitute.For<ICurrentUser>();
		user.Roles.Returns(Array.Empty<string>());
		var focus = new DashboardFocusReader(permissions, null!, null!, null!, NullLogger<DashboardFocusReader>.Instance);
		var reader = new DashboardSummaryReader(DashboardSummarySlicePipeline.CreateForTesting([]), permissions,
			NullLogger<DashboardSummaryReader>.Instance, focus, null!, user);
		var now = new DateTime(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);

		var first = await reader.GetSummaryAsync(new() { DashboardTemplate = "leadership" }, now);

		first.KpiCards.ShouldContain(widget => widget.Id == "leadership-total-students" && widget.DrilldownUrl == "/student/profile");
		first.KpiCards.ShouldNotContain(widget => widget.Id == "leadership-fee-collection");
		first.CalendarItems.ShouldContain(widget => widget.Id == "calendar-periodic-test");
		first.Announcements.ShouldContain(widget => widget.Id == "announcement-board-practical");
		var names = batches.ShouldHaveSingleItem();
		names.Count(name => name == examView).ShouldBe(1);
		names.ShouldContain(feeView);

		granted.Remove(studentView);
		var second = await reader.GetSummaryAsync(new() { DashboardTemplate = "leadership" }, now);

		second.KpiCards.ShouldNotContain(widget => widget.Id == "leadership-total-students");
		batches.Count.ShouldBe(2);
	}

	[Fact]
	public async Task Principal_attendance_widget_and_focus_share_one_report_per_summary()
	{
		var reports = Substitute.For<IStudentListAppService>();
		reports.GetAttendanceDashboardSummaryAsync(Arg.Any<GetStudentAttendanceDashboardSummaryInput>())
			.Returns(new StudentAttendanceDashboardSummaryDto
			{
				SchoolAttendancePercentage = 91,
				ExpectedDays = 100,
				RecordedDays = 100,
				Classes = [new() { Name = "Class 1", Percentage = 91 }]
			});
		var permissions = Substitute.For<IPermissionChecker>();
		permissions.IsGrantedAsync(Arg.Any<string>()).Returns(true);
		permissions.IsGrantedAsync(Arg.Any<string[]>()).Returns(call =>
		{
			var names = call.Arg<string[]>();
			var grants = new MultiplePermissionGrantResult(names);
			foreach (var name in names)
				grants.Result[name] = PermissionGrantResult.Granted;
			return Task.FromResult(grants);
		});
		var user = Substitute.For<ICurrentUser>();
		user.Roles.Returns(Array.Empty<string>());
		var attendance = new DashboardStudentAttendanceSliceProvider(reports, permissions);
		var operations = new DashboardOperationalFocusReader(reports, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
		var focus = new DashboardFocusReader(permissions, null!, new(() => operations), null!, NullLogger<DashboardFocusReader>.Instance);
		var pipeline = DashboardSummarySlicePipeline.CreateForTesting([new("attendance", 20, "kpis", "Attendance unavailable.", () => attendance)]);
		var reader = new DashboardSummaryReader(pipeline, permissions, NullLogger<DashboardSummaryReader>.Instance, focus, null!, user);
		var year = Guid.NewGuid();
		var date = new DateTime(2026, 12, 9);
		var request = new DashboardSummaryRequestDto { DashboardTemplate = "principalAdmin", PresentationRole = "principal",
			AcademicYearId = year.ToString(), From = "2026-12-09", To = "2026-12-09" };

		var first = await reader.GetSummaryAsync(request, date);

		first.KpiCards.Single(card => card.Id == "principal-student-attendance").Value!.ToString().ShouldBe("91%");
		first.Focus!.Metrics.Single(metric => metric.Key == "attendance").Value.ShouldBe(91m);
		first.Focus.Series.Single().Points.Single().Label.ShouldBe("Class 1");
		await reports.Received(1).GetAttendanceDashboardSummaryAsync(Arg.Is<GetStudentAttendanceDashboardSummaryInput>(
			input => input.AcademicYearId == year && input.StartDate == date && input.EndDate == date));

		await reader.GetSummaryAsync(request, date);

		await reports.Received(2).GetAttendanceDashboardSummaryAsync(Arg.Any<GetStudentAttendanceDashboardSummaryInput>());
	}

	[Theory]
	[InlineData("leadership")]
	[InlineData("principalAdmin")]
	[InlineData("teacher")]
	[InlineData("financeHr")]
	public async Task Unenriched_Readiness_Does_Not_Invent_Counts_Dates_Or_Health(string template)
	{
		var permissions = Substitute.For<IPermissionChecker>();
		permissions.IsGrantedAsync(Arg.Any<string>()).Returns(true);
		permissions.IsGrantedAsync(Arg.Any<string[]>()).Returns(call =>
		{
			var names = call.Arg<string[]>();
			var grants = new MultiplePermissionGrantResult(names);
			foreach (var name in names)
				grants.Result[name] = PermissionGrantResult.Granted;
			return Task.FromResult(grants);
		});
		var user = Substitute.For<ICurrentUser>();
		user.Roles.Returns(Array.Empty<string>());
		var focus = new DashboardFocusReader(permissions, null!, null!, null!, NullLogger<DashboardFocusReader>.Instance);
		var reader = new DashboardSummaryReader(DashboardSummarySlicePipeline.CreateForTesting([]), permissions,
			NullLogger<DashboardSummaryReader>.Instance, focus, null!, user);
		var result = await reader.GetSummaryAsync(new() { DashboardTemplate = template }, new DateTime(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc));
		result.ActionItems.ShouldAllBe(x => x.Count == null && x.Status == "info");
		result.CalendarItems.ShouldAllBe(x => x.Count == null && x.DueLabel == null && x.Status == "info");
		result.ModuleSnapshots.ShouldAllBe(x => x.Health == null && x.Status == "info");
		result.Announcements.ShouldAllBe(x => x.Title != "Board practical timetable published" && x.Title != "PTM circular pending acknowledgement");
	}
}
