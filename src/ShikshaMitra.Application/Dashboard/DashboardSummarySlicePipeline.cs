using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.Dashboard.DashboardTemplates;
using static ShikshaMitra.Dashboard.DashboardZones;

namespace ShikshaMitra.Dashboard;

public sealed class DashboardSummarySlicePipeline : ITransientDependency
{
	public DashboardSummarySlicePipeline(
		Func<DashboardStudentRecordsSnapshotSliceProvider> studentRecordsSnapshotSliceProvider,
		Func<DashboardStudentAttendanceSliceProvider> studentAttendanceSliceProvider,
		Func<DashboardActionQueueSliceProvider> actionQueueSliceProvider,
		Func<DashboardFinanceHrSnapshotSliceProvider> financeHrSnapshotSliceProvider,
		Func<DashboardCalendarSliceProvider> calendarSliceProvider,
		Func<DashboardAcademicCurriculumSliceProvider> academicCurriculumSliceProvider,
		Func<DashboardAcademicExamWorkflowSliceProvider> academicExamWorkflowSliceProvider,
		Func<DashboardComplianceReadinessSliceProvider> complianceReadinessSliceProvider,
		Func<DashboardPersonalizationSliceProvider> personalizationSliceProvider,
		Func<DashboardTeacherExamEvaluationSliceProvider> teacherExamEvaluationSliceProvider,
		Func<DashboardTeacherLearningTaskWorkloadSliceProvider> teacherLearningTaskWorkloadSliceProvider)
		: this(
			[
				new("student-records-snapshot", 10, Kpis, "Student records snapshot could not be loaded.", studentRecordsSnapshotSliceProvider, Leadership),
				new("student-attendance", 20, Kpis, "Attendance data could not be loaded.", studentAttendanceSliceProvider, Leadership, PrincipalAdmin),
				new("action-queue", 30, Actions, "Dashboard actions could not be loaded.", actionQueueSliceProvider, Leadership, PrincipalAdmin, FinanceHr),
				new("finance-hr-snapshot", 40, Kpis, "Finance and HR dashboard data could not be loaded.", financeHrSnapshotSliceProvider, Leadership, PrincipalAdmin, FinanceHr),
				new("calendar", 50, Calendar, "Calendar items could not be loaded.", calendarSliceProvider),
				new("academic-curriculum", 60, Kpis, "Academic curriculum snapshot could not be loaded.", academicCurriculumSliceProvider, Leadership, PrincipalAdmin),
				new("academic-exam-workflow", 65, Modules, "Academic exam workflow snapshot could not be loaded.", academicExamWorkflowSliceProvider, PrincipalAdmin),
				new("compliance-readiness", 70, Kpis, "Compliance readiness could not be loaded.", complianceReadinessSliceProvider, Leadership),
				new("personalization", 80, Kpis, "Dashboard personalization could not be loaded.", personalizationSliceProvider, Teacher, StudentParent),
				new("teacher-exam-evaluation", 85, Kpis, "Teacher exam evaluation could not be loaded.", teacherExamEvaluationSliceProvider, Teacher),
				new("teacher-learning-task-workload", 90, Kpis, "Teacher learning-task workload could not be loaded.", teacherLearningTaskWorkloadSliceProvider, Teacher)
			])
	{
	}

	private DashboardSummarySlicePipeline(IEnumerable<DashboardSummarySliceRegistration> registrations)
	{
		Registrations = registrations
			.OrderBy(registration => registration.Order)
			.ThenBy(registration => registration.Name)
			.ToList();
	}

	public IReadOnlyList<DashboardSummarySliceRegistration> Registrations { get; }

	public static DashboardSummarySlicePipeline CreateForTesting(
		IEnumerable<DashboardSummarySliceRegistration> registrations) =>
		new(registrations);
}
