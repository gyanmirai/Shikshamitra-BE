using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LeavePolicyToLeavePolicyDtoMapper : MapperBase<LeavePolicy, LeavePolicyDto>
{
	public override LeavePolicyDto Map(LeavePolicy source) => Create(source);

	[MapPropertyFromSource(nameof(LeavePolicyDto.Status), Use = nameof(MapStatus))]
	[MapProperty("Rules.Count", nameof(LeavePolicyDto.RuleCount))]
	private partial LeavePolicyDto Create(LeavePolicy source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(LeavePolicy source, LeavePolicyDto destination);

	private static string MapStatus(LeavePolicy src) =>
		src.Status.ToString();
}
