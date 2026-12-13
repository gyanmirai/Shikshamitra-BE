using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Common;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Groups;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Groups;

/// <summary>
/// Provides metadata about rule fields — which properties can be filtered,
/// which operators apply to each, and what selectable values exist.
/// Pure in-memory, no database calls.
/// </summary>
[RemoteService(false)]
public class RuleFieldsAppService : ApplicationService, IRuleFieldsAppService
{
    // Operators suitable for free-text string fields
    private static readonly List<RuleFieldOperatorDto> StringOperators = new()
    {
        new() { Name = nameof(RuleOperator.Equals), Value = (int)RuleOperator.Equals },
        new() { Name = nameof(RuleOperator.NotEquals), Value = (int)RuleOperator.NotEquals },
        new() { Name = nameof(RuleOperator.Contains), Value = (int)RuleOperator.Contains },
        new() { Name = nameof(RuleOperator.StartsWith), Value = (int)RuleOperator.StartsWith },
        new() { Name = nameof(RuleOperator.EndsWith), Value = (int)RuleOperator.EndsWith }
    };

    // Operators suitable for enum / select fields
    private static readonly List<RuleFieldOperatorDto> EnumOperators = new()
    {
        new() { Name = nameof(RuleOperator.Equals), Value = (int)RuleOperator.Equals },
        new() { Name = nameof(RuleOperator.NotEquals), Value = (int)RuleOperator.NotEquals },
        new() { Name = nameof(RuleOperator.In), Value = (int)RuleOperator.In }
    };

    private static readonly List<RuleFieldOperatorDto> ComparisonOperators =
        Operators(RuleOperator.Equals, RuleOperator.NotEquals, RuleOperator.GreaterThan,
            RuleOperator.GreaterOrEqual, RuleOperator.LessThan, RuleOperator.LessOrEqual);

    private static readonly List<RuleFieldOperatorDto> BooleanOperators = Operators(RuleOperator.Equals);

    private static readonly List<RuleFieldOptionDto> BooleanOptions =
    [
        new() { Value = "true", Label = "Yes", IntValue = 1 },
        new() { Value = "false", Label = "No", IntValue = 0 },
    ];

    internal const string FeeCollectionsView =
        Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View;
    internal const string StudentAttendanceView =
        Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View;
    internal const string EmployeeAttendanceView =
        Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View;
    internal const string OnboardingView = Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View;
    internal const string ExamResultsView = Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View;
    internal const string LearningSubmissionsView =
        Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_AssessmentAndFeedback.View;
    internal const string StudentRecordsView = Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View;
    internal const string StaffRecordsView = Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View;

    internal static readonly RuleFieldDto[] StudentAttendanceFields =
    [
        Field(StudentRuleField.StudentAbsentOn, "Absent On", "Attendance", RuleFieldType.Date, BooleanOperators),
        Field(StudentRuleField.StudentHalfDayOn, "Half Day On", "Attendance", RuleFieldType.Date, BooleanOperators),
        Field(StudentRuleField.StudentLeaveRecordedOn, "Approved Leave Recorded On", "Attendance", RuleFieldType.Date, BooleanOperators),
    ];

    internal static readonly RuleFieldDto[] EmployeeAttendanceFields =
    [
        Field(EmployeeRuleField.EmployeeRecordedLeaveOn, "Leave Recorded On", "Attendance", RuleFieldType.Date, BooleanOperators),
        Field(EmployeeRuleField.EmployeeMissingPunchOn, "Missing Punch On", "Attendance", RuleFieldType.Date, BooleanOperators),
    ];

    internal static readonly RuleFieldDto[] FinanceFields =
    [
        Field(StudentRuleField.PendingFees, "Pending Fees", "Finance", RuleFieldType.Number, ComparisonOperators),
        Field(StudentRuleField.OverdueFees, "Overdue Fees", "Finance", RuleFieldType.Number, ComparisonOperators),
        Field(StudentRuleField.PendingCharges, "Pending Charges", "Finance", RuleFieldType.Number, ComparisonOperators),
        Field(StudentRuleField.FeeCollectionStatus, "Fee Collection Status", "Finance", RuleFieldType.Enum, EnumOperators,
            EnumOptions(FeeCollectionStatus.Pending, FeeCollectionStatus.Overdue,
                FeeCollectionStatus.Paid, FeeCollectionStatus.NoFeeAssigned)),
        Field(StudentRuleField.FeeStructureAssigned, "Fee Structure Assigned", "Finance", RuleFieldType.Boolean,
            BooleanOperators, BooleanOptions),
        Field(StudentRuleField.PaidFees, "Paid Fees", "Finance", RuleFieldType.Number, ComparisonOperators),
        Field(StudentRuleField.TotalConcession, "Total Concession", "Finance", RuleFieldType.Number, ComparisonOperators),
        Field(StudentRuleField.RefundedFees, "Refunded Fees", "Finance", RuleFieldType.Number, ComparisonOperators),
    ];

