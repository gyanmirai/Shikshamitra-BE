using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Employees;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Employees;

public class EmployeeAdditionalDetailsConfiguration : IEntityTypeConfiguration<EmployeeAdditionalDetails>
{
	public void Configure(EntityTypeBuilder<EmployeeAdditionalDetails> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeeAdditionalDetails", ShikshaMitraConsts.DbSchema);

		builder.ConfigureByConvention();

		builder.HasKey(e => e.Id);

		builder.HasOne(e => e.Employee)
			.WithOne(emp => emp.AdditionalDetails)
			.HasForeignKey<EmployeeAdditionalDetails>(e => e.EmployeeId)
			.OnDelete(DeleteBehavior.Cascade)
			.IsRequired();

		builder.Property(e => e.BplCardNo)
			.HasMaxLength(50)
			.IsRequired(false);

		builder.Property(e => e.PersonWithDisability)
			.IsRequired();

		builder.Property(e => e.SecondLanguage)
			.HasMaxLength(50)
			.IsRequired(false);

		builder.Property(e => e.LibraryMember)
			.IsRequired();

		builder.Property(e => e.TransportMember)
			.IsRequired();

		builder.HasIndex(e => e.EmployeeId)
			.IsUnique()
			.HasDatabaseName("IX_EmployeeAdditionalDetails_EmployeeId_Unique");

		builder.HasIndex(e => e.TenantId)
			.HasDatabaseName("IX_EmployeeAdditionalDetails_TenantId");
	}
}



