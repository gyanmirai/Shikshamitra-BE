using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Security.UserScope;

public sealed class ManualAcademicScopeDto
{
	public List<BulkScopeAssignmentScopeDto> Scopes { get; set; } = [];
	public string Revision { get; set; } = string.Empty;
}

public sealed class UpdateManualAcademicScopeDto : BulkScopeAssignmentDto
{
	[Required]
	[StringLength(64, MinimumLength = 64)]
	public string ExpectedRevision { get; set; } = string.Empty;
}
