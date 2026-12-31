using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShikshaMitra.EntityFrameworkCore.HR.Employees.Payroll;
using ShikshaMitra.EntityFrameworkCore.HR.Payroll.Compensation;
using ShikshaMitra.EntityFrameworkCore.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	private readonly bool _salaryRead = SalaryEditorRead.IsActive(units?.Current);

	// Separate EF service provider and model lock from the full application model.
	private sealed class SalaryModelKeyFactory : IModelCacheKeyFactory
	{
		public object Create(DbContext context, bool designTime) =>
			(context.GetType(), typeof(SalaryModelKeyFactory), designTime);
	}

	private static void ConfigureSalaryEditor(ModelBuilder builder)
	{
		EmployeeDirectoryDbContext.ConfigureDirectory(builder);
		using (builder.Model.DelayConventions())
		{
			builder.ApplyConfiguration(new EmployeePayrollDetailsConfiguration());
			builder.ApplyConfiguration(new EmployeePayrollComponentConfiguration());
			builder.ApplyConfiguration(new EmployeeCompensationRevisionConfiguration());
			builder.ApplyConfiguration(new EmployeeCompensationRevisionLineConfiguration());
			builder.ApplyConfiguration(new SalaryStructureTemplateConfiguration());
			builder.ApplyConfiguration(new SalaryStructureTemplateVersionConfiguration());
			builder.ApplyConfiguration(new EmployeeStatutoryProfileVersionConfiguration());
			builder.ApplyConfiguration(new EmployeeStatutoryEnrollmentConfiguration());
			builder.ApplyConfiguration(new PayrollComponentStatutoryTreatmentConfiguration());
			builder.ApplyConfiguration(new StatutoryOverrideConfiguration());
			builder.ApplyConfiguration(new StatutoryRuleVersionConfiguration());
			builder.ApplyConfiguration(new EsiPayrollConfigurationMapping());
			builder.ApplyConfiguration(new EsiPolicyConfiguration());
			builder.ApplyConfiguration(new PfCoverageConfigurationMapping());
			builder.ApplyConfiguration(new ProvidentFundConfiguration());
			builder.ApplyConfiguration(new EarningComponentConfiguration());
			builder.ApplyConfiguration(new PayrollRunItemSnapshotConfiguration());
			builder.ApplyConfiguration(new SalarySlipConfiguration());
			builder.ApplyConfiguration(new PayslipCorrectionConfiguration());
			builder.ApplyConfiguration(new PayslipDocumentConfiguration());
		}
	}
}
