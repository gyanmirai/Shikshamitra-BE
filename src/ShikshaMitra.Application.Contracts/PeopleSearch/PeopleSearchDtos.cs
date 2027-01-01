using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.PeopleSearch;

public sealed class PeopleSearchInput
{
	[Required, StringLength(80, MinimumLength = 2)]
	public string Query { get; set; } = string.Empty;

	[Required, RegularExpression("^(all|students|staff)$")]
	public string Scope { get; set; } = "all";

	public Guid? AcademicYearId { get; set; }
}

public sealed record StudentPeopleSearchMatch(Guid Id, string Name, string? Identifier, Guid? AcademicYearId,
	string? AcademicYearName, string? StandardName, string? DivisionName, string? BoardName, bool HasPhoto);

public sealed record StaffPeopleSearchMatch(Guid Id, string Name, string? Identifier, string? JobTitle, string? Department, bool HasPhoto);

public sealed record PeopleSearchResponse(IReadOnlyList<StudentPeopleSearchMatch> Students, IReadOnlyList<StaffPeopleSearchMatch> Staff,
	bool HasMoreStudents, bool HasMoreStaff);

public interface IPeopleSearchAppService : IApplicationService
{
	Task<PeopleSearchResponse> SearchAsync(PeopleSearchInput input, CancellationToken cancellationToken = default);
}
