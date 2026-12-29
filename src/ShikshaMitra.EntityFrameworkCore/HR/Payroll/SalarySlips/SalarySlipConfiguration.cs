using ShikshaMitra.Employees;
﻿using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class SalarySlipConfiguration : IEntityTypeConfiguration<SalarySlip>
{
	public void Configure(EntityTypeBuilder<SalarySlip> builder)
	{
		builder.ToTable("HR_SalarySlips");

		builder.ConfigureByConvention();

		builder.HasKey(x => x.Id);

		builder.HasIndex(x => x.EmployeeId)
			.HasDatabaseName("IX_HR_SalarySlips_EmployeeId");

		builder.HasIndex(x => new { x.EmployeeId, x.MonthYear })
			.IsUnique()
			.HasDatabaseName("IX_HR_SalarySlips_EmployeeId_MonthYear");

		builder.HasIndex(x => new { x.Year, x.Month })
			.HasDatabaseName("IX_HR_SalarySlips_Year_Month");

		builder.HasIndex(x => x.Status)
			.HasDatabaseName("IX_HR_SalarySlips_Status");

		builder.HasIndex(x => new { x.TenantId, x.MonthYear, x.EmployeeId, x.Status })
			.HasDatabaseName("IX_HR_SalarySlips_Tenant_Month_Employee_Status");

		builder.Property(x => x.MonthYear)
			.IsRequired()
			.HasMaxLength(7);

		builder.Property(x => x.Year)
			.IsRequired();

		builder.Property(x => x.Month)
			.IsRequired();

		builder.Property(x => x.TotalEarning)
			.HasPrecision(18, 2)
			.IsRequired();

		builder.Property(x => x.TotalDeduction)
			.HasPrecision(18, 2)
			.IsRequired();

		builder.Property(x => x.NetSalary)
			.HasPrecision(18, 2)
			.IsRequired();

		builder.Property(x => x.EmployerContributionTotal).HasPrecision(18, 2);
		builder.Property(x => x.EmployeeStateInsuranceWages).HasPrecision(18, 2);
		builder.Property(x => x.EmployeeStateInsuranceGovernmentContribution).HasPrecision(18, 2);
		builder.Property(x => x.EmployeeStateInsuranceCoverageDecision).HasMaxLength(64);
		builder.Property(x => x.StatutoryApplicationJson).HasConversion(EmployeeFieldProtection.Text("Slip.StatutoryApplicationJson"));
		builder.Property(x => x.EmployeeStateInsuranceNumber).HasConversion(EmployeeFieldProtection.Text("Slip.EmployeeStateInsuranceNumber"));
		builder.Property(x => x.CompensationSalaryBasis).HasMaxLength(32);
		builder.Property(x => x.CompensationProtectionPolicy).HasMaxLength(32);
		builder.Property(x => x.CompensationQuotedAmount).HasPrecision(18, 2);
		builder.Property(x => x.CompensationProtectedAmount).HasPrecision(18, 2);
		builder.Property(x => x.CompensationNormalizedProtectedAmount).HasPrecision(18, 2);
		builder.Property(x => x.CompensationTargetDifference).HasPrecision(18, 2);

		builder.Property(x => x.Status)
			.IsRequired()
			.HasConversion<int>();

		builder.Property(x => x.ProcessedDate)
			.IsRequired();

		builder.Property(x => x.Remarks)
			.HasMaxLength(1000);
		builder.Property(x => x.PaymentReference).HasMaxLength(200);

		builder.Property(x => x.PayrollBasisDays)
			.HasPrecision(18, 2);

		builder.Property(x => x.PayableDays)
			.HasPrecision(18, 2);

		builder.Property(x => x.ProrationFactor)
			.HasPrecision(18, 4);

		builder.Property(x => x.PayrollDayCalculationMode)
			.HasConversion<int?>();

		builder.Property(x => x.PayrollPolicyVersion);
		builder.Property(x => x.AttendancePolicyVersion);
		builder.Property(x => x.WorkCalendarPolicyVersion);

		builder.Property(x => x.Earnings)
			.HasConversion(
				v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
				v => string.IsNullOrEmpty(v)
					? new System.Collections.Generic.List<SalarySlipLineItem>()
					: JsonSerializer.Deserialize<System.Collections.Generic.List<SalarySlipLineItem>>(v, JsonSerializerOptions.Default)
						?? new System.Collections.Generic.List<SalarySlipLineItem>())
			.HasColumnType("jsonb");

		builder.Property(x => x.Deductions)
			.HasConversion(
				v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
				v => string.IsNullOrEmpty(v)
					? new System.Collections.Generic.List<SalarySlipLineItem>()
					: JsonSerializer.Deserialize<System.Collections.Generic.List<SalarySlipLineItem>>(v, JsonSerializerOptions.Default)
						?? new System.Collections.Generic.List<SalarySlipLineItem>())
			.HasColumnType("jsonb");

		builder.Property(x => x.EmployerContributions)
			.HasConversion(
				v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
				v => string.IsNullOrEmpty(v)
					? new System.Collections.Generic.List<SalarySlipLineItem>()
					: JsonSerializer.Deserialize<System.Collections.Generic.List<SalarySlipLineItem>>(v, JsonSerializerOptions.Default)
						?? new System.Collections.Generic.List<SalarySlipLineItem>())
			.HasColumnType("jsonb");

		builder.HasIndex(x => x.TenantId)
			.HasDatabaseName("IX_HR_SalarySlips_TenantId");
	}
}
