using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationDueSource))]
public sealed class StudentRegisterReminderDueSource(ICurrentTenant tenant, IRepository<NotificationRule, Guid> rules,
	IRepository<Division, Guid> divisions, IRepository<ClassTeacher, Guid> assignments, IRepository<Employee, Guid> employees,
	IAttendanceDayRepository days, IAsyncQueryableExecuter queries) : INotificationDueSource, ITransientDependency
{
	public string SourceType => RegisterSource;
	public string ScanKey => RegisterUnsubmitted;
	public IReadOnlyCollection<string> ScheduledEventKeys { get; } = Array.AsReadOnly(new[] { RegisterUnsubmitted });

	public async Task<NotificationDueSourcePage> ReadPageAsync(NotificationDueScanRequest request, CancellationToken token)
	{
		var school = request.TenantId;
		if (school == Guid.Empty || school != tenant.Id) return new([], null);
		if (request.PageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(request));
		var window = StudentRegisterReminderWindow.From(request.Now);
		if (!window.IsDue(request.Now)) return new([], null);
		var date = window.SchoolDate;

		var enabled = (await rules.GetQueryableAsync()).Where(x => x.TenantId == school && x.EventKey == RegisterUnsubmitted && x.IsEnabled);
		if (!await queries.AnyAsync(enabled, token)) return new([], null);
		var staffAssignments = from assignment in await assignments.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on assignment.TeacherId equals employee.Id
			where assignment.TenantId == school && employee.TenantId == school && assignment.Status == ClassTeacherAssignmentStatus.Active &&
				employee.EmployeeStatusType == EmployeeStatusType.Active && employee.UserId.HasValue
			select assignment;
		var submitted = (await days.GetQueryableAsync()).Where(day => day.TenantId == school && day.Date == date && day.IsSubmitted);

		var scoped = from division in await divisions.GetQueryableAsync()
			let standard = division.Standard
			let stage = standard.EducationMediumStage
			let medium = stage.EducationMedium
			let board = medium.EducationBoard
			let year = board.AcademicYear
			where division.TenantId == school && standard.TenantId == school && stage.TenantId == school &&
				medium.TenantId == school && board.TenantId == school && year.TenantId == school &&
				year.StartDate.Date <= date && year.EndDate.Date >= date &&
				staffAssignments.Any(a => a.DivisionId == division.Id && a.StandardId == standard.Id &&
					(!a.AcademicYearId.HasValue || a.AcademicYearId == year.Id)) &&
				!submitted.Any(day => day.DivisionId == division.Id && day.StandardId == standard.Id && day.AcademicYearId == year.Id) &&
				enabled.Any(rule => (!rule.AcademicYearId.HasValue || rule.AcademicYearId == year.Id) &&
					(!rule.BoardId.HasValue || rule.BoardId == board.Id) && (!rule.MediumId.HasValue || rule.MediumId == medium.Id) &&
					(!rule.ClassId.HasValue || rule.ClassId == standard.Id) && (!rule.DivisionId.HasValue || rule.DivisionId == division.Id))
			select new { DivisionId = division.Id, ClassId = standard.Id, AcademicYearId = year.Id, BoardId = board.Id, MediumId = medium.Id };
		if (request.Continuation is { } continuation && StudentRegisterReminderWindow.From(request.CycleStartedAt).Date == window.Date)
		{
			if (!Guid.TryParseExact(continuation, "N", out var last) || last == Guid.Empty)
				throw new BusinessException(NotificationErrorCodes.StateConflict);
			scoped = scoped.Where(x => x.DivisionId.CompareTo(last) > 0);
		}

		var page = await queries.ToListAsync(scoped.OrderBy(x => x.DivisionId).Take(request.PageSize + 1), token);
		var candidates = page.Take(request.PageSize).Select(row => new NotificationDueSourceCandidate(ScanKey, row.DivisionId,
			window.Revision, new(row.AcademicYearId, row.BoardId, row.MediumId, row.ClassId, row.DivisionId),
			window.OccurrenceAt, window.ExpiresAt, NotificationDueTimeMode.FixedOccurrence)).ToArray();
		var next = page.Count > request.PageSize ? page[request.PageSize - 1].DivisionId.ToString("N") : null;
		return new(candidates, next);
	}
}
