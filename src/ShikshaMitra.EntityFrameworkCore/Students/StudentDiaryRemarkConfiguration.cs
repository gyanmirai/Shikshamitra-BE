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
		builder.Property(x => x.ParentComment).HasMaxLength(1000);
		builder.HasIndex(x => new { x.TenantId, x.StudentId, x.CreationTime });
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.StandardId, x.DivisionId });
	}
}