    internal static readonly RuleFieldDto[] StudentProfileFields =
    [
        Field(StudentRuleField.LastName, "Last Name", "Student Records", RuleFieldType.String, StringOperators),
        Field(StudentRuleField.House, "House", "Student Records", RuleFieldType.String, StringOperators),
        Field(StudentRuleField.AdmissionApproval, "Admission Approval", "Admissions", RuleFieldType.Enum,
            EnumOperators, EnumOptions(Enum.GetValues<StudentEnrollmentApprovalState>())),
        Field(StudentRuleField.StudentEnrollmentDate, "Enrollment Effective Date", "Student Records", RuleFieldType.Date,
            ComparisonOperators),
    ];

    internal static readonly RuleFieldDto[] EmployeeProfileFields =
    [
        Field(EmployeeRuleField.LastName, "Last Name", "Staff Records", RuleFieldType.String, StringOperators),
        Field(EmployeeRuleField.Designation, "Designation", "Staff Records", RuleFieldType.String, StringOperators),
        Field(EmployeeRuleField.JoiningDate, "Joining Date", "Staff Records", RuleFieldType.Date, ComparisonOperators),
        Field(EmployeeRuleField.Shift, "Work Shift", "Staff Records", RuleFieldType.String, StringOperators),
        Field(EmployeeRuleField.ReportingManagerCode, "Reporting Manager Employee Code", "Staff Records", RuleFieldType.String,
            StringOperators),
        Field(EmployeeRuleField.EmployeeAccountLinked, "Employee Account Linked", "Staff Records", RuleFieldType.Boolean,
            BooleanOperators, BooleanOptions),
    ];

    internal static readonly (string Permission, RuleFieldDto[] Fields)[] RestrictedStudentFields =
    [
        (StudentRecordsView, StudentProfileFields),
        (FeeCollectionsView, FinanceFields),
        (StudentAttendanceView, StudentAttendanceFields),
        (OnboardingView,
        [
            Field(StudentRuleField.OnboardingStatus, "Onboarding Status", "Admissions", RuleFieldType.Enum,
                EnumOperators, EnumOptions(Enum.GetValues<StudentOnboardingStatus>())),
        ]),
        (ExamResultsView,
        [
            Field(StudentRuleField.PublishedExamName, "Published Result Exam Name", "Examinations", RuleFieldType.String, StringOperators),
            Field(StudentRuleField.PublishedExamGrade, "Published Result Grade", "Examinations", RuleFieldType.String, StringOperators),
            Field(StudentRuleField.PublishedExamPercentage, "Published Result Percentage", "Examinations", RuleFieldType.Number, ComparisonOperators),
            Field(StudentRuleField.PublishedExamResult, "Published Result Status", "Examinations", RuleFieldType.Enum, EnumOperators,
                EnumOptions(ExamStudentResultStatus.Pass, ExamStudentResultStatus.Fail, ExamStudentResultStatus.Absent,
                    ExamStudentResultStatus.Compartment)),
        ]),
        (LearningSubmissionsView,
        [
            Field(StudentRuleField.LearningTaskTitle, "Homework or Assignment Title", "Homework and Assignments", RuleFieldType.String,
                StringOperators),
            Field(StudentRuleField.LearningTaskSubmissionStatus, "Recorded Submission Status", "Homework and Assignments", RuleFieldType.Enum,
                EnumOperators, EnumOptions(Enum.GetValues<SubmissionStatus>())),
        ]),
    ];

    private static RuleFieldDto Field<T>(T field, string name, string category, RuleFieldType type,
        List<RuleFieldOperatorDto> operators, List<RuleFieldOptionDto>? options = null) where T : struct, Enum => new()
    {
        Field = field.ToString(), FieldValue = Convert.ToInt32(field), Name = name, Category = category,
        Type = type.ToString(), TypeValue = (int)type, Operators = operators, Options = options,
    };

    private static List<RuleFieldOperatorDto> Operators(params RuleOperator[] values) =>
        values.Select(value => new RuleFieldOperatorDto { Name = value.ToString(), Value = (int)value }).ToList();

