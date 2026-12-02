using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Employees;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Employees;

public sealed class StaffServiceBookConfiguration : IEntityTypeConfiguration<StaffServiceBookEntry>
{
	public void Configure(EntityTypeBuilder<StaffServiceBookEntry> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StaffServiceBookEntries", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.Authority).HasMaxLength(160).IsRequired();
		builder.Property(x => x.Summary).HasMaxLength(1000).IsRequired();
		builder.Property(x => x.PaperReference).HasMaxLength(240);
		builder.Property(x => x.CorrectionReason).HasMaxLength(240);
		builder.Property(x => x.EmploymentBasis).HasMaxLength(80);
		builder.Property(x => x.RoleOrPosting).HasMaxLength(160);
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.EffectiveDate });
		builder.HasIndex(x => x.CorrectsEntryId).IsUnique();
		builder.HasOne<StaffDocumentVersion>().WithMany().HasForeignKey(x => x.DocumentVersionId)
			.OnDelete(DeleteBehavior.Restrict);
	}
}

public sealed class StaffDocumentVersionConfiguration : IEntityTypeConfiguration<StaffDocumentVersion>
{
	public void Configure(EntityTypeBuilder<StaffDocumentVersion> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StaffDocumentVersions", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.DocumentId });
	}
}
