using ShikshaMitra.Employees;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.Employees.Payroll;

public class EmployeePayrollDetailsConfiguration : IEntityTypeConfiguration<EmployeePayrollDetails>
{
	public void Configure(EntityTypeBuilder<EmployeePayrollDetails> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeePayrollDetails", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();

		builder.HasKey(x => x.Id);

		builder.HasOne(x => x.Employee)
			.WithOne()
			.HasForeignKey<EmployeePayrollDetails>(x => x.EmployeeId)
			.OnDelete(DeleteBehavior.Cascade);

		builder.HasIndex(x => x.EmployeeId).IsUnique();

		builder.Property(x => x.BankName).HasConversion(EmployeeFieldProtection.Text("Payroll.BankName"));
		builder.Property(x => x.BranchName).HasConversion(EmployeeFieldProtection.Text("Payroll.BranchName"));
		builder.Property(x => x.AccountHolderName).HasConversion(EmployeeFieldProtection.Text("Payroll.AccountHolderName"));
		builder.Property(x => x.AccountNumber).HasConversion(EmployeeFieldProtection.Text("Payroll.AccountNumber"));
		builder.Property(x => x.BankReviewVersion).IsConcurrencyToken();
		builder.Property(x => x.PendingBankChange).HasConversion(EmployeeFieldProtection.Text("Payroll.PendingBankChange"));
		builder.Property(x => x.IfscCode).HasConversion(EmployeeFieldProtection.Text("Payroll.IfscCode"));
		builder.Property(x => x.PfRule).HasMaxLength(100);
		builder.Property(x => x.EpfNumber).HasConversion(EmployeeFieldProtection.Text("Payroll.EpfNumber"));
		builder.Property(x => x.UanNumber).HasConversion(EmployeeFieldProtection.Text("Payroll.UanNumber"));
		builder.Property(x => x.PunchId).HasMaxLength(50);

		builder.Property(x => x.TotalWorkingHourPerMonth).HasColumnType("decimal(18,2)");
		builder.Property(x => x.QuotedSalaryBasis).HasMaxLength(16);
		builder.Property(x => x.QuotedMonthlyAmount).HasPrecision(18, 2);
	}
}

public class EmployeePayrollComponentConfiguration : IEntityTypeConfiguration<EmployeePayrollComponent>
{
	public void Configure(EntityTypeBuilder<EmployeePayrollComponent> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeePayrollComponents", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();

		builder.HasKey(x => x.Id);

		builder.HasOne(x => x.Employee)
			.WithMany()
			.HasForeignKey(x => x.EmployeeId)
			.OnDelete(DeleteBehavior.Cascade);

		builder.HasIndex(x => x.EmployeeId);
		builder.HasIndex(x => new { x.EmployeeId, x.IsEarning });

		builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
		builder.Property(x => x.ComponentId);
		builder.Property(x => x.Description).HasMaxLength(255);
		builder.Property(x => x.Amount).HasColumnType("decimal(18,2)");
		builder.Property(x => x.IsFixed).IsRequired();
		builder.Property(x => x.IsTemp).IsRequired();
		builder.Property(x => x.ApplicableMonth);
		builder.Property(x => x.ComponentType).IsRequired();
		builder.Property(x => x.DependOn);
		builder.Property(x => x.IsEarning).IsRequired();
		builder.Property(x => x.UsesMasterValue).IsRequired().HasDefaultValue(true);
		builder.Property(x => x.SemanticType).IsRequired().HasDefaultValue(PayrollComponentSemanticType.Ordinary);
		builder.Property(x => x.StatutoryRuleId);
	}
}