    private static List<RuleFieldOptionDto> EnumOptions<T>(params T[] options) where T : struct, Enum => options
        .Select(value => new RuleFieldOptionDto
        {
            Value = value.ToString(), IntValue = Convert.ToInt32(value),
            Label = System.Text.RegularExpressions.Regex.Replace(value.ToString(), "(?<=[a-z])(?=[A-Z])", " "),
        }).ToList();

    /// <inheritdoc />
    public async Task<List<RuleFieldDto>> GetStudentRuleFieldsAsync()
    {
        var fields = new List<RuleFieldDto>
        {
            // Gender — enum with Male / Female (from GenderEnum)
            new()
            {
                Field = nameof(StudentRuleField.Gender),
                FieldValue = (int)StudentRuleField.Gender,
                Name = "Gender",
                Type = nameof(RuleFieldType.Enum),
                TypeValue = (int)RuleFieldType.Enum,
                Operators = EnumOperators,
                Options = Enum.GetValues<GenderEnum>()
                    .Select(v => new RuleFieldOptionDto { Value = v.ToString(), Label = v.ToString(), IntValue = (int)v })
                    .ToList()
            },

            // Admission Status — enum with all StudentLifeCycleStatusEnum values
            new()
            {
                Field = nameof(StudentRuleField.AdmissionStatus),
                FieldValue = (int)StudentRuleField.AdmissionStatus,
                Name = "Admission Status",
                Type = nameof(RuleFieldType.Enum),
                TypeValue = (int)RuleFieldType.Enum,
                Operators = EnumOperators,
                Options = Enum.GetValues<StudentLifeCycleStatusEnum>()
                    .Select(v => new RuleFieldOptionDto { Value = v.ToString(), Label = v.ToString(), IntValue = (int)v })
                    .ToList()
            },

            // Name — free-text string
            new()
            {
                Field = nameof(StudentRuleField.Name),
                FieldValue = (int)StudentRuleField.Name,
                Name = "Name",
                Type = nameof(RuleFieldType.String),
                TypeValue = (int)RuleFieldType.String,
                Operators = StringOperators,
                Options = null
            }
        };

        foreach (var source in RestrictedStudentFields)
        {
            if (await AuthorizationService.IsGrantedAsync(source.Permission))
                fields.AddRange(source.Fields);
        }
        return fields;
    }

    /// <inheritdoc />
    public async Task<List<RuleFieldDto>> GetEmployeeRuleFieldsAsync()
    {
        var fields = new List<RuleFieldDto>
        {
            // Department — free-text string on Employee entity
            new()
            {
                Field = nameof(EmployeeRuleField.Department),
                FieldValue = (int)EmployeeRuleField.Department,
                Name = "Department",
                Type = nameof(RuleFieldType.String),
                TypeValue = (int)RuleFieldType.String,
                Operators = StringOperators,
                Options = null
            },

            // Employment Type — enum with Teaching / NonTeaching
            new()
            {
                Field = nameof(EmployeeRuleField.EmploymentType),
                FieldValue = (int)EmployeeRuleField.EmploymentType,
                Name = "Employment Type",
                Type = nameof(RuleFieldType.Enum),
                TypeValue = (int)RuleFieldType.Enum,
                Operators = EnumOperators,
                Options = Enum.GetValues<EmployeeGroupType>()
                    .Select(v => new RuleFieldOptionDto { Value = v.ToString(), Label = v.ToString(), IntValue = (int)v })
                    .ToList()
            },

            // Gender — enum with Male / Female / Other (from GenderType)
            new()
            {
                Field = nameof(EmployeeRuleField.Gender),
                FieldValue = (int)EmployeeRuleField.Gender,
                Name = "Gender",
                Type = nameof(RuleFieldType.Enum),
                TypeValue = (int)RuleFieldType.Enum,
                Operators = EnumOperators,
                Options = Enum.GetValues<GenderType>()
                    .Select(v => new RuleFieldOptionDto { Value = v.ToString(), Label = v.ToString(), IntValue = (int)v })
                    .ToList()
            },

            // Name — free-text string
            new()
            {
                Field = nameof(EmployeeRuleField.Name),
                FieldValue = (int)EmployeeRuleField.Name,
                Name = "Name",
                Type = nameof(RuleFieldType.String),
                TypeValue = (int)RuleFieldType.String,
                Operators = StringOperators,
                Options = null
            }
        };

        if (await AuthorizationService.IsGrantedAsync(StaffRecordsView))
            fields.AddRange(EmployeeProfileFields);
        if (await AuthorizationService.IsGrantedAsync(EmployeeAttendanceView))
            fields.AddRange(EmployeeAttendanceFields);
        return fields;
    }
}
