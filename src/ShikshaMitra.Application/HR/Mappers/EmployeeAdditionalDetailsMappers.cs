using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Employees;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeeAdditionalDetailsToEmployeeAdditionalDetailsDtoMapper : MapperBase<EmployeeAdditionalDetails, Employees.AdditionalDetails.EmployeeAdditionalDetailsDto>
{
	public override Employees.AdditionalDetails.EmployeeAdditionalDetailsDto Map(EmployeeAdditionalDetails source) => Create(source);

	[MapProperty(nameof(EmployeeAdditionalDetails.CreationTime), nameof(Employees.AdditionalDetails.EmployeeAdditionalDetailsDto.CreatedAt))]
	[MapPropertyFromSource(nameof(Employees.AdditionalDetails.EmployeeAdditionalDetailsDto.LastModifiedAt), Use = nameof(MapLastModifiedAt))]
	private partial Employees.AdditionalDetails.EmployeeAdditionalDetailsDto Create(EmployeeAdditionalDetails source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EmployeeAdditionalDetails source, Employees.AdditionalDetails.EmployeeAdditionalDetailsDto destination);

	private static DateTime MapLastModifiedAt(EmployeeAdditionalDetails src) =>
		src.LastModificationTime ?? src.CreationTime;
}
