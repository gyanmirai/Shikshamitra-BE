using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ShikshaMitra.Students.Records;

public sealed record StudentProfileExamPaperDto(Guid Id, Guid SubjectId, string SubjectName, DateOnly ExamDate,
	DateTime? StartTime, DateTime? EndTime,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? TotalMarks = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MarksObtained = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsAbsent = null);

public sealed record StudentProfileExamDto(Guid Id, string Title, string Status, string ResultStatus,
	DateOnly ExamDate, IReadOnlyList<StudentProfileExamPaperDto> Papers,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? OverallObtained = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? OverallTotal = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Percentage = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Grade = null);

public sealed record StudentProfileSubjectPerformanceDto(Guid SubjectId, string SubjectName, int ExamCount,
	double AveragePercentage);
