using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeWorkShiftToEmployeeWorkShiftDtoMapper : MapperBase<EmployeeWorkShift, EmployeeWorkShiftDto>
{
	public override EmployeeWorkShiftDto Map(EmployeeWorkShift source) => Create(source);

	[MapperIgnoreTarget(nameof(EmployeeWorkShiftDto.IsAssigned))]
	private partial EmployeeWorkShiftDto Create(EmployeeWorkShift source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EmployeeWorkShift source, EmployeeWorkShiftDto destination);
}
