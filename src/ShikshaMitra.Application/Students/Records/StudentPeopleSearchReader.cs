using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.PeopleSearch;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentPeopleSearchReader(
	StudentDirectoryQueryService directory, StudentRecordsAccessService access, StudentRecordsPolicyResolver policies)
	: ApplicationService, ITransientDependency
{
	public async Task<List<StudentPeopleSearchMatch>> SearchAsync(
		string term, Guid? preferredYear, int rowLimit, CancellationToken cancellationToken)
	{
		var population = await directory.GetPopulationAsync(new StudentDirectoryRequest());
		var roles = await access.GetDatabaseRoleNamesAsync();
		var published = await policies.ListPublishedAsync(cancellationToken);
		var defaultPolicy = published.FirstOrDefault(x => x.ScopeAcademicYearId == null)?.Policy ?? StudentRecordsPolicy.Starter();
		var defaultVisible = !defaultPolicy.IsMasked("Identity", roles);
		var maskedYears = published.Where(x => x.ScopeAcademicYearId.HasValue && x.Policy.IsMasked("Identity", roles))
			.Select(x => x.ScopeAcademicYearId!.Value).ToArray();
		var visibleYears = published.Where(x => x.ScopeAcademicYearId.HasValue && !x.Policy.IsMasked("Identity", roles))
			.Select(x => x.ScopeAcademicYearId!.Value).ToArray();
		population = defaultVisible
			? population.Where(s => !s.AcademicYearId.HasValue || !Enumerable.Contains(maskedYears, s.AcademicYearId.Value))
			: population.Where(s => s.AcademicYearId.HasValue && Enumerable.Contains(visibleYears, s.AcademicYearId.Value));

		var identifierTerm = term.StartsWith("gr ", StringComparison.Ordinal) ? term[3..].Trim() : term;
		int? grNo = int.TryParse(identifierTerm, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

		var rows = await AsyncExecuter.ToListAsync(
			(from student in population
			 let first = student.FirstName ?? string.Empty
			 let middle = student.MiddleName ?? string.Empty
			 let last = student.LastName ?? string.Empty
			 let identifier = (student.GrNumber ?? string.Empty).ToLower()
			 let firstLast = (first + " " + last).ToLower()
			 let fullName = (first + " " + middle + " " + last).ToLower()
			 let exact = (grNo.HasValue && student.GrNo == grNo) || identifier == term || identifier == identifierTerm
			 where exact || first.ToLower().Contains(term) || middle.ToLower().Contains(term) || last.ToLower().Contains(term) ||
				firstLast.Contains(term) || fullName.Contains(term) || identifier.Contains(identifierTerm) ||
				(student.GrNo.HasValue && student.GrNo!.Value.ToString().Contains(identifierTerm))
			 orderby exact descending, (preferredYear.HasValue && student.AcademicYearId == preferredYear) descending,
				first, last, student.Id
			 select new
			 {
				 student.Id, FirstName = first, MiddleName = middle, LastName = last, student.GrNo, student.GrNumber,
				 student.AcademicYearId, HasPhoto = !string.IsNullOrWhiteSpace(student.PhotoBlobName),
				 AcademicYearName = student.AcademicYear != null ? student.AcademicYear!.Name : null,
				 StandardName = student.Standard != null ? student.Standard!.Name : null,
				 DivisionName = student.Division != null ? student.Division!.Name : null,
				 BoardType = student.AcademicBoard != null ? (EducationBoardType?)student.AcademicBoard!.Type : null
			 }).Take(rowLimit), cancellationToken);
		return rows.Select(row => new StudentPeopleSearchMatch(row.Id,
			string.Join(" ", new[] { row.FirstName, row.MiddleName, row.LastName }.Where(part => !string.IsNullOrWhiteSpace(part))),
			string.IsNullOrWhiteSpace(row.GrNumber) ? row.GrNo?.ToString(CultureInfo.InvariantCulture) : row.GrNumber,
			row.AcademicYearId, row.AcademicYearName, row.StandardName, row.DivisionName,
			row.BoardType is { } boardType ? EducationBoardNames.DisplayName(boardType) : null, row.HasPhoto)).ToList();
	}
}
