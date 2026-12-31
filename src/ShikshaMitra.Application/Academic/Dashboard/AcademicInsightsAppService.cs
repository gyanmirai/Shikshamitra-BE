using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Setup;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Identity;
using Volo.Abp.Validation;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics;

namespace ShikshaMitra.Academic.Dashboard;

[Authorize, RemoteService(false)]
public class AcademicInsightsAppService(AcademicSetupAccess identity, IPermissionChecker permissions,
	IIdentityUserRepository users, AcademicInsightsContextReader contexts, AcademicInsightsTeachingReader teaching,
	AcademicInsightsTaskReader tasks, AcademicInsightsStudentReader students, AcademicInsightsOperationalReader operations,
	AcademicInsightsAttentionReader attention, AcademicInsightsTeachingWeekReader teachingWeek, AdminPermissionAccess admins)
	: ApplicationService, IAcademicInsightsAppService
{
	private sealed record Section(string Key, Func<Task<AcademicInsightSectionDto?>> Read,
		string? Permission = null, params string[] SiblingPermissions);

	public async Task<AcademicInsightsDto> GetAsync(AcademicInsightsInput input)
	{
		Validator.ValidateObject(input, new ValidationContext(input), true);
		await identity.RequireIdentityAsync();
		var persistedRoles = (await users.GetRolesAsync(CurrentUser.Id!.Value)).Select(x => x.Name).ToArray();
		return await AcademicInsightsEntryAccess.ReadAsync(persistedRoles, await permissions.IsGrantedAsync(P.Dashboard.View),
			() => LazyServiceProvider.LazyGetRequiredService<AcademicInsightsPersonalReader>().ReadAsync(input),
			() => ReadStaffAsync(input, persistedRoles));
	}

	[Authorize(P.Dashboard.View)]
	public async Task<AcademicClassOverviewDto> GetClassOverviewAsync(AcademicInsightsInput input)
	{
		Validator.ValidateObject(input, new ValidationContext(input), true);
		if (input.StandardId.HasValue || input.DivisionId.HasValue || input.StudentId.HasValue)
			throw new AbpValidationException("Validation failed", [
				new ValidationResult("Class overview requires the academic year, board and medium only.",
					[nameof(input.StandardId), nameof(input.DivisionId), nameof(input.StudentId)])]);
		await identity.RequireIdentityAsync();
		var userId = CurrentUser.Id!.Value;
		var roles = (await users.GetRolesAsync(userId)).Select(role => role.Name).ToArray();
		if (AcademicInsightsEntryAccess.IsPersonal(roles) || !await permissions.IsGrantedAsync(P.Dashboard.View))
			throw new AbpAuthorizationException();
		return await LazyServiceProvider.LazyGetRequiredService<AcademicInsightsClassOverviewReader>()
			.ReadAsync(await contexts.ReadAsync(input), Clock.Now.ToUniversalTime(), await admins.IsAdminAsync(userId));
	}

	[Authorize(P.Dashboard.View)]
	public async Task<AcademicInsightAttentionDto> GetAttentionAsync(AcademicInsightsInput input)
	{
		Validator.ValidateObject(input, new ValidationContext(input), true);
		await identity.RequireIdentityAsync();
		var userId = CurrentUser.Id!.Value;
		var roles = (await users.GetRolesAsync(userId)).Select(role => role.Name).ToArray();
		if (AcademicInsightsEntryAccess.IsPersonal(roles))
			throw new AbpAuthorizationException();

		var grants = (await permissions.IsGrantedAsync([
			P.Timetable_TimetableManagement.View, P.CurriculumManagement_LessonPlan.View, P.Examination_RecordMarks.View])).Result;
		var canReadTimetable = grants[P.Timetable_TimetableManagement.View] == PermissionGrantResult.Granted;
		var canReadPlans = grants[P.CurriculumManagement_LessonPlan.View] == PermissionGrantResult.Granted;
		var canReadLogs = canReadPlans && await admins.IsAdminAsync(userId);
		return await attention.ReadAsync(await contexts.ReadAsync(input), Clock.Now.ToUniversalTime(),
			canReadTimetable, canReadLogs, grants[P.Examination_RecordMarks.View] == PermissionGrantResult.Granted, canReadPlans);
	}

	[Authorize(P.Dashboard.View)]
	[Authorize(P.CurriculumManagement_LessonPlan.View)]
	public async Task<AcademicTeachingWeekDto> GetTeachingWeekAsync(AcademicTeachingWeekInput input)
	{
		Validator.ValidateObject(input, new ValidationContext(input), true);
		await identity.RequireIdentityAsync();
		if (CurrentUser.Id is not Guid userId || !await admins.IsAdminAsync(userId))
			throw new AbpAuthorizationException();
		return await teachingWeek.ReadAsync(await contexts.ReadAsync(input), input.WeekOf, Clock.Now.ToUniversalTime());
	}

	private async Task<AcademicInsightsDto> ReadStaffAsync(AcademicInsightsInput input, string[] persistedRoles)
	{
		var context = await contexts.ReadAsync(input);
		var roles = persistedRoles.Select(x => x.Replace(" ", "").Replace("-", "").ToLowerInvariant()).ToArray();
		var response = new AcademicInsightsDto { GeneratedAt = Clock.Now.ToUniversalTime(),
			Role = ResolveRole(roles), ScopeLabel = context.WholeMedium ? "Selected academic medium" : "Assigned classes and divisions" };
		if ((response.Role is "teacher" or "common") && await operations.IsClassTeacherAsync(context))
			response.Role = "classTeacher";

		Section[] sections =
		[
			new("classrooms", async () => await teaching.ClassroomsAsync(context), ShikshaMitraSubmodulePermissions.ClassManagement.ClassTeacherAssignment.View,
				ShikshaMitraSubmodulePermissions.ClassManagement.StudentElectiveAssignment.View, ShikshaMitraSubmodulePermissions.ClassManagement.TeachersAssignment.View,
				ShikshaMitraSubmodulePermissions.ClassManagement.ChaptersProgress.View),
			new("student360", async () => await students.ReadAsync(context)),
			new("calendar", async () => await operations.CalendarAsync(context), P.AcademicCalendar_CalendarManagement.View,
				P.AcademicCalendar_Dashboard.View, P.AcademicCalendar_EmergencyClosure.View, P.AcademicCalendar_ImpactLogs.View,
				P.AcademicCalendar_AuditLogs.View, P.AcademicCalendar_Settings.View),
			new("curriculum", async () => await teaching.CurriculumAsync(context), P.CurriculumManagement_ChapterManagement.View,
				P.CurriculumManagement_SubjectAssignment.View, P.CurriculumManagement_ElectiveAssignment.View, P.CurriculumManagement_Resources.View),
			new("lesson", async () => await teaching.LessonsAsync(context), P.CurriculumManagement_LessonPlan.View),
			new("timetable", async () => await teaching.TimetableAsync(context), P.Timetable_TimetableManagement.View),
			new("tasks", async () => await tasks.TasksAsync(context), P.HomeworkAndAssignment_LearningTasks.View),
			new("evaluation", async () => await tasks.EvaluationAsync(context), P.HomeworkAndAssignment_AssessmentAndFeedback.View),
			new("exams", async () => await teaching.ExamsAsync(context), P.Examination_ScheduleExam.View,
				P.Examination_SeatAllocation.View, P.Examination_RecordMarks.View, P.Examination_ResultCreation.View),
			new("reports", () => operations.ReportsAsync(context)),
			new("notifications", ReadNotificationsAsync, P.Notification.View),
			new("audits", async () => await operations.AuditsAsync(context), P.Audits.View),
			new("settings", () => operations.SettingsAsync(context))
		];
		var permissionNames = sections.Where(section => section.Permission != null)
			.SelectMany(section => section.SiblingPermissions.Prepend(section.Permission!))
			.Distinct(StringComparer.Ordinal).ToArray();
		var grants = (await permissions.IsGrantedAsync(permissionNames)).Result;
		foreach (var section in sections)
		{
			var result = await AcademicInsightsSectionAccess.ReadFeatureAsync(grants, section.Key, section.Permission,
				section.SiblingPermissions, section.Read, Logger);
			if (result != null) response.Sections.Add(result);
		}
		return response;
	}

	private static Task<AcademicInsightSectionDto?> ReadNotificationsAsync() => Task.FromResult<AcademicInsightSectionDto?>(new()
	{
		Key = "notifications",
		Status = "ready",
		Summary = "Read-only template library. Saving and automatic sending are unavailable.",
		Items = [new("curriculum", "Curriculum", "Read-only template library; saving and automatic sending unavailable"),
			new("timetable", "Timetable", "Read-only template library; saving and automatic sending unavailable"),
			new("homework-assignment", "Homework and assignment", "Read-only template library; saving and automatic sending unavailable"),
			new("examination", "Examination", "Read-only template library; saving and automatic sending unavailable")]
	});

	public static AcademicInsightSectionDto Unavailable(string key, string summary) => new() { Key = key, Status = "unavailable", Summary = summary };
	private static string ResolveRole(string[] roles)
	{
		(string Role, string[] Names)[] mapping = [("admin", ["admin", "administrator", "superadmin"]), ("director", ["director"]),
			("principal", ["principal"]), ("vice", ["viceprincipal"]), ("coordinator", ["academiccoordinator", "coordinator"]),
			("hod", ["hod", "headofdepartment"]), ("teacher", ["teacher", "classteacher"]),
			("exam", ["examcoordinator", "examinationcoordinator"]), ("timetable", ["timetablecoordinator"])];
		return mapping.FirstOrDefault(x => x.Names.Any(roles.Contains)).Role ?? "common";
	}
}
