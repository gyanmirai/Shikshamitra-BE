using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.Records.HouseManagement;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Validation;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
[Authorize(P.Dashboard.View)]
[Authorize(ShikshaMitraModulePermissions.Students)]
[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
public partial class StudentAdminDashboardTasksAppService(StudentDashboardAccess dashboard,
	AttendancePolicyResolver policy) : ApplicationService, IStudentAdminDashboardTasksAppService
{
	private sealed record Queue(string Id, string Module, string Priority, string Label, string Href, bool PreviewOnly = false);
	private sealed record Page(long Total, IReadOnlyList<StudentAdminDashboardTaskRowDto> Rows);
	private sealed record Scope(StudentModuleDashboardFilter Filter, StudentDashboardTaskDates Dates, DateOnly Date, bool Principal, bool Staff,
		StudentModuleDashboardFiltersDto? Options, IReadOnlyList<Queue> Queues);

	public Task<StudentAdminDashboardTasksDto> GetAsync(StudentAdminDashboardTasksInput input) => ReadQueuesAsync(input, false);
	public Task<StudentAdminDashboardTasksDto> GetStaffAsync(StudentAdminDashboardTasksInput input) => ReadQueuesAsync(input, true);
	private async Task<StudentAdminDashboardTasksDto> ReadQueuesAsync(StudentAdminDashboardTasksInput input, bool staff)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var scope = await ResolveScopeAsync(input, staff);
		var queues = scope.Queues.Where(queue => !queue.PreviewOnly).ToArray();
		var counts = await CountQueuesAsync(scope, queues.Select(q => q.Id).ToHashSet(StringComparer.Ordinal));
		return new(scope.Dates.Now, scope.Dates.SchoolDate, queues.Select(queue => Describe(queue, counts[queue.Id])).ToList());
	}

	public Task<StudentAdminDashboardTaskPageDto> GetQueueAsync(string queue, StudentAdminDashboardTaskPageInput input) => ReadQueueAsync(queue, input, false);
	public Task<StudentAdminDashboardTaskPageDto> GetStaffQueueAsync(string queue, StudentAdminDashboardTaskPageInput input) => ReadQueueAsync(queue, input, true);
	private async Task<StudentAdminDashboardTaskPageDto> ReadQueueAsync(string queue, StudentAdminDashboardTaskPageInput input, bool staff)
	{
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var scope = await ResolveScopeAsync(input, staff);
		var definition = scope.Queues.SingleOrDefault(q => q.Id == queue) ?? throw new AbpAuthorizationException();
		var page = await ReadAsync(definition, scope, input.Search?.Trim(), input.SkipCount, input.MaxResultCount);
		return new(page.Total, page.Rows, Describe(definition, page.Total));
	}

	private static StudentAdminDashboardTaskQueueDto Describe(Queue queue, long count) =>
		new(queue.Id, queue.Module, queue.Priority, queue.Label, count, queue.Href);

	private async Task<Scope> ResolveScopeAsync(StudentAdminDashboardTasksInput input, bool staff)
	{
		var workspace = await dashboard.WorkspaceAsync(input.AcademicYearId, staff,
			[P.AdmissionApplications.Decide, P.Records_Changes.View, P.Records_Changes.Create, P.Records_HouseManagement.View]);
		var context = workspace.Context;
		var principal = context.Mode == "principal";
		var filter = new StudentModuleDashboardFilter(input.AcademicYearId, input.BoardId, input.MediumId, input.StandardId, input.DivisionId);
		var options = filter.HasSelection ? await dashboard.FiltersAsync(context, filter.YearId) : null;
		if (options != null && !filter.Matches(options)) throw new AbpAuthorizationException();
		var dates = await StudentDashboardTaskDates.ResolveAsync(policy, filter.YearId, Clock.Now);
		var date = input.Date ?? dates.SchoolDate;
		if (date > dates.SchoolDate)
			throw new AbpValidationException("Choose today or an earlier attendance date.",
				[new ValidationResult("Choose today or an earlier attendance date.", ["date"])]);
		bool HasLink(string id) => context.Links.Any(link => link.Id == id);
		var queues = new List<Queue>();
		void Add(string id, string module, string priority, string label, string path, string? preset = null, bool previewOnly = false) =>
			queues.Add(new(id, module, priority, label, filter.Link(path, preset), previewOnly));
		if (HasLink("inquiries"))
		{
			if (!principal)
			{
				Add("inquiry-followups-overdue", "admissions", "overdue", "Inquiry follow-ups", "/student/admissions/inquiries", "inquiry-followups-overdue");
				Add("inquiry-followups-due-today", "admissions", "dueToday", "Inquiry follow-ups", "/student/admissions/inquiries", "inquiry-followups-due-today");
			}
			Add("snapshot-open-inquiries", "admissions", "pending", "Open inquiries", "/student/admissions/inquiries", "open-inquiries", true);
		}
		if (HasLink("applications"))
		{
			if (workspace.Granted(P.AdmissionApplications.Decide))
				Add("admission-decisions", "admissions", "pending", "Admission decisions", "/student/admissions/applications", "admission-decisions");
			Add("snapshot-pipeline", "admissions", "pending", "Applications in pipeline", "/student/admissions/pipeline", "pipeline", true);
		}
		if (HasLink("onboarding"))
		{
			const string path = "/student/onboarding/setup";
			Add("setup-overdue", "onboarding", "overdue", "Student setup", path, "overdue");
			Add("snapshot-setup", "onboarding", "pending", "Setup pending", path, "unfinished", true);
			if (principal)
				Add("onboarding-ready", "onboarding", "pending", "Ready for activation", path, "ready");
			else
			{
				Add("setup-due-today", "onboarding", "dueToday", "Student setup", path, "due-today");
				Add("setup-blockers", "onboarding", "pending", "Setup blockers", path, "blockers");
				Add("setup-attention", "onboarding", "pending", "Setup needing attention", path, "attention", true);
				foreach (var (key, label) in new[] { ("division", "Division"), ("gr-number", "GR number"), ("roll-number", "Roll number"), ("documents", "Documents"), ("credentials", "Credentials"), ("ready", "Activation review") })
					Add("onboarding-" + key, "onboarding", "pending", label, path, key, true);
			}
		}
		if (HasLink("attendance"))
		{
			string Path(string status) => $"/student/attendance/take-attendance?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&status={status}" + (staff ? "&workspace=staff" : "");
			Add("registers-not-submitted", "attendance", "pending", "Registers not submitted", Path("not-submitted"), "pending-registers");
			if (principal)
				Add("registers-all", "attendance", "pending", "All registers", Path("all"), "pending-registers", true);
			else if (staff)
			{
				Add("registers-pending", "attendance", "pending", "Pending registers", Path("not-submitted"), "pending-registers", true);
				Add("registers-all", "attendance", "pending", "All registers", Path("all"), "pending-registers", true);
			}
			else
			{
				Add("registers-review", "attendance", "pending", "Registers need review", Path("review"), "pending-registers");
				foreach (var (key, label, status) in new[] { ("missing", "Registers not started", "missing"), ("draft", "Draft registers", "draft"), ("submitted", "Registers submitted", "submitted"), ("all", "All registers", "admin-all"), ("pending", "Pending registers", "pending") })
					Add("registers-" + key, "attendance", "pending", label, Path(status), "pending-registers", true);
			}
		}
		if (HasLink("leave"))
			Add("leave-requests", "attendance", "pending", "Leave requests", staff ? "/student/attendance/leave-absent?leaveStatus=pending" : "/student/attendance/leave-absent", "pending");
		if (HasLink("directory"))
		{
			const string path = "/student/records/directory?population=Active";
			Add("snapshot-active-students", "records", "pending", "Active students", path, principal || staff ? "class-strength" : "directory", true);
			if (!staff && !principal && workspace.Granted(P.Records_Changes.View) && workspace.Granted(P.Records_Changes.Create))
				Add("details-pending", "records", "pending", "Details pending", path + "&columnFilters=" + Uri.EscapeDataString("[{\"column\":\"status\",\"operator\":\"equals\",\"value\":\"detailsPending\"}]"), "directory");
		}
		// The owning assignment screen requires a concrete board, class and division.
		if (!staff && !principal && filter.BoardId.HasValue && filter.MediumId.HasValue && filter.StandardId.HasValue && filter.DivisionId.HasValue &&
			workspace.Granted(ShikshaMitraSubModulePermissions.Records) && workspace.Granted(P.Records_HouseManagement.View) &&
			await LazyServiceProvider.LazyGetRequiredService<HouseManagementQueryService>().HasHousesAsync(filter.MediumId.Value))
			Add("house-unassigned", "records", "pending", "House unassigned", "/student/records/houses?tab=assign&assignment=unassigned");
		return new(filter, dates, date, principal, staff, options, queues);
	}
}
