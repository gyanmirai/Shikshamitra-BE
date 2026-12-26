using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Students.StudentDiary;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Students;

public sealed class StudentDiaryRemarkConfiguration : IEntityTypeConfiguration<StudentDiaryRemark>
{
	public void Configure(EntityTypeBuilder<StudentDiaryRemark> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentDiaryRemarks", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.Text).HasMaxLength(2000).IsRequired();
		// Existing rows use the migration's database default (true); new drafts must
		// persist the explicit false value supplied by the domain constructor.
		builder.Property(x => x.IsSent).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(160);
		builder.Property(x => x.CategoryLabel).HasMaxLength(80);
		builder.Property(x => x.NextStep).HasMaxLength(1000);
		builder.Property(x => x.ParentComment).HasMaxLength(1000);
		builder.HasIndex(x => new { x.TenantId, x.StudentId, x.CreationTime });
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.StandardId, x.DivisionId });
	}
}

public sealed class StudentDiaryRemarkCategoryConfiguration : IEntityTypeConfiguration<StudentDiaryRemarkCategory>
{
	public void Configure(EntityTypeBuilder<StudentDiaryRemarkCategory> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentDiaryRemarkCategories", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.Name).HasMaxLength(80).IsRequired();
		builder.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("\"IsDeleted\" = false");
	}
}

public sealed class StudentDiaryRemarkEventConfiguration : IEntityTypeConfiguration<StudentDiaryRemarkEvent>
{
	public void Configure(EntityTypeBuilder<StudentDiaryRemarkEvent> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentDiaryRemarkEvents", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.Action).HasMaxLength(50).IsRequired();
		builder.Property(x => x.Details).HasMaxLength(300);
		builder.HasIndex(x => new { x.TenantId, x.RemarkId, x.OccurredAt });
	}
}
