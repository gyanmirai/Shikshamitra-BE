using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Students;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Students;

public class StudentMyDayNoteConfiguration : IEntityTypeConfiguration<StudentMyDayNote>
{
    public void Configure(EntityTypeBuilder<StudentMyDayNote> builder)
    {
        builder.ToTable("AppStudentMyDayNotes", ShikshaMitraConsts.DbSchema);
        builder.ConfigureByConvention();
        builder.Property(x => x.Text).HasMaxLength(500).IsRequired();
        builder.HasOne<Student>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.TenantId, x.StudentId, x.PreparationDate });
    }
}

public class StudentMyDayAcknowledgementConfiguration : IEntityTypeConfiguration<StudentMyDayAcknowledgement>
{
    public void Configure(EntityTypeBuilder<StudentMyDayAcknowledgement> builder)
    {
        builder.ToTable("AppStudentMyDayAcknowledgements", ShikshaMitraConsts.DbSchema);
        builder.ConfigureByConvention();
        builder.Property(x => x.TaskType).HasMaxLength(24).IsRequired();
        builder.Property(x => x.TaskId).HasMaxLength(64).IsRequired();
        builder.HasOne<Student>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.TenantId, x.StudentId, x.PreparationDate, x.TaskType, x.TaskId }).IsUnique();
    }
}
