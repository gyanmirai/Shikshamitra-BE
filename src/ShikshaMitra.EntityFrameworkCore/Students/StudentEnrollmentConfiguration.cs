using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Students;

public class StudentEnrollmentConfiguration : IEntityTypeConfiguration<StudentEnrollment>
{
	public void Configure(EntityTypeBuilder<StudentEnrollment> builder)
	{
		ConfigureRecord(builder);
		builder.HasOne<ShikshaMitra.Students.Student>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<StudentOnboardingCase>().WithMany().HasForeignKey(x => x.OnboardingCaseId).OnDelete(DeleteBehavior.Restrict);
	}

	internal static void ConfigureRecord(EntityTypeBuilder<StudentEnrollment> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentEnrollments", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);
		builder.Property(x => x.AttendanceStartDate).HasColumnType("date");
		builder.Property(x => x.AdmissionEffectiveDate).HasColumnType("date");
		builder.Property(x => x.AttendancePlacementHistoryJson).IsRequired().HasDefaultValue("[]");
		builder.PrimitiveCollection(x => x.AttendancePlacementDivisionIds).IsRequired();
		builder.HasIndex(x => x.AttendancePlacementDivisionIds).HasMethod("gin")
			.HasDatabaseName("IX_StudentEnrollment_AttendancePlacementDivisions");
		builder.HasIndex(x => new { x.TenantId, x.StudentId, x.AcademicYearId }).IsUnique();
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.StandardId, x.DivisionId });
		builder.HasIndex(x => new { x.TenantId, x.OnboardingCaseId })
			.IsUnique()
			.HasFilter("\"OnboardingCaseId\" IS NOT NULL");
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.DivisionId, x.RollNumber })
			.IsUnique()
			.HasFilter("\"IsActive\" = true AND \"DivisionId\" IS NOT NULL AND \"RollNumber\" IS NOT NULL");
	}
}
