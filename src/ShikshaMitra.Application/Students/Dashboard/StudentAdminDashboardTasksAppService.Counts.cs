using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.Records.HouseManagement;
using ShikshaMitra.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentAdminDashboardTasksAppService
{
	private Task<IReadOnlyList<StudentModuleDashboardRegisterDto>> RegistersAsync(Scope scope, bool includeLinks) =>
		LazyServiceProvider.LazyGetRequiredService<StudentModuleDashboardAdminReader>().ReadTaskRegistersAsync(
			scope.Filter, scope.Date, scope.Dates, scope.Options, principal: includeLinks && scope.Principal, assignedOnly: scope.Staff);

	// Only the queues authorized by ResolveScopeAsync participate. Each domain runs once on the same unit of work.
	private async Task<Dictionary<string, long>> CountQueuesAsync(Scope scope, HashSet<string> queues)
	{
		var filter = scope.Filter;
		var counts = new Dictionary<string, long>(StringComparer.Ordinal);
		if (queues.Contains("inquiry-followups-overdue"))
		{
			var followUps = await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryAppService>()
				.CountDashboardFollowUpsAsync(new() { AcademicYearId = filter.YearId, BoardId = filter.BoardId,
					MediumId = filter.MediumId, StandardId = filter.StandardId, DivisionId = filter.DivisionId }, scope.Dates);
			counts["inquiry-followups-overdue"] = followUps.Overdue;
			counts["inquiry-followups-due-today"] = followUps.DueToday;
		}
		if (queues.Contains("admission-decisions"))
			counts["admission-decisions"] = await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationReadService>()
				.CountPendingDecisionsAsync(filter);
		if (queues.Contains("setup-overdue"))
		{
			var setup = await LazyServiceProvider.LazyGetRequiredService<StudentDashboardSetupQuery>().CountsAsync(filter, scope.Dates);
			counts["setup-overdue"] = setup.Overdue;
			counts["setup-due-today"] = setup.DueToday;
			counts["setup-blockers"] = setup.Blockers;
			counts["onboarding-ready"] = setup.Ready;
		}
		if (queues.Contains("registers-not-submitted"))
		{
			var registers = await RegistersAsync(scope, includeLinks: false);
			counts["registers-not-submitted"] = registers.Count(row => row.Status is "missing" or "draft");
			counts["registers-review"] = registers.Count(row => row.Status == "review");
		}
		if (queues.Contains("leave-requests"))
		{
			var leave = await LazyServiceProvider.LazyGetRequiredService<StudentLeaveAppService>().GetStatusCountsAsync(new()
			{
				AcademicYearId = filter.YearId, BoardId = filter.BoardId, EducationMediumId = filter.MediumId,
				StandardId = filter.StandardId, DivisionId = filter.DivisionId, Status = StudentLeaveStatusEnum.Pending
			});
			counts["leave-requests"] = leave.PendingCount;
		}
		if (queues.Contains("details-pending"))
		{
			var population = await LazyServiceProvider.LazyGetRequiredService<StudentDirectoryQueryService>().GetPopulationAsync(new()
			{
				AcademicYearId = filter.YearId, BoardId = filter.BoardId, MediumId = filter.MediumId,
				StandardId = filter.StandardId, DivisionId = filter.DivisionId, Population = "Active"
			});
			var pending = await LazyServiceProvider.LazyGetRequiredService<StudentRecordPendingDetailsService>().GetCountsAsync(population);
			counts["details-pending"] = pending.Count;
		}
		if (queues.Contains("house-unassigned"))
		{
			var unassigned = await LazyServiceProvider.LazyGetRequiredService<HouseManagementQueryService>()
				.FilterStudentsAsync(new() { AcademicMediumId = filter.MediumId!.Value,
					StandardId = filter.StandardId, DivisionId = filter.DivisionId, UnassignedOnly = true });
			counts["house-unassigned"] = await AsyncExecuter.CountAsync(unassigned);
		}
		return counts;
	}
}
