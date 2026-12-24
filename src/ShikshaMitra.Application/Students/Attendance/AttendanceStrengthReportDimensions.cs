using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Attendance;

[RemoteService(false)]
public class AttendanceStrengthReportDimensions(IRepository<Division, Guid> divisions, IStudentRepository students,
	IRepository<StudentEnrollment, Guid> enrollments, IStudentLeaveRepository leaves, StudentRecordsPolicyResolver policies,
	StudentRecordsAccessService access, AttendancePolicyResolver attendancePolicies) : ApplicationService, ITransientDependency
{
	internal const string NotRecorded = "Not recorded";

	internal async Task<Dictionary<Guid, AttendanceStrengthDivisionLabel>> ReadLabelsAsync(Guid[] divisionIds) =>
		(await AsyncExecuter.ToListAsync((await divisions.GetQueryableAsync()).Where(division =>
			division.TenantId == CurrentTenant.Id && Enumerable.Contains(divisionIds, division.Id))
			.Select(division => new AttendanceStrengthDivisionLabel(division.Id, division.StandardId, division.Standard.Name, division.Standard.SortOrder, division.Name,
				division.Standard.EducationMediumStage.EducationMedium.EducationBoard.Type, division.Standard.EducationMediumStage.EducationMedium.Name))))
		.ToDictionary(label => label.Id);

	internal async Task<Dictionary<Guid, string?>> ReadGrNumbersAsync(Guid yearId, Guid[] studentIds)
	{
		var sourceYears = new HashSet<Guid?> { yearId };
		var result = new Dictionary<Guid, string?>();
		foreach (var batch in studentIds.Chunk(1000))
		{
			sourceYears.UnionWith(await ReadIdentityYearsAsync(batch));
			var identities = await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync()).Where(student =>
				student.TenantId == CurrentTenant.Id && Enumerable.Contains(batch, student.Id)).Select(student => new { student.Id, student.GrNumber, student.GrNo }));
			foreach (var item in identities) result[item.Id] = item.GrNumber ?? item.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}
		await EnsureYearsVisibleAsync(sourceYears);
		return result;
	}

	internal async Task EnsureGenderVisibleAsync(Guid academicYearId, Guid[] enrollmentIds)
	{
		var sourceYears = new HashSet<Guid?> { academicYearId };
		foreach (var batch in enrollmentIds.Chunk(1000))
		{
			var studentIds = await AsyncExecuter.ToListAsync((await enrollments.GetQueryableAsync()).Where(enrollment => enrollment.TenantId == CurrentTenant.Id &&
				Enumerable.Contains(batch, enrollment.Id)).Select(enrollment => enrollment.StudentId).Distinct());
			sourceYears.UnionWith(await ReadIdentityYearsAsync(studentIds.ToArray()));
		}
		await EnsureYearsVisibleAsync(sourceYears);
	}

	internal async Task<Dictionary<Guid, string>> ReadGendersAsync(Guid[] studentIds, Guid academicYearId)
	{
		var sourceYears = new HashSet<Guid?> { academicYearId };
		foreach (var batch in studentIds.Chunk(1000)) sourceYears.UnionWith(await ReadIdentityYearsAsync(batch));
		await EnsureYearsVisibleAsync(sourceYears);
		var result = new Dictionary<Guid, string>();
		foreach (var batch in studentIds.Chunk(1000))
		{
			var identities = await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync()).Where(student =>
				student.TenantId == CurrentTenant.Id && Enumerable.Contains(batch, student.Id)).Select(student => new
				{ student.Id, Gender = student.AdditionalDetail == null ? null : student.AdditionalDetail.Gender }));
			foreach (var identity in identities)
				result[identity.Id] = identity.Gender is GenderEnum.Male or GenderEnum.Female or GenderEnum.Other ? identity.Gender.ToString()! : NotRecorded;
		}
		return result;
	}

	private async Task<List<Guid?>> ReadIdentityYearsAsync(Guid[] studentIds) => await AsyncExecuter.ToListAsync(
		(await students.GetQueryableWithoutAutoIncludesAsync()).Where(student => student.TenantId == CurrentTenant.Id && Enumerable.Contains(studentIds, student.Id))
		.Select(student => student.AcademicYearId).Distinct());

	private async Task EnsureYearsVisibleAsync(HashSet<Guid?> years)
	{
		var roles = await access.GetDatabaseRoleNamesAsync();
		foreach (var year in years)
			if (StudentRecordVisibility.IsMasked((await policies.ResolveAsync(year)).Policy, "general", roles))
				throw new BusinessException("Students:Records:RestrictedFields");
	}

	internal async Task<HashSet<(Guid Student, DateTime Date)>> ReadUnsubmittedLeavesAsync(Guid academicYearId, DateTime start,
		DateTime end, IReadOnlyList<AttendanceDatedStrengthFact> facts)
	{
		var pending = facts.Where(fact => !fact.Submitted && !fact.MarkConflict).ToList();
		if (pending.Count == 0) return [];
		var policy = await attendancePolicies.ResolveAsync(academicYearId, start);
		var zone = TimeZoneInfo.FindSystemTimeZoneById(policy.Options.SchoolTimeZone);
		DateTimeOffset Boundary(DateTime date) => new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified), zone));
		var from = Boundary(start);
		var until = Boundary(end.AddDays(1));
		var source = new List<AttendanceApprovedLeave>();
		foreach (var batch in pending.Select(fact => fact.StudentId).Distinct().Chunk(1000))
			source.AddRange(await leaves.GetApprovedForAttendanceAsync(batch, from, until, CurrentTenant.Id));
		if (source.Count == 0) return [];
		var byStudent = source.ToLookup(leave => leave.StudentId);
		var windows = pending.Select(fact => fact.Date).Distinct().ToDictionary(date => date,
			date => (From: Boundary(date), Until: Boundary(date.AddDays(1))));
		return pending.Where(fact => byStudent[fact.StudentId].Any(leave => leave.LeaveDate < windows[fact.Date].Until &&
			(leave.EndDate ?? leave.LeaveDate) >= windows[fact.Date].From)).Select(fact => (fact.StudentId, fact.Date)).ToHashSet();
	}
}

internal sealed record AttendanceStrengthDivisionLabel(Guid Id, Guid StandardId, string ClassName, int ClassOrder, string DivisionName,
	EducationBoardType BoardType, string MediumName)
{
	internal string BoardName => EducationBoardNames.DisplayName(BoardType);
}

internal sealed class AttendanceStrengthCounts
{
	internal static readonly string[] Columns = ["Present", "Absent", "Approved leave", "Unmarked", "Present credit", "Denominator credit", "Attendance %"];
	private int present, absent, leave, unmarked;
	private double presentCredit, denominator;
	internal int StudentDays => present + absent + leave + unmarked;

	internal void Add(AttendanceDatedStrengthFact fact, bool approvedUnsubmittedLeave)
	{
		presentCredit += fact.PresentCredit;
		denominator += fact.DenominatorCredit;
		if (fact.Status == AttendanceStatus.Present) present++;
		else if (fact.ApprovedLeave || approvedUnsubmittedLeave) leave++;
		else if (fact.Status == AttendanceStatus.Absent) absent++;
		else unmarked++;
	}

	internal object?[] Export() => [present, absent, leave, unmarked, presentCredit, denominator,
		denominator == 0 ? null : $"{Math.Round(presentCredit * 100d / denominator, 2).ToString("0.00", CultureInfo.InvariantCulture)}%"];
}
