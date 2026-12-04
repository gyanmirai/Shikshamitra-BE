using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Students.Records;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Students;

public class StudentCertificateDesignTemplateConfiguration : IEntityTypeConfiguration<StudentCertificateDesignTemplate>
{
	public void Configure(EntityTypeBuilder<StudentCertificateDesignTemplate> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentCertificateDesignTemplates", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.TenantId).IsRequired();
		builder.Property(row => row.Name).HasMaxLength(StudentCertificateDesignTemplate.MaxNameLength).IsRequired();
		builder.Property(row => row.NormalizedName).HasMaxLength(StudentCertificateDesignTemplate.MaxNameLength).IsRequired();
		builder.Property(row => row.DraftDesignJson).HasColumnType("jsonb");
		builder.HasIndex(row => new { row.TenantId, row.CertificateType, row.NormalizedName })
			.IsUnique().HasDatabaseName("UX_CertificateDesignTemplate_Tenant_Type_Name");
		builder.HasIndex(row => new { row.TenantId, row.CertificateType })
			.IsUnique().HasFilter("\"IsDefault\" = true").HasDatabaseName("UX_CertificateDesignTemplate_Tenant_Type_Default");
	}
}
