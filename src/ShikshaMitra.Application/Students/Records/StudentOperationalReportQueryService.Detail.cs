using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Enrollments.Registrations;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Students.Records;

public partial class StudentOperationalReportQueryService
{
	private async Task AddDetailAsync(StudentRecordReportPreviewDto result, StudentRecordReportInput input,
		IQueryable<StudentRecordReportPopulation.ActivePlacement> cohort)
	{
		var studentId = input.StudentId!.Value;
		var year = input.AcademicYearId!.Value;
		var subject = await FindDetailSubjectAsync(cohort)
			?? throw new EntityNotFoundException(typeof(Student), studentId);
		using var profileRead = access.BeginProfileRead(studentId);
		var profile = await profiles.GetAsync(studentId, year);
		var roles = await access.GetDatabaseRoleNamesAsync();
		var selectedPolicy = (await policies.ResolveAsync(year)).Policy;
		var sourcePolicy = (await access.ReadPolicyAsync(studentId, subject.ProfileYearId)).Policy;
		var identityVisible = !selectedPolicy.IsMasked("Identity", roles) && !sourcePolicy.IsMasked("Identity", roles) &&
			!profile.MaskedFields.Contains("Identity");
		var full = profile.RecordsAccess == "Full";
		var rows = new List<Dictionary<string, string?>>();
		Add("Student details", "Student", identityVisible
			? string.Join(" ", new[] { profile.FirstName, profile.MiddleName, profile.LastName }
				.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()))
			: "Restricted student");
		if (full && CanRead("general"))
		{
			var birthDate = profile.DateOfBirth;
			Add("Student details", "Date of birth", birthDate.HasValue && birthDate != DateTimeOffset.MinValue && birthDate != DateTimeOffset.MaxValue
				? birthDate.Value.ToOffset(TimeSpan.FromMinutes(StudentBirthdayOccurrences.SchoolDateOffsetMinutes)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null);
			Add("Student details", "Gender", profile.Gender?.ToString());
		}
		Add("Placement", "Class", full ? profile.StandardName : null);
		Add("Placement", "Division", full ? profile.DivisionName : null);
		if (identityVisible)
			Add("Placement", "GR number", !string.IsNullOrWhiteSpace(profile.GrNumber) ? profile.GrNumber : profile.GrNo?.ToString(CultureInfo.InvariantCulture));

		if (full && CurrentUnitOfWork is { } work)
		{
			var scope = new StudentRecordSectionReadScope(studentId, CurrentTenant.Id, CurrentUser.Id, work);
			if (CanRead("family") && (await sections.ReadAsync(studentId, "family", scope))?.Value is StudentFamilyInfoDto family)
			{
				var guardian = family.MainContactRelationship switch
				{
					"father" => family.FatherDetails,
					"mother" => family.MotherDetails,
					"guardian" => family.GuardianDetails,
					_ => null
				};
				Add("Guardian", "Name", guardian?.FullName);
				Add("Guardian", "Relationship", family.MainContactRelationship == "guardian" ? family.GuardianRelationship ?? "Guardian" : family.MainContactRelationship);
				Add("Guardian", "Phone", guardian?.ContactNo);
				Add("Guardian", "Email", guardian?.Email);
			}
			if (CanRead("general"))
			{
				var contact = await AsyncExecuter.FirstOrDefaultAsync((await contacts.GetQueryableAsync())
					.Where(detail => detail.Id == studentId && detail.TenantId == CurrentTenant.Id)
					.Select(detail => new { detail.PrimaryContactNo, detail.SecondaryContactNo, detail.Email }));
				Add("Contact", "Primary phone", contact?.PrimaryContactNo);
				Add("Contact", "Secondary phone", contact?.SecondaryContactNo);
				Add("Contact", "Email", contact?.Email);
			}
			if (CanRead("communication") && (await sections.ReadAsync(studentId, "communication", scope))?.Value is StudentCommunicationInfoDto communication)
			{
				Add("Address", "Local address", FormatAddress(communication.LocalAddress));
				Add("Address", "Permanent address", FormatAddress(communication.PermanentAddress));
			}
		}

		result.TotalCount = rows.Count;
		result.Rows.AddRange(rows.Skip(input.SkipCount).Take(input.MaxResultCount));
		result.ExportSubjects!.AddRange(Enumerable.Repeat(subject, result.Rows.Count));
		return;

		bool CanRead(string section) => identityVisible && !StudentRecordVisibility.IsMasked(selectedPolicy, section, roles) &&
			!StudentRecordVisibility.IsMasked(sourcePolicy, section, roles);
		void Add(string section, string field, string? value)
		{
			if (input.ListFilters?.Sections is { Length: > 0 } selected && !selected.Contains(section)) return;
			if (input.ListFilters != null)
				field = field switch
				{
					"GR number" => "GR Number",
					"Date of birth" => "Date of Birth",
					"Primary phone" => "Primary Phone",
					"Secondary phone" => "Alternate Phone",
					"Local address" => "Local Address",
					"Permanent address" => "Permanent Address",
					_ => field
				};
			rows.Add(new()
			{
				["Section"] = section,
				["Field"] = field,
				["Value"] = string.IsNullOrWhiteSpace(value) ? null : value.Trim()
			});
		}
	}

	private Task<StudentRecordReportSubject?> FindDetailSubjectAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> cohort) =>
		AsyncExecuter.FirstOrDefaultAsync(cohort.Select(member => new StudentRecordReportSubject(member.Student.Id,
			member.Enrollment.Id, member.Student.AcademicYearId, null, member.Enrollment.StandardId, member.Enrollment.DivisionId)));

	private static string? FormatAddress(AddressDto? address) => address == null ? null :
		new ReportAddress(address.Address1, address.Address2, address.Address3, address.City,
			address.State?.Name, address.Country?.Name, address.Pincode).Format();

	private async Task<PolicyYears> GetPolicyYearsAsync(IQueryable<StudentRecordReportPopulation.ActivePlacement> cohort, Guid year)
	{
		var sourceYears = await AsyncExecuter.ToListAsync(cohort.Select(row => row.Student.AcademicYearId).Distinct());
		var roles = await access.GetDatabaseRoleNamesAsync();
		var selected = (await policies.ResolveAsync(year)).Policy;
		var identityYears = new List<Guid>();
		var contactYears = new List<Guid>();
		var identityWithoutYear = false;
		var contactWithoutYear = false;
		foreach (var sourceYear in sourceYears)
		{
			var source = sourceYear == year ? selected : (await policies.ResolveAsync(sourceYear)).Policy;
			var identityVisible = !selected.IsMasked("Identity", roles) && !source.IsMasked("Identity", roles);
			var contactVisible = identityVisible && !selected.IsMasked("Contact", roles) && !source.IsMasked("Contact", roles);
			if (sourceYear is { } id)
			{
				if (identityVisible) identityYears.Add(id);
				if (contactVisible) contactYears.Add(id);
			}
			else
			{
				identityWithoutYear = identityVisible;
				contactWithoutYear = contactVisible;
			}
		}
		return new([.. identityYears], [.. contactYears], identityWithoutYear, contactWithoutYear);
	}

	private sealed record PolicyYears(Guid[] IdentityYears, Guid[] ContactYears, bool IdentityWithoutYear, bool ContactWithoutYear);
}
