using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Groups;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Groups;

[RemoteService(false)]
public partial class StudentAudienceRules(
    IRepository<StudentEnrollment, Guid> enrollments,
    IRepository<HouseSettings, Guid> houses,
    IRepository<AttendanceDay, Guid> attendanceDays,
    StudentScopeAccessService studentScope,
    AttendanceWorkspaceAccessService attendanceAccess,
    FeeCollectionSummaryQueryService feeCollections) : ApplicationService
{
    private static readonly HashSet<StudentRuleField> FinanceFields = RuleFieldsAppService.FinanceFields
        .Select(field => (StudentRuleField)field.FieldValue).ToHashSet();
    private static readonly HashSet<StudentRuleField> ScopedProfileFields = RuleFieldsAppService.StudentProfileFields
        .Select(field => (StudentRuleField)field.FieldValue).ToHashSet();

    internal static bool IsAttendanceField(StudentRuleField field) => field is StudentRuleField.StudentAbsentOn
        or StudentRuleField.StudentHalfDayOn or StudentRuleField.StudentLeaveRecordedOn;

    internal async Task<IQueryable<Student>> ApplyAsync(IQueryable<Student> students, Guid academicYearId,
        List<StudentRuleDto> rules)
    {
        var groups = AudienceRuleLogic.SplitOrGroups(rules, rule => rule.Conjunction);
        if (groups.Count <= 1)
            return await ApplyAndRulesAsync(students, academicYearId, rules);

        // A branch without a restricted condition cannot bypass the permissions or profile scope
        // required by another branch of the same audience.
        var fields = rules.Select(rule => (int)rule.Field).ToHashSet();
        foreach (var source in RuleFieldsAppService.RestrictedStudentFields)
        {
            if (source.Fields.Any(field => fields.Contains(field.FieldValue)) &&
                !await AuthorizationService.IsGrantedAsync(source.Permission))
                return students.Where(_ => false);
        }

        if (rules.Any(rule => ScopedProfileFields.Contains(rule.Field)))
            students = await studentScope.ApplyCurrentUserScopeAsync(students);

        IQueryable<Guid>? matchingIds = null;
        foreach (var group in groups)
        {
            var matched = (await ApplyAndRulesAsync(students, academicYearId, group)).Select(student => student.Id);
            matchingIds = matchingIds == null ? matched : matchingIds.Concat(matched);
        }

        return students.Where(student => matchingIds!.Contains(student.Id));
    }

    private async Task<IQueryable<Student>> ApplyAndRulesAsync(IQueryable<Student> students, Guid academicYearId,
        List<StudentRuleDto> rules)
    {
        if (rules.Any(rule => ScopedProfileFields.Contains(rule.Field)))
        {
            if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StudentRecordsView))
                return students.Where(_ => false);
            students = await studentScope.ApplyCurrentUserScopeAsync(students);
        }
        students = RuleQueryBuilder.ApplyStudentRules(students, rules, GetProfileProperty);
        var houseRules = rules.Where(rule => rule.Field == StudentRuleField.House).ToList();
        if (houseRules.Count > 0)
        {
            var houseRows = await GetHouseRowsAsync(students, academicYearId);
            var matchingStudents = RuleQueryBuilder.ApplyStudentRules(
                houseRows.Where(row => row.HouseName != null), houseRules, _ => nameof(StudentHouseRow.HouseName))
                .Select(row => row.StudentId);
            students = students.Where(student => matchingStudents.Contains(student.Id));
        }
        students = await ApplyAcademicAsync(students, academicYearId, rules);

        var attendanceRules = rules.Where(rule => IsAttendanceField(rule.Field)).ToList();
        if (attendanceRules.Count > 0)
            students = await ApplyAttendanceAsync(students, academicYearId, attendanceRules);

        foreach (var rule in rules.Where(rule => rule.Field == StudentRuleField.StudentEnrollmentDate))
        {
            var predicate = RuleQueryBuilder.BuildPredicate<StudentEnrollment>(nameof(StudentEnrollment.AdmissionEffectiveDate),
                rule.Operator, rule.Value);
            if (predicate == null) return students.Where(_ => false);
            var matchingEnrollments = (await enrollments.GetQueryableAsync())
                .Where(enrollment => enrollment.AcademicYearId == academicYearId)
                .Where(predicate).Select(enrollment => enrollment.StudentId);
            students = students.Where(student => matchingEnrollments.Contains(student.Id));
        }

        var financeRules = rules.Where(rule => FinanceFields.Contains(rule.Field)).ToList();
        if (financeRules.Count == 0) return students;
        if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.FeeCollectionsView))
            return students.Where(_ => false);

        var balances = await feeCollections.GetAudienceBalancesAsync(academicYearId, students.Select(student => student.Id));
        var matchingIds = RuleQueryBuilder.ApplyStudentRules(balances.AsQueryable(), financeRules, GetFinanceProperty)
            .Where(row => row.StudentId.HasValue).Select(row => row.StudentId!.Value).Distinct().ToArray();
        return students.Where(student => Enumerable.Contains(matchingIds, student.Id));
    }

    private async Task<IQueryable<Student>> ApplyAttendanceAsync(IQueryable<Student> students, Guid academicYearId,
        List<StudentRuleDto> rules)
    {
        if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.StudentAttendanceView))
            return students.Where(_ => false);

        var days = (await attendanceDays.GetQueryableAsync()).Where(day =>
            day.AcademicYearId == academicYearId && day.IsSubmitted);
        days = await attendanceAccess.ApplyReadScopeAsync(await studentScope.ApplyCurrentUserAttendanceDayScopeAsync(days));

        foreach (var rule in rules)
        {
            var date = DateTime.ParseExact(rule.Value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var entries = days.Where(day => day.Date == date).SelectMany(day => day.Entries);
            var matchingIds = (rule.Field switch
            {
                StudentRuleField.StudentAbsentOn => entries.Where(entry => entry.Status == AttendanceStatus.Absent),
                StudentRuleField.StudentHalfDayOn => entries.Where(entry => entry.HalfDay),
                _ => entries.Where(entry => entry.ApprovedLeaveId.HasValue),
            }).Select(entry => entry.StudentId);
            students = students.Where(student => matchingIds.Contains(student.Id));
        }
        return students;
    }

    internal static string GetProfileProperty(StudentRuleField field) => field switch
    {
        StudentRuleField.Class => nameof(Student.StandardId),
        StudentRuleField.Section => nameof(Student.DivisionId),
        StudentRuleField.Gender => "AdditionalDetail.Gender",
        StudentRuleField.AdmissionStatus => nameof(Student.Status),
        StudentRuleField.Name => nameof(Student.FirstName),
        StudentRuleField.LastName => nameof(Student.LastName),
        StudentRuleField.AdmissionApproval => nameof(Student.AdmissionApprovalStatus),
        _ => string.Empty,
    };

    internal async Task<IQueryable<StudentHouseRow>> GetHouseRowsAsync(IQueryable<Student> students, Guid academicYearId)
    {
        var activeEnrollments = (await enrollments.GetQueryableAsync())
            .Where(enrollment => enrollment.AcademicYearId == academicYearId && enrollment.IsActive);
        var houseQuery = await houses.GetQueryableAsync();
        // Read current placements and keep the legacy profile assignment available for older records.
        return
            from student in students
            join enrollment in activeEnrollments on student.Id equals enrollment.StudentId into placements
            from enrollment in placements.DefaultIfEmpty()
            join house in houseQuery on enrollment.HouseId equals (Guid?)house.Id into assignedHouses
            from house in assignedHouses.DefaultIfEmpty()
            select new StudentHouseRow
            {
                StudentId = student.Id,
                HouseName = house == null ? student.AdditionalDetail!.House!.Name : house.Name
            };
    }

    internal sealed class StudentHouseRow
    {
        public Guid StudentId { get; init; }
        public string? HouseName { get; init; }
    }

    private static string GetFinanceProperty(StudentRuleField field) => field switch
    {
        StudentRuleField.PendingFees => nameof(FeeCollectionSummaryItemDto.PendingFees),
        StudentRuleField.OverdueFees => nameof(FeeCollectionSummaryItemDto.OverdueFees),
        StudentRuleField.PendingCharges => nameof(FeeCollectionSummaryItemDto.PendingCharges),
        StudentRuleField.FeeCollectionStatus => nameof(FeeCollectionSummaryItemDto.Status),
        StudentRuleField.FeeStructureAssigned => nameof(FeeCollectionSummaryItemDto.IsFeeStructureAssigned),
        StudentRuleField.PaidFees => nameof(FeeCollectionSummaryItemDto.PaidFees),
        StudentRuleField.TotalConcession => nameof(FeeCollectionSummaryItemDto.TotalConcessionAmount),
        StudentRuleField.RefundedFees => nameof(FeeCollectionSummaryItemDto.RefundAmount),
        _ => string.Empty,
    };

    internal static void Validate(RuleFieldDto? field, RuleOperator operation, string? value)
    {
        if (field == null) return;

        var input = value?.Trim() ?? string.Empty;
        var validValue = (RuleFieldType)field.TypeValue switch
        {
            RuleFieldType.Number => decimal.TryParse(input, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount) &&
                (field.Field != nameof(StudentRuleField.PublishedExamPercentage) || amount <= 100),
            RuleFieldType.Date => DateOnly.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _),
            RuleFieldType.Enum or RuleFieldType.Boolean => ValidOptions(field, operation, input),
            _ => input.Length > 0,
        };

        if (!validValue || !field.Operators.Any(item => item.Value == (int)operation))
            throw new AbpValidationException("Invalid audience rule.",
                [new ValidationResult($"Enter a valid operator and value for {field.Name}.")]);
    }

    private static bool ValidOptions(RuleFieldDto field, RuleOperator operation, string value)
    {
        var values = operation == RuleOperator.In ? value.Split(',', StringSplitOptions.TrimEntries) : [value];
        return values.All(item => field.Options!.Any(option =>
            option.Value.Equals(item, StringComparison.OrdinalIgnoreCase) ||
            ((RuleFieldType)field.TypeValue == RuleFieldType.Enum &&
             option.IntValue.ToString(CultureInfo.InvariantCulture) == item)));
    }
}
