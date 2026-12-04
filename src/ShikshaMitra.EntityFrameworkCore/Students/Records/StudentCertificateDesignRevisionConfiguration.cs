using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Students.Records;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Students;

public class StudentCertificateDesignRevisionConfiguration : IEntityTypeConfiguration<StudentCertificateDesignRevision>
{
	public void Configure(EntityTypeBuilder<StudentCertificateDesignRevision> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentCertificateDesignRevisions", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.TenantId).IsRequired();
		builder.Property(row => row.Name).HasMaxLength(StudentCertificateDesignTemplate.MaxNameLength).IsRequired();
		builder.Property(row => row.DesignJson).HasColumnType("jsonb").IsRequired();
		builder.HasIndex(row => new { row.TemplateId, row.Version })
			.IsUnique().HasDatabaseName("UX_CertificateDesignRevision_Template_Version");
		builder.HasOne<StudentCertificateDesignTemplate>().WithMany().HasForeignKey(row => row.TemplateId)
			.HasConstraintName("FK_CertificateDesignRevision_Template").OnDelete(DeleteBehavior.Restrict);
	}
}
