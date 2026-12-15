using System;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Library.IssueReturn;
using ShikshaMitra.Students;

namespace ShikshaMitra.Library.Members;

internal static class LibraryMemberProfiles
{
	internal static IQueryable<StudentProfile> SelectStudents(IQueryable<Student> students) =>
		students.Select(student => new StudentProfile(student.Id, student.FirstName, student.MiddleName, student.LastName,
			student.AdditionalDetail == null ? null : student.AdditionalDetail.ProfilePictureUrl,
			student.ContactDetail == null ? null : student.ContactDetail.Email,
			student.ContactDetail == null ? null : student.ContactDetail.PrimaryContactNo,
			student.ContactDetail == null ? null : student.ContactDetail.SecondaryContactNo,
			student.Standard == null ? null : student.Standard.Name, student.Division == null ? null : student.Division.Name,
			student.RollNo, student.GrNo, student.CreationTime));

	internal static IQueryable<EmployeeProfile> SelectEmployees(IQueryable<Employee> employees) =>
		employees.Select(employee => new EmployeeProfile(employee.Id, employee.FirstName, employee.MiddleName, employee.LastName,
			employee.EmployeeCode, employee.ProfilePictureBlobName, employee.Email, employee.EmployeeGroup, employee.MobileNo,
			employee.SecondaryMobileNo, employee.CreationTime));

	internal sealed record StudentProfile(Guid Id, string? FirstName, string? MiddleName, string? LastName, string? Avatar,
		string? Email, string? ContactNo, string? SecondaryPhone, string? Standard, string? Division, int? RollNo, int? GrNo,
		DateTime CreationTime)
	{
		internal LibraryMemberDto ToDto(string? identifier, LibraryMemberStatisticsDto statistics, bool preferSecondaryPhone) => new()
		{
			Id = Id,
			MemberName = $"{FirstName} {MiddleName} {LastName}".Trim(),
			MemberIdentifier = identifier,
			Avatar = Avatar,
			Email = Email,
			Role = "Student",
			ClassDivision = Standard != null && Division != null ? $"{Standard}-{Division}" : Standard ?? Division,
			RollNo = RollNo?.ToString(),
			GrNo = GrNo?.ToString(),
			ContactNo = ContactNo,
			Phone = preferSecondaryPhone ? SecondaryPhone ?? ContactNo : ContactNo,
			JoinDate = CreationTime,
			Statistics = statistics
		};
	}

	internal sealed record EmployeeProfile(Guid Id, string? FirstName, string? MiddleName, string? LastName, string? Identifier,
		string? Avatar, string? Email, EmployeeGroupType? EmployeeGroup, string? ContactNo, string? SecondaryPhone, DateTime CreationTime)
	{
		internal LibraryMemberDto ToDto(LibraryMemberStatisticsDto statistics, bool directory) => new()
		{
			Id = Id,
			MemberName = directory ? $"{FirstName} {MiddleName} {LastName}".Trim() : $"{FirstName} {LastName}".Trim(),
			MemberIdentifier = Identifier,
			Avatar = Avatar,
			Email = Email,
			Role = EmployeeGroup == EmployeeGroupType.Teaching ? "Teacher" : "Staff",
			ContactNo = ContactNo,
			Phone = directory ? SecondaryPhone ?? ContactNo : ContactNo,
			JoinDate = CreationTime,
			Statistics = statistics
		};
	}
}
