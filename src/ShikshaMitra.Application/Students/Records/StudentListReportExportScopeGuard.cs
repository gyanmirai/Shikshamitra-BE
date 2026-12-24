using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

public class StudentListReportExportScopeGuard(StudentActiveListReportQueryService active,
	StudentLeftReportQueryService left, StudentBirthdayReportQueryService birthdays, StudentOperationalReportQueryService operational,
	StudentRecordsAdmissionReportQueryService admissions, StudentComplianceReportQueryService compliance, IBlobContainer blobs) : ITransientDependency
{
	internal static bool IsNamedList(StudentRecordReportInput input) =>
		StudentOperationalReportTypes.IsRecordsReport(input.ReportType) || StudentOperationalReportTypes.IsAdmissionReport(input.ReportType) ||
		input.ReportType is "DivisionStudentList" or "GrNumberStudentList" or "AgeStudentList" or "LeftStudentList" or "StudentContactList" or "BirthdayWishList" ||
		input.ListFilters != null && StudentComplianceReportQueryService.IsComplianceReport(input.ReportType);

	internal static string ScopeBlobName(string fileName) => fileName + ".records-scope.json";

	internal async Task EnsureDownloadAsync(StudentRecordReportInput request, string fileName)
	{
		var bytes = await blobs.GetAllBytesOrNullAsync(ScopeBlobName(fileName));
		if (bytes == null) throw AccessChanged();

		List<StudentRecordReportSubject>? subjects;
		try
		{
			subjects = JsonSerializer.Deserialize<List<StudentRecordReportSubject>>(bytes, StudentRecordPayloadService.JsonOptions);
		}
		catch (JsonException)
		{
			throw AccessChanged();
		}

		await EnsureAsync(request, subjects ?? throw AccessChanged());
	}

	internal async Task EnsureAsync(StudentRecordReportInput request, IReadOnlyList<StudentRecordReportSubject> subjects)
	{
		if (subjects.Count == 0) return;
		var birthdayList = request.ReportType == "BirthdayWishList";
		var usesDate = birthdayList || request.ReportType == StudentOperationalReportTypes.NewAdmissions;
		if (subjects.Any(subject => subject is null || subject.StudentId == Guid.Empty || subject.SourceId == Guid.Empty ||
			subject.OccurrenceDate.HasValue != usesDate))
			throw AccessChanged();
		if (request.ReportType == StudentOperationalReportTypes.DetailForm &&
			(subjects.Count != 1 || subjects[0].StudentId != request.StudentId)) throw AccessChanged();

		var studentIds = subjects.Select(subject => subject.StudentId).Distinct().ToArray();
		if ((birthdayList ? subjects.ToHashSet().Count : studentIds.Length) != subjects.Count) throw AccessChanged();

		List<StudentRecordReportSubject> visible;
		try
		{
			visible = request.ReportType switch
			{
				"LeftStudentList" => await left.GetVisibleSubjectsAsync(request, studentIds),
				StudentBirthdayReportQueryService.ReportType => await birthdays.GetVisibleSubjectsAsync(request, studentIds),
				var reportType when StudentOperationalReportTypes.IsRecordsReport(reportType) => await operational.GetVisibleSubjectsAsync(request, studentIds),
				var reportType when StudentOperationalReportTypes.IsAdmissionReport(reportType) => await admissions.GetVisibleSubjectsAsync(request, studentIds),
				var reportType when StudentComplianceReportQueryService.IsComplianceReport(reportType) => await compliance.GetVisibleSubjectsAsync(request, studentIds),
				_ => await active.GetVisibleSubjectsAsync(request, studentIds)
			};
		}
		catch (BusinessException error) when (birthdayList && error.Code == StudentRecordsErrorCodes.InvalidBirthdayQuery)
		{
			throw AccessChanged();
		}
		if (!visible.ToHashSet().SetEquals(subjects)) throw AccessChanged();
	}

	private static BusinessException AccessChanged() => new("Students:Records:ReportAuthorityChanged");
}
