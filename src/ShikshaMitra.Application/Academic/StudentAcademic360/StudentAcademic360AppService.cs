using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Registration;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using StandardEntity = ShikshaMitra.TenantSettings.Standards.Standard;
using DivisionEntity = ShikshaMitra.TenantSettings.Divisions.Division;
using AcademicYearEntity = ShikshaMitra.TenantSettings.AcademicYears.AcademicYear;
using EducationMediumEntity = ShikshaMitra.TenantSettings.EducationMediums.EducationMedium;

namespace ShikshaMitra.Academic.StudentAcademic360;

[Authorize]
[RemoteService(false)]
public partial class StudentAcademic360AppService(
    StudentScopeAccessService studentScopeAccessService,
    IStudentRepository studentRepository,
    IRepository<AttendanceEntry, Guid> attendanceEntryRepository,
    IAttendanceDayRepository attendanceDayRepository,
    ITimetableAppService timetableAppService,
    IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
    IRepository<AssignmentEntity, Guid> assignmentRepository,
    IRepository<StudentSubmissionEntity, Guid> submissionRepository,
    IRepository<Exam, Guid> examRepository,
    IRepository<ExamMark, Guid> examMarkRepository,
    IRepository<ExamResultHeader, Guid> resultHeaderRepository,
    IRepository<ExamResultDetail, Guid> resultDetailRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<StandardEntity, Guid> standardRepository,
    IRepository<DivisionEntity, Guid> divisionRepository,
    IRepository<AcademicYearEntity, Guid> academicYearRepository,
    IRepository<EducationMediumEntity, Guid> educationMediumRepository
) : ApplicationService, IStudentAcademic360AppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
    public async Task<StudentAcademic360Dto> GetAsync(Guid studentId, StudentAcademic360Input input)
    {
        input = NormalizeInput(input);
        var student = await GetAcademicStudentAsync(studentId, nameof(GetAsync));
        var academicYearId = await ResolveAcademicYearAsync(student, input);
        var studentDto = await MapStudentAsync(student);
        var attendance = await BuildAttendanceAsync(studentId, input, academicYearId);
        var timetable = await BuildTimetableAsync(student.StandardId, student.DivisionId);
        var learningTasks = await BuildLearningTasksAsync(student, input, academicYearId);
        var exams = await BuildExamResultsAsync(student, input, academicYearId);
        var allExams = input.ExamMaxResultCount > 0 || input.ExamSkipCount > 0
            ? await LoadExamSummaryAsync(student) : exams;
        var subjectPerformance = BuildSubjectPerformance(allExams);
        var alerts = BuildAlerts(attendance, learningTasks, allExams, timetable);
        var academicHealth = BuildAcademicHealth(attendance, learningTasks, allExams);
        var upcomingItems = BuildUpcomingItems(timetable, learningTasks, allExams);
        var timeline = BuildTimeline(attendance, learningTasks, allExams, alerts);
        var achievements = BuildAchievements(attendance, learningTasks, allExams, subjectPerformance);
        var dataCompleteness = BuildDataCompleteness(attendance, learningTasks, allExams, timetable, subjectPerformance);

        return new StudentAcademic360Dto
        {
            GeneratedAtUtc = Clock.Now.ToUniversalTime(),
            Student = studentDto,
            AcademicHealth = academicHealth,
            Kpis = BuildKpis(attendance, learningTasks, allExams, academicHealth),
            Attendance = attendance,
            Timetable = timetable,
            LearningTasks = learningTasks,
            Exams = exams,
            ExamTotalCount = allExams.Count,
            ExamSummary = BuildExamSummary(allExams),
            SubjectPerformance = subjectPerformance,
            Alerts = alerts,
            UpcomingItems = upcomingItems,
            Timeline = timeline,
            Achievements = achievements,
            Interventions = [],
            DataCompleteness = dataCompleteness,
            SourceSnapshot = BuildSourceSnapshot(attendance, learningTasks, allExams, timetable, subjectPerformance),
            Permissions = new StudentAcademic360PermissionsDto
            {
                CanViewRank = true,
                CanAddObservation = true,
                CanCreateIntervention = true,
                CanDownloadReport = true
            }
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
    public async Task<StudentAcademic360Dto> GetTabAsync(Guid studentId, string tab, StudentAcademic360Input input)
    {
        input = NormalizeInput(input);
        var student = await GetAcademicStudentAsync(studentId, nameof(GetTabAsync));
        var academicYearId = await ResolveAcademicYearAsync(student, input);
        var response = new StudentAcademic360Dto
        {
            GeneratedAtUtc = Clock.Now.ToUniversalTime(),
            Student = await MapStudentAsync(student)
        };

        switch (tab.Trim().ToLowerInvariant())
        {
            case "overview":
                input.TaskSkipCount = 0;
                input.TaskMaxResultCount = input.RecentTaskCount;
                input.ExamSkipCount = 0;
                input.ExamMaxResultCount = input.RecentExamCount;
                return await GetAsync(studentId, input);
            case "attendance":
                response.Attendance = await BuildAttendanceAsync(studentId, input, academicYearId);
                break;
            case "learning":
                input.TaskMaxResultCount = Math.Clamp(input.TaskMaxResultCount <= 0 ? 20 : input.TaskMaxResultCount, 1, 100);
                response.LearningTasks = await BuildLearningTasksAsync(student, input, academicYearId);
                break;
            case "exams":
                input.ExamMaxResultCount = Math.Clamp(input.ExamMaxResultCount <= 0 ? 10 : input.ExamMaxResultCount, 1, 100);
                var allExams = await LoadExamSummaryAsync(student);
                var filteredExams = FilterDetailExams(allExams, input);
                if (input.DetailPaging) filteredExams = filteredExams.OrderByDescending(exam => exam.ExamDate ?? DateTime.MinValue);
                var matchingExams = filteredExams.ToList();
                var examIds = matchingExams.Skip(input.ExamSkipCount).Take(input.ExamMaxResultCount).Select(exam => exam.ExamId).ToList();
                var examDetails = await BuildExamResultsAsync(student, input, academicYearId, examIds);
                var detailsById = examDetails.ToDictionary(exam => exam.ExamId);
                response.Exams = examIds.Where(detailsById.ContainsKey).Select(id => detailsById[id]).ToList();
                response.ExamTotalCount = matchingExams.Count;
                response.ExamSummary = BuildExamSummary(allExams);
                response.SubjectPerformance = BuildSubjectPerformance(allExams);
                break;
            case "timetable":
                response.Timetable = await BuildTimetableAsync(student.StandardId, student.DivisionId);
                break;
            case "timeline":
                input.TaskSkipCount = 0;
                input.TaskMaxResultCount = input.RecentTaskCount;
                var attendance = await BuildAttendanceAsync(studentId, input, academicYearId);
                var learningTasks = await BuildLearningTasksAsync(student, input, academicYearId);
                var exams = await LoadExamSummaryAsync(student);
                var timetable = await BuildTimetableAsync(student.StandardId, student.DivisionId);
                response.Timeline = BuildTimeline(attendance, learningTasks, exams, BuildAlerts(attendance, learningTasks, exams, timetable));
                break;
            default:
                throw new UserFriendlyException("Unsupported Student Academic 360 tab.");
        }

        return response;
    }

    private static StudentAcademic360Input NormalizeInput(StudentAcademic360Input? input)
    {
        input ??= new StudentAcademic360Input();
        input.RecentTaskCount = Math.Clamp(input.RecentTaskCount <= 0 ? 10 : input.RecentTaskCount, 1, 25);
        input.RecentExamCount = Math.Clamp(input.RecentExamCount <= 0 ? 5 : input.RecentExamCount, 1, 10);
        input.TaskSkipCount = Math.Max(0, input.TaskSkipCount);
        input.TaskMaxResultCount = input.TaskMaxResultCount < 0 ? 0 : Math.Min(input.TaskMaxResultCount, 10000);
        input.ExamSkipCount = Math.Max(0, input.ExamSkipCount);
        input.ExamMaxResultCount = input.ExamMaxResultCount < 0 ? 0 : Math.Min(input.ExamMaxResultCount, 10000);

        if (input.AttendanceStartDate.HasValue && input.AttendanceEndDate.HasValue)
        {
            var start = input.AttendanceStartDate.Value.Date;
            var end = input.AttendanceEndDate.Value.Date;
            if (start > end)
            {
                (start, end) = (end, start);
            }

            if ((end - start).TotalDays > 370)
            {
                start = end.AddDays(-370);
            }

            input.AttendanceStartDate = start;
            input.AttendanceEndDate = end;
        }

        return input;
    }

    private async Task<Guid?> ResolveAcademicYearAsync(Student student, StudentAcademic360Input input)
    {
        var academicYearId = input.AcademicYearId;
        if (!academicYearId.HasValue && !input.IncludeHistorical)
        {
            academicYearId = student.AcademicYearId;
        }

        if (!academicYearId.HasValue)
        {
            return null;
        }

        if (!await academicYearRepository.AnyAsync(year => year.Id == academicYearId.Value))
        {
            throw new EntityNotFoundException(typeof(AcademicYearEntity), academicYearId.Value);
        }

        await studentScopeAccessService.EnsureCanAccessAcademicYearAsync(academicYearId.Value, nameof(GetAsync));
        return academicYearId;
    }

    private async Task<StudentDto> MapStudentAsync(Student student)
    {
        var standardName = student.StandardId.HasValue
            ? await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync())
                .Where(standard => standard.Id == student.StandardId.Value).Select(standard => standard.Name)) ?? string.Empty
            : string.Empty;
        var divisionName = student.DivisionId.HasValue
            ? await AsyncExecuter.FirstOrDefaultAsync((await divisionRepository.GetQueryableAsync())
                .Where(division => division.Id == student.DivisionId.Value).Select(division => division.Name)) ?? string.Empty
            : string.Empty;
        var academicYearName = student.AcademicYearId.HasValue
            ? await AsyncExecuter.FirstOrDefaultAsync((await academicYearRepository.GetQueryableAsync())
                .Where(year => year.Id == student.AcademicYearId.Value).Select(year => year.Name))
            : null;
        var mediumName = await AsyncExecuter.FirstOrDefaultAsync((await educationMediumRepository.GetQueryableAsync())
            .Where(medium => medium.Id == student.AcademicMediumId).Select(medium => medium.Name));

        return new StudentDto
        {
            StudentId = student.Id,
            InquiryNo = student.AdditionalDetail?.InquiryNo ?? string.Empty,
            FormNo = student.AdditionalDetail?.RegistrationFormNo,
            StudentName = BuildStudentName(student.FirstName, student.MiddleName, student.LastName),
            FirstName = student.FirstName,
            MiddleName = student.MiddleName,
            LastName = student.LastName,
            AcademicYearId = student.AcademicYearId,
            AcademicYearName = academicYearName,
            AcademicBoardId = student.AcademicBoardId,
            AcademicMediumId = student.AcademicMediumId,
            AcademicMediumName = mediumName,
            StandardId = student.StandardId ?? Guid.Empty,
            Standard = standardName,
            DivisionId = student.DivisionId,
            Division = divisionName,
            DateOfBirth = student.AdditionalDetail?.DateOfBirth,
            DateOfInquiry = student.AdditionalDetail?.DateOfInquiry,
            Gender = student.AdditionalDetail?.Gender,
            RollNo = student.RollNo,
            GrNo = student.GrNo,
            Category = student.AdditionalDetail?.Category ?? Category.General,
            IsLibraryMember = student.AdditionalDetail?.IsLibraryMember == true,
            IsTransportMember = student.AdditionalDetail?.IsTransportMember == true,
            Address1 = student.ContactDetail?.Address1,
            Address2 = student.ContactDetail?.Address2,
            Address3 = student.ContactDetail?.Address3,
            City = student.ContactDetail?.City,
            State = student.ContactDetail?.State,
            Country = student.ContactDetail?.Country,
            PinCode = student.ContactDetail?.Pincode,
            PrimaryContactNo = student.ContactDetail?.PrimaryContactNo,
            SecondaryContactNo = student.ContactDetail?.SecondaryContactNo,
            Email = student.ContactDetail?.Email,
            PreviousSchool = student.AdditionalDetail?.PreviousSchool,
            InquiryPreferenceId = student.AdditionalDetail?.InquiryPreferenceId,
            IsFeeStructureAssigned = student.FeeStructureId.HasValue,
            StudentEnrollmentState = student.Status,
            Status = student.Status,
            OperationalStatus = student.Status == StudentLifeCycleStatusEnum.Left
                ? StudentStatus.Left
                : student.Status == StudentLifeCycleStatusEnum.InActive
                    ? StudentStatus.Inactive
                    : StudentStatus.Active,
            HasPhoto = !string.IsNullOrWhiteSpace(student.PhotoBlobName),
            PhotoUrl = !string.IsNullOrWhiteSpace(student.PhotoBlobName)
                ? $"/api/students/records/{student.Id}/photo"
                : null
        };
    }

    private async Task<Student> GetAcademicStudentAsync(Guid studentId, string operation)
    {
        // Academic 360 consumes the same two detail sections as registration. The
        // repository explicitly suppresses the setup hierarchy's automatic includes.
        var student = await studentRepository.GetRegistrationAggregateAsync(studentId)
            ?? throw new EntityNotFoundException(typeof(Student), studentId);
        await studentScopeAccessService.EnsureCanAccessStudentAsync(student, operation);
        return student;
    }

    private async Task<StudentAcademic360AttendanceDto> BuildAttendanceAsync(
        Guid studentId,
        StudentAcademic360Input input,
        Guid? academicYearId)
    {
        var (startDate, endDate) = ResolveAttendanceDateRange(input.AttendanceStartDate, input.AttendanceEndDate);
        var scopedDays = await studentScopeAccessService.ApplyCurrentUserAttendanceDayScopeAsync(
            await attendanceDayRepository.GetQueryableAsync());
        var entries = (await attendanceEntryRepository.GetQueryableAsync()).Where(entry => entry.StudentId == studentId);
        scopedDays = scopedDays.Where(day => day.Date >= startDate && day.Date <= endDate
            && (!academicYearId.HasValue || day.AcademicYearId == academicYearId.Value));

        var historyQuery =
            from entry in entries
            join day in scopedDays.Where(day => day.IsSubmitted) on entry.AttendanceDayId equals day.Id
            where entry.StudentId == studentId && day.Date >= startDate && day.Date <= endDate
                && (!academicYearId.HasValue || day.AcademicYearId == academicYearId.Value)
            select new StudentAttendanceHistoryDto
            {
                AttendanceDayId = entry.AttendanceDayId,
                Date = day.Date,
                Status = entry.Status,
                Remarks = entry.Remarks
            };

        var summaries = await LoadAttendanceSummariesAsync([studentId], academicYearId, startDate, endDate);
        var summary = summaries.GetValueOrDefault(studentId);
        var recent = await AsyncExecuter.ToListAsync(historyQuery.OrderByDescending(row => row.Date).Take(30));

        return new StudentAcademic360AttendanceDto
        {
            TotalDays = summary?.Total ?? 0,
            PresentDays = summary?.Present ?? 0,
            AbsentDays = summary?.Absent ?? 0,
            PendingDays = summary?.Pending ?? 0,
            Percentage = summary?.Percentage,
            RecentHistory = recent
        };
    }

    private async Task<TimetableResponseDto> BuildTimetableAsync(Guid? standardId, Guid? divisionId)
    {
        if (!standardId.HasValue || !divisionId.HasValue)
        {
            return new TimetableResponseDto();
        }

        try
        {
            return await timetableAppService.GetByStandardAndDivisionAsync(standardId.Value, divisionId.Value)
                ?? new TimetableResponseDto();
        }
        catch (BusinessException)
        {
            return new TimetableResponseDto();
        }
    }
}
