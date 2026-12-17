using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Academic.Examination.Settings;

public class ReportCardTemplateConfiguration : IEntityTypeConfiguration<ReportCardTemplate>, IEntityTypeConfiguration<ReportCardTemplateRevision>
{
	internal const string ClassIndexName = "IX_ReportCardTemplates_TenantId_StandardId";

	public void Configure(EntityTypeBuilder<ReportCardTemplate> builder)
	{
		builder.ToTable(ShikshaMitraConsts.AcademicDbTablePrefix + "ReportCardTemplates", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(template => template.TenantId).IsRequired();
		builder.Property(template => template.DraftJson).IsRequired().HasColumnType("jsonb");
		builder.HasIndex(template => new { template.TenantId, template.StandardId }).IsUnique().HasDatabaseName(ClassIndexName);
	}

	public void Configure(EntityTypeBuilder<ReportCardTemplateRevision> builder)
	{
		builder.ToTable(ShikshaMitraConsts.AcademicDbTablePrefix + "ReportCardTemplateRevisions", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(revision => revision.TenantId).IsRequired();
		builder.Property(revision => revision.GroupsJson).IsRequired().HasColumnType("jsonb");
		builder.Property(revision => revision.SourceDraftStamp).IsRequired().HasMaxLength(40);
		builder.Property(revision => revision.ActivatedAt).HasColumnType("timestamp with time zone");
		builder.HasOne<ReportCardTemplate>().WithMany().HasForeignKey(revision => revision.TemplateId).OnDelete(DeleteBehavior.Restrict)
			.HasConstraintName("FK_ReportCardTemplateRevisions_TemplateId");
		builder.HasIndex(revision => new { revision.TemplateId, revision.Number }).IsUnique()
			.HasDatabaseName("IX_ReportCardTemplateRevisions_TemplateId_Number");
	}
}
