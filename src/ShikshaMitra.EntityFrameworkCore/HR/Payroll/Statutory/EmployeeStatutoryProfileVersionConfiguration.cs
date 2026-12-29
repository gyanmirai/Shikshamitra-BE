using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Employees;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.Payroll.Statutory;

public class EmployeeStatutoryProfileVersionConfiguration : IEntityTypeConfiguration<EmployeeStatutoryProfileVersion>
{
	public void Configure(EntityTypeBuilder<EmployeeStatutoryProfileVersion> builder)
	{
		builder.ToTable("HR_EmployeeStatutoryProfileVersions");
		builder.ConfigureByConvention();
		// Effective months are UTC month starts. Match the migrated column even under legacy Npgsql mappings.
		builder.Property(x => x.EffectiveMonth)
			.HasColumnType("timestamp with time zone")
			.HasConversion(value => value, value => value.Kind == DateTimeKind.Local
				? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc));
		builder.Property(x => x.PfNumber).HasConversion(EmployeeFieldProtection.Text("Statutory.PfNumber"));
		builder.Property(x => x.UanNumber).HasConversion(EmployeeFieldProtection.Text("Statutory.UanNumber"));
		builder.Property(x => x.EsicInsuranceNumber).HasConversion(EmployeeFieldProtection.Text("Statutory.EsicInsuranceNumber"));
		builder.Property(x => x.PfDisabledReason).HasMaxLength(500);
		builder.Property(x => x.EsicDisabledReason).HasMaxLength(500);
		builder.Property(x => x.RequestFingerprint).HasMaxLength(64).IsRequired();
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.EffectiveMonth }).IsUnique()
			.HasFilter("\"IsDeleted\" = false AND \"IsSuperseded\" = false").AreNullsDistinct(false);
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.RequestId }).IsUnique().AreNullsDistinct(false);
	}
}
