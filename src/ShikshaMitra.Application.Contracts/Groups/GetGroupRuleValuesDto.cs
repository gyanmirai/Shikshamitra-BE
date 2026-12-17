using System;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.Groups;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Application.Contracts.Groups;

public sealed class GetGroupRuleValuesDto : PagedResultRequestDto
{
    public Guid AcademicYearId { get; set; }

    [EnumDataType(typeof(GroupMemberType))]
    public GroupMemberType MemberType { get; set; }

    public int Field { get; set; }

    [StringLength(150)]
    public string? Search { get; set; }

    [Range(1, 50)]
    public override int MaxResultCount { get; set; } = 20;
}
