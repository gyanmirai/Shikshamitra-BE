using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Academic.Curriculum;

public class PeriodLessonLogConfiguration : IEntityTypeConfiguration<PeriodLessonLog>
{
    internal const string TableName = ShikshaMitraConsts.AcademicDbTablePrefix + "PeriodLessonLogs";
    internal const string PeriodIndex = "UX_PeriodLessonLogs_Period";

    public void Configure(EntityTypeBuilder<PeriodLessonLog> builder)
    {
        builder.ToTable(TableName, ShikshaMitraConsts.DbSchema);
        builder.ConfigureByConvention();
        builder.Property(log => log.TenantId).IsRequired();
        builder.Property(log => log.TopicCovered).HasMaxLength(PeriodLessonLogRules.TopicMaxLength);
        builder.Property(log => log.MissedReason).HasMaxLength(PeriodLessonLogRules.ReasonMaxLength);
        builder.Property(log => log.Notes).HasMaxLength(PeriodLessonLogRules.NotesMaxLength);
        builder.HasIndex(log => new { log.TenantId, log.SchoolDate, log.TimetableId, log.SlotId, log.SubjectId, log.ScheduledTeacherKey })
            .IsUnique().HasDatabaseName(PeriodIndex);
    }
}
