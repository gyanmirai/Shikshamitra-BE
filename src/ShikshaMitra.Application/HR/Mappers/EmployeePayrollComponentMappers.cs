using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeePayrollComponentToSalaryComponentDtoMapper : MapperBase<EmployeePayrollComponent, SalaryComponentDto>
{
	public override SalaryComponentDto Map(EmployeePayrollComponent source) => Create(source);

	[MapPropertyFromSource(nameof(SalaryComponentDto.SemanticType), Use = nameof(MapSemanticType))]
	private partial SalaryComponentDto Create(EmployeePayrollComponent source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EmployeePayrollComponent source, SalaryComponentDto destination);

	private static string MapSemanticType(EmployeePayrollComponent src) =>
		PayrollComponentSemanticTypeCodes.ToCode(src.SemanticType);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EmployeePayrollComponentToPayrollComponentDtoMapper : MapperBase<EmployeePayrollComponent, Employees.Payroll.PayrollComponentDto>
{
	public override partial Employees.Payroll.PayrollComponentDto Map(EmployeePayrollComponent source);

	public override partial void Map(EmployeePayrollComponent source, Employees.Payroll.PayrollComponentDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class PayrollComponentDtoToEmployeePayrollComponentMapper : MapperBase<Employees.Payroll.PayrollComponentDto, EmployeePayrollComponent>
{
	public override EmployeePayrollComponent Map(Employees.Payroll.PayrollComponentDto source) => Create(source);

	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.Formula))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.EmployeeId))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.ComponentId))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.ApplicableMonth))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.IsEarning))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.UsesMasterValue))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.SemanticType))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.StatutoryRuleId))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.Employee))]
	[MapperIgnoreTarget(nameof(EmployeePayrollComponent.Id))]
	private partial EmployeePayrollComponent Create(Employees.Payroll.PayrollComponentDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Employees.Payroll.PayrollComponentDto source, EmployeePayrollComponent destination);
}
