using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;

namespace ShikshaMitra.Communication;

public partial class CommunicationAudienceResolver
{
	// Resolve personalization only for recipients produced by the scoped audience resolver.
	private async Task PopulateAnnouncementFieldsAsync(CommunicationAudienceResolutionResult result,
		Guid? yearId, UserScopeContext? scope, List<CommunicationRecipientSnapshot> recipients)
	{
		if (recipients.Count == 0) return;
		var stages = (await _announcementOrganizationLookup.LoadStageInfosAsync(yearId))
			.ToDictionary(stage => stage.Id, stage => stage.Name);
		var users = recipients.Where(recipient => recipient.RecipientType == "User" && recipient.UserId.HasValue)
			.Select(recipient => recipient.UserId!.Value).Distinct().ToArray();
		var studentIds = recipients.Where(recipient => recipient.RecipientType is "Student" or "ParentGuardian" && recipient.RecipientId.HasValue)
			.Select(recipient => recipient.RecipientId!.Value).Distinct().ToArray();
		var studentFields = new Dictionary<Guid, IReadOnlyDictionary<string, string>>();
		var studentUsers = new Dictionary<Guid, IReadOnlyDictionary<string, string>>();
		if (studentIds.Length > 0 || users.Length > 0)
		{
			var students = await GetStudentAudienceQueryAsync(yearId, scope);
			var rows = await _queries.ToListAsync(students.Where(student => Enumerable.Contains(studentIds, student.Id) ||
				student.UserId.HasValue && Enumerable.Contains(users, student.UserId.Value)).Select(student => new
				{
					student.Id, student.UserId, student.FirstName, student.MiddleName, student.LastName,
					student.AcademicYearId, student.AcademicMediumId, student.AcademicMediumStageId,
					student.GrNumber, student.GrNo, student.RollNo,
					Board = student.AcademicBoard,
					Medium = student.AcademicMedium == null ? null : student.AcademicMedium.Name,
					Year = student.AcademicYear == null ? null : student.AcademicYear.Name,
					Class = student.Standard == null ? null : student.Standard.Name,
					Division = student.Division == null ? null : student.Division.Name
				}));
			var scopedIds = rows.Select(row => row.Id).ToArray();
			var enrollments = await _announcementEnrollments.GetQueryableAsync();
			var houses = await _announcementHouses.GetQueryableAsync();
			var standards = await _announcementStandards.GetQueryableAsync();
			var divisions = await _announcementDivisions.GetQueryableAsync();
			var placements = await _queries.ToListAsync(
				from enrollment in enrollments
				where Enumerable.Contains(scopedIds, enrollment.StudentId) && enrollment.IsActive &&
					(!yearId.HasValue || enrollment.AcademicYearId == yearId.Value)
				join house in houses on enrollment.HouseId equals (Guid?)house.Id into houseJoin
				from house in houseJoin.DefaultIfEmpty()
				join standard in standards on enrollment.StandardId equals (Guid?)standard.Id into standardJoin
				from standard in standardJoin.DefaultIfEmpty()
				join division in divisions on enrollment.DivisionId equals (Guid?)division.Id into divisionJoin
				from division in divisionJoin.DefaultIfEmpty()
				select new { enrollment.StudentId, enrollment.AcademicYearId, enrollment.RollNumber,
					Class = standard == null ? null : standard.Name, Division = division == null ? null : division.Name,
					enrollment.AdmissionEffectiveDate, House = house == null ? null : house.Name,
					HouseMediumId = house == null ? (Guid?)null : house.AcademicMediumId });
			var placementByStudent = placements.ToLookup(placement => placement.StudentId);
			foreach (var row in rows)
			{
				var placement = placementByStudent[row.Id].FirstOrDefault(item => item.AcademicYearId == row.AcademicYearId);
				var fields = new Dictionary<string, string>
				{
					["student_name"] = JoinName(row.FirstName, row.MiddleName, row.LastName),
					["student_id"] = row.Id.ToString("D"),
					["student_first_name"] = row.FirstName ?? "",
					["student_middle_name"] = row.MiddleName ?? "",
					["student_last_name"] = row.LastName ?? "",
					["student_class"] = (placement == null ? row.Class : placement.Class) ?? "",
					["student_division"] = (placement == null ? row.Division : placement.Division) ?? "",
					["student_roll_number"] = (placement == null ? row.RollNo : placement.RollNumber)?.ToString(CultureInfo.InvariantCulture) ?? "",
					["student_gr_number"] = row.GrNumber ?? row.GrNo?.ToString(CultureInfo.InvariantCulture) ?? "",
					["student_house"] = placement != null && placement.HouseMediumId == row.AcademicMediumId ? placement.House ?? "" : "",
					["student_board"] = row.Board?.CustomName ?? row.Board?.Name ?? "",
					["student_medium"] = row.Medium ?? "",
					["student_organization"] = row.AcademicMediumStageId.HasValue ? stages.GetValueOrDefault(row.AcademicMediumStageId.Value) ?? "" : "",
					["student_academic_year"] = row.Year ?? "",
					["student_admission_date"] = placement?.AdmissionEffectiveDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? ""
				};
				studentFields[row.Id] = fields;
				if (row.UserId.HasValue) studentUsers.TryAdd(row.UserId.Value, fields);
			}
		}

		var employeeIds = recipients.Where(recipient => recipient.RecipientType == "Employee" && recipient.RecipientId.HasValue)
			.Select(recipient => recipient.RecipientId!.Value).Distinct().ToArray();
		var employeeFields = new Dictionary<Guid, IReadOnlyDictionary<string, string>>();
		var employeeUsers = new Dictionary<Guid, IReadOnlyDictionary<string, string>>();
		if (employeeIds.Length > 0 || users.Length > 0)
		{
			var employees = (await _employees.GetQueryableAsync()).Where(employee => Enumerable.Contains(employeeIds, employee.Id) ||
				employee.UserId.HasValue && Enumerable.Contains(users, employee.UserId.Value));
			var rows = await _queries.ToListAsync(employees.Select(employee => new
			{
				employee.Id, employee.UserId, employee.EmployeeCode, employee.FirstName, employee.MiddleName,
				employee.LastName, employee.ShortName, employee.Department, employee.Designation,
				employee.EmployeeGroup, employee.EmployeeStatusType, employee.DateOfJoining, employee.Qualification,
				Role = employee.Role == null ? null : employee.Role.Name,
				Shift = employee.Shift == null ? null : employee.Shift.ShiftName
			}));
			var resolvedEmployeeIds = rows.Select(row => row.Id).ToArray();
			var organizationAssignments = await _announcementEmployeeOrganizations.GetQueryableAsync();
			var assignments = await _queries.ToListAsync(organizationAssignments
				.Where(assignment => Enumerable.Contains(resolvedEmployeeIds, assignment.EmployeeId))
				.Select(assignment => new { assignment.EmployeeId, assignment.EducationMediumStageId }));
			var assignmentLookup = assignments.ToLookup(item => item.EmployeeId);
			foreach (var row in rows)
			{
				var name = JoinName(row.FirstName, row.LastName);
				var fields = new Dictionary<string, string>
				{
					["employee_name"] = string.IsNullOrWhiteSpace(name) ? row.EmployeeCode : name,
					["employee_id"] = row.Id.ToString("D"),
					["employee_code"] = row.EmployeeCode,
					["employee_first_name"] = row.FirstName ?? "",
					["employee_middle_name"] = row.MiddleName ?? "",
					["employee_last_name"] = row.LastName ?? "",
					["employee_short_name"] = row.ShortName ?? "",
					["employee_department"] = row.Department ?? "",
					["employee_designation"] = row.Designation ?? "",
					["employee_group"] = row.EmployeeGroup?.ToString() ?? "",
					["employee_role"] = row.Role ?? "",
					["employee_shift"] = row.Shift ?? "",
					["employee_joining_date"] = row.DateOfJoining?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "",
					["employee_qualification"] = row.Qualification ?? "",
					["employee_status"] = row.EmployeeStatusType?.ToString() ?? "",
					["employee_organization"] = string.Join(", ", assignmentLookup[row.Id]
						.Select(item => stages.GetValueOrDefault(item.EducationMediumStageId)).OfType<string>().Distinct().Order())
				};
				employeeFields[row.Id] = fields;
				if (row.UserId.HasValue) employeeUsers.TryAdd(row.UserId.Value, fields);
			}
		}

		foreach (var recipient in recipients)
		{
			var fields = recipient.RecipientType switch
			{
				"Student" or "ParentGuardian" when recipient.RecipientId.HasValue => studentFields.GetValueOrDefault(recipient.RecipientId.Value),
				"Employee" when recipient.RecipientId.HasValue => employeeFields.GetValueOrDefault(recipient.RecipientId.Value),
				"User" when recipient.UserId.HasValue => studentUsers.GetValueOrDefault(recipient.UserId.Value) ?? employeeUsers.GetValueOrDefault(recipient.UserId.Value),
				_ => null
			};
			if (fields == null) continue;
			if (recipient.RecipientType == "ParentGuardian")
			{
				var parentFields = new Dictionary<string, string>(fields);
				var nameSuffix = $" of {fields["student_name"]})";
				var suffixIndex = new[] { " (Father of ", " (Mother of ", " (Guardian" }
					.Select(marker => recipient.DisplayName.LastIndexOf(marker, StringComparison.Ordinal)).Max();
				var namedParent = suffixIndex >= 0 && recipient.DisplayName.EndsWith(nameSuffix, StringComparison.Ordinal);
				parentFields["guardian_name"] = namedParent ? recipient.DisplayName[..suffixIndex] : recipient.DisplayName;
				parentFields["guardian_relationship"] = namedParent
					? recipient.DisplayName[(suffixIndex + 2)..^nameSuffix.Length] : "";
				fields = parentFields;
			}
			result.AnnouncementFields[recipient.Id] = fields;
		}
	}

	private static string JoinName(params string?[] parts) => string.Join(" ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
}
