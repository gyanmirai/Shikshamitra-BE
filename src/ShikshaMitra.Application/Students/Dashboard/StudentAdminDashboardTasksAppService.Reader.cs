using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.Records.HouseManagement;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentAdminDashboardTasksAppService
{
	private static Page Map<T>(PagedResultDto<T> page, Func<T, StudentAdminDashboardTaskRowDto> map) =>
		new(page.TotalCount, page.Items.Select(map).ToList());

	private async Task<Page> ReadAsync(Queue queue, Scope scope, string? search, int skip, int take,
		IReadOnlyList<StudentModuleDashboardRegisterDto>? registers, bool countOnly = false)
	{
		var f = scope.Filter;
		var id = queue.Id;
		if (id.StartsWith("inquiry-", StringComparison.Ordinal) || id == "snapshot-open-inquiries")
		{
			var input = new AdmissionInquiryListInput { AcademicYearId = f.YearId, BoardId = f.BoardId, MediumId = f.MediumId,
				StandardId = f.StandardId, DivisionId = f.DivisionId, Search = search, SkipCount = skip, MaxResultCount = take,
				DashboardOpenOnly = id == "snapshot-open-inquiries", DashboardFollowUpPriority = id switch {
					"inquiry-followups-overdue" => "overdue", "inquiry-followups-due-today" => "dueToday", _ => null } };
			var service = LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryAppService>();
			if (countOnly) return new(await service.CountDashboardQueueAsync(input, scope.Dates), []);
			var page = await service.GetListAsync(input);
			var owners = new Dictionary<Guid, string?>();
			if (id != "snapshot-open-inquiries" && page.Items.Count > 0)
			{
				var inquiryIds = page.Items.Select(item => item.Id).ToArray();
				var followups = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionInquiryFollowUp, Guid>>().GetListAsync(item =>
					item.TenantId == CurrentTenant.Id && inquiryIds.Contains(item.InquiryId) && item.Status == AdmissionInquiryFollowUpStatus.Scheduled);
				var earliest = followups.GroupBy(item => item.InquiryId).Select(group => group.OrderBy(item => item.ScheduledAt).ThenBy(item => item.Id).First()).ToList();
				var ownerIds = earliest.Where(item => item.AssignedCounsellorId.HasValue).Select(item => item.AssignedCounsellorId!.Value).Distinct().ToArray();
				var users = ownerIds.Length == 0 ? [] : await LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>()
					.GetListAsync(user => user.TenantId == CurrentTenant.Id && ownerIds.Contains(user.Id));
				var names = users.ToDictionary(user => user.Id, user => string.IsNullOrWhiteSpace(user.Name + user.Surname) ? user.UserName : $"{user.Name} {user.Surname}".Trim());
				owners = earliest.ToDictionary(item => item.InquiryId, item => item.AssignedCounsellorId.HasValue ? names.GetValueOrDefault(item.AssignedCounsellorId.Value) : null);
			}
			return Map(page, row => new(row.Id, row.ApplicantName, row.InquiryNumber, row.StandardName, null,
				id == "snapshot-open-inquiries" ? "Open inquiry" : "Follow-up", row.Status.ToString(),
				id == "snapshot-open-inquiries" ? row.AssignedCounsellorName : owners.GetValueOrDefault(row.Id),
				row.NextFollowUpAt, f.Link($"/student/admissions/inquiries?inquiryId={row.Id:D}", id == "snapshot-open-inquiries" ? "open-inquiries" : id)));
		}
		if (id == "admission-decisions")
		{
			var input = new AdmissionApplicationListInput { AcademicYearId = f.YearId, BoardId = f.BoardId, MediumId = f.MediumId,
				StandardId = f.StandardId, DivisionId = f.DivisionId, Search = search, SkipCount = skip, MaxResultCount = take,
				PendingDecisionOnly = true, DecisionWorkspaceOnly = true };
			var page = await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationReadService>().GetListAsync(input);
			return Map(page, row => new(row.Id, row.ApplicantName, row.ApplicationNumber, row.StandardName, null,
				"Admission decision", row.Status.ToString(), row.AssignedCounsellorName, null,
				f.Link($"/student/admissions/applications?application={row.Id:D}", "admission-decisions")));
		}
		if (id == "snapshot-pipeline")
		{
			var page = await LazyServiceProvider.LazyGetRequiredService<AdmissionPipelineReadService>().GetListAsync(new() {
				AcademicYearId = f.YearId, BoardId = f.BoardId, MediumId = f.MediumId, StandardId = f.StandardId, DivisionId = f.DivisionId,
				Search = search, SkipCount = skip, MaxResultCount = take });
			return Map(page, row => new(row.Id, row.ApplicantName, row.ApplicationNumber, row.StandardName, null,
				row.CurrentStageName ?? row.NextRequiredAction, row.Status.ToString(), row.AssignedCounsellorName, row.DueAt,
				f.Link($"/student/admissions/pipeline?application={row.Id:D}", "pipeline")));
		}
		if (queue.Module == "onboarding")
		{
			var preset = id switch { "setup-overdue" => "overdue", "setup-due-today" => "due-today", "setup-blockers" => "blockers",
				"setup-attention" => "attention", "snapshot-setup" => "unfinished", _ => id["onboarding-".Length..] };
			var service = LazyServiceProvider.LazyGetRequiredService<StudentOnboardingAppService>();
			if (countOnly) return new(await service.CountDashboardTaskAsync(f, preset, scope.Dates), []);
			var page = await service.GetListAsync(new() { AcademicYearId = f.YearId, BoardId = f.BoardId, MediumId = f.MediumId,
				StandardId = f.StandardId, DivisionId = f.DivisionId, Search = search, SkipCount = skip, MaxResultCount = take, DashboardQueue = preset });
			return Map(page, row => new(row.Id, row.StudentName, row.ApplicationNumber, row.IntendedStandardName, row.DivisionName,
				row.PrimaryBlocker ?? queue.Label, row.Status.ToString(), row.AssignedToUserName, row.DueAt,
				f.Link($"/student/onboarding/setup?case={row.Id:D}", preset)));
		}
		if (id.StartsWith("registers-", StringComparison.Ordinal))
		{
			registers ??= await admin.ReadTaskRegistersAsync(f, scope.Date, principal: scope.Principal, assignedOnly: scope.Staff);
			var matching = registers.Where(row => id switch {
				"registers-not-submitted" => row.Status is "missing" or "draft",
				"registers-pending" => row.Status is "missing" or "draft" || !scope.Staff && row.Status == "review",
				"registers-submitted" => row.Status is "submitted" or "review",
				"registers-all" => true, _ => id == "registers-" + row.Status })
				.Where(row => string.IsNullOrWhiteSpace(search) || (row.ClassName + " " + row.DivisionName).Contains(search, StringComparison.OrdinalIgnoreCase))
				.OrderBy(row => row.ClassName).ThenBy(row => row.DivisionName).ThenBy(row => row.DivisionId).ToList();
			return new(matching.Count, countOnly ? [] : matching.Skip(skip).Take(take).Select(row => new StudentAdminDashboardTaskRowDto(
				row.DivisionId, $"{row.ClassName} · {row.DivisionName}", null, row.ClassName, row.DivisionName,
				"Attendance register", row.Status, null, null, row.Href)).ToList());
		}
		if (id == "leave-requests")
		{
			var input = new GetStudentLeaveListInput { AcademicYearId = f.YearId, BoardId = f.BoardId, EducationMediumId = f.MediumId,
				StandardId = f.StandardId, DivisionId = f.DivisionId, Status = StudentLeaveStatusEnum.Pending, FilterText = search, SkipCount = skip, MaxResultCount = take };
			var service = LazyServiceProvider.LazyGetRequiredService<StudentLeaveAppService>();
			if (countOnly) return new((await service.GetStatusCountsAsync(input)).PendingCount, []);
			return Map(await service.GetListAsync(input), row => new(row.Id, row.StudentName, null, row.ClassName, row.DivisionName,
				"Leave request", row.Status.ToString(), null, null, scope.Staff
					? f.Link($"/student/attendance/leave-absent?leaveStatus=pending&leaveStudent={row.StudentId:D}&leaveRequest={row.Id:D}", "pending") : null));
		}
		if (id is "snapshot-active-students" or "details-pending")
		{
			var pending = id == "details-pending";
			var page = await LazyServiceProvider.LazyGetRequiredService<StudentDirectoryAppService>().GetListAsync(new() {
				AcademicYearId = f.YearId, BoardId = f.BoardId, MediumId = f.MediumId, StandardId = f.StandardId,
				DivisionId = f.DivisionId, Population = "Active", Search = search, SkipCount = skip, MaxResultCount = take, IncludePendingDetails = pending,
				ActiveEnrollmentOnly = scope.Principal || scope.Staff,
				ColumnFilters = pending ? [new() { Column = "status", Operator = "equals", Value = "detailsPending" }] : [] });
			return Map(page, row => new(row.StudentId, string.Join(" ", new[] { row.FirstName, row.MiddleName, row.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))),
				row.GrNumber ?? row.GrNo?.ToString(), row.StandardName, row.DivisionName, queue.Label, row.Status.ToString(), null, null,
				f.Link($"/student/profile?student={row.StudentId:D}" + (pending ? "&view=details" : ""))));
		}
		if (id == "house-unassigned" && f.MediumId.HasValue)
		{
			var page = await LazyServiceProvider.LazyGetRequiredService<HouseManagementAppService>().GetStudentsAsync(new() {
				AcademicMediumId = f.MediumId.Value, StandardId = f.StandardId, DivisionId = f.DivisionId,
				UnassignedOnly = true, Filter = search, SkipCount = skip, MaxResultCount = take });
			return Map(page, row => new(row.EnrollmentId, row.StudentName, row.AdmissionNumber, row.StandardName, row.DivisionName,
				"House unassigned", "Pending", null, null, null));
		}
		throw new BusinessException("Students:Records:InvalidDirectoryQuery");
	}
}
