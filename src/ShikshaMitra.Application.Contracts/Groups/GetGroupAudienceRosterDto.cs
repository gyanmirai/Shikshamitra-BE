using System;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.Groups;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Application.Contracts.Groups;

public sealed class GetGroupAudienceRosterDto : PagedResultRequestDto
{
    [StringLength(150)]
    public string? Search { get; set; }

    [EnumDataType(typeof(GroupMemberType))]
    public GroupMemberType? MemberType { get; set; }

    [StringLength(8192)]
    public string? ColumnFilters { get; set; }

    [StringLength(64)]
    public string? Sorting { get; set; }

    [Range(1, 100)]
    public override int MaxResultCount { get; set; } = 25;
}

public sealed class GroupAudienceRosterMemberDto
{
    public Guid Id { get; init; }
    public GroupMemberType MemberType { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? Identifier { get; init; }
    public string? AcademicBoardName { get; init; }
    public string? AcademicMediumName { get; init; }
    public string? GrNumber { get; init; }
    public string? RollNumber { get; init; }
    public string? StandardName { get; init; }
    public string? DivisionName { get; init; }
    public string? Designation { get; init; }
    public string? RoleName { get; init; }
    public string? MobileNumber { get; set; }
    public string? Email { get; set; }
    public bool IsDirect { get; init; }
}
