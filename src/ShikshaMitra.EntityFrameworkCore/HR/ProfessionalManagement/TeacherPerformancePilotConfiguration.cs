using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.ProfessionalManagement;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.ProfessionalManagement;

public class TeacherPerformancePilotConfiguration :
	IEntityTypeConfiguration<TeacherPilotCohort>, IEntityTypeConfiguration<TeacherPilotMember>,
	IEntityTypeConfiguration<TeacherGrowthPlan>, IEntityTypeConfiguration<TeacherCpdClaim>,
	IEntityTypeConfiguration<TeacherCpdVerification>, IEntityTypeConfiguration<TeacherPilotCommandReceipt>,
	IEntityTypeConfiguration<SchoolCpdPeriod>, IEntityTypeConfiguration<SchoolCpdParticipant>,
	IEntityTypeConfiguration<SchoolCpdSession>
{
	public void Configure(EntityTypeBuilder<TeacherPilotCohort> builder)
	{
		ConfigureRecord(builder, "TeacherPilotCohorts");
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId }).IsUnique();
		builder.Property(x => x.Name).HasMaxLength(160);
		builder.Property(x => x.GoalPrompt).HasMaxLength(500);
		builder.Property(x => x.GujaratiPrompt).HasMaxLength(500);
		builder.Property(x => x.WorksheetReference).HasMaxLength(160);
	}

	public void Configure(EntityTypeBuilder<TeacherPilotMember> builder)
	{
		ConfigureRecord(builder, "TeacherPilotMembers");
		builder.HasOne<TeacherPilotCohort>().WithMany().HasForeignKey(x => new { x.TenantId, x.CohortId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.CohortId, x.TeacherEmployeeId }).IsUnique();
		builder.HasIndex(x => new { x.TenantId, x.CohortId, x.MentorEmployeeId });
		builder.Property(x => x.AssignmentReason).HasMaxLength(500);
		builder.Property(x => x.GoalPrompt).HasMaxLength(500);
		builder.Property(x => x.GujaratiPrompt).HasMaxLength(500);
	}

	public void Configure(EntityTypeBuilder<TeacherGrowthPlan> builder)
	{
		ConfigureRecord(builder, "TeacherGrowthPlans");
		builder.HasOne<TeacherPilotMember>().WithMany().HasForeignKey(x => new { x.TenantId, x.MemberId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.MemberId }).IsUnique();
		foreach (var property in new[] { nameof(TeacherGrowthPlan.Goal), nameof(TeacherGrowthPlan.Action), nameof(TeacherGrowthPlan.Support),
			nameof(TeacherGrowthPlan.ObservationContext), nameof(TeacherGrowthPlan.Strength), nameof(TeacherGrowthPlan.NextAction),
			nameof(TeacherGrowthPlan.TeacherContext), nameof(TeacherGrowthPlan.Handover), nameof(TeacherGrowthPlan.FollowUp),
			nameof(TeacherGrowthPlan.ClosureReason) })
			builder.Property(property).HasMaxLength(2000);
	}

	public void Configure(EntityTypeBuilder<TeacherCpdClaim> builder)
	{
		ConfigureRecord(builder, "TeacherCpdClaims");
		builder.HasOne<TeacherPilotMember>().WithMany().HasForeignKey(x => new { x.TenantId, x.MemberId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.MemberId, x.Status, x.CompletedOn });
		builder.HasIndex(x => new { x.TenantId, x.MemberId, x.SessionKey }).IsUnique()
			.HasFilter($"\"Status\" = {(int)TeacherCpdStatus.Verified}");
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.SessionKey }).IsUnique()
			.HasFilter($"\"Status\" = {(int)TeacherCpdStatus.Verified} AND \"EmployeeId\" IS NOT NULL");
		builder.HasIndex(x => new { x.TenantId, x.PeriodId, x.CompletedOn });
		builder.HasOne<SchoolCpdPeriod>().WithMany().HasForeignKey(x => new { x.TenantId, x.PeriodId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<SchoolCpdSession>().WithMany().HasForeignKey(x => new { x.TenantId, x.SessionId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.Property(x => x.ClassificationReference).HasMaxLength(160);
		builder.Property(x => x.Activity).HasMaxLength(160);
		builder.Property(x => x.Provider).HasMaxLength(160);
		builder.Property(x => x.SessionReference).HasMaxLength(160);
		builder.Property(x => x.SessionKey).HasMaxLength(64);
	}

	public void Configure(EntityTypeBuilder<SchoolCpdPeriod> builder)
	{
		ConfigureRecord(builder, "SchoolCpdPeriods", configureByConvention: false);
		builder.HasIndex(x => new { x.TenantId, x.BoardId, x.StartsOn }).IsUnique();
		builder.Property(x => x.PolicyReference).HasMaxLength(160);
	}

	public void Configure(EntityTypeBuilder<SchoolCpdParticipant> builder)
	{
		ConfigureRecord(builder, "SchoolCpdParticipants");
		builder.HasOne<SchoolCpdPeriod>().WithMany().HasForeignKey(x => new { x.TenantId, x.PeriodId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.PeriodId, x.EmployeeId, x.StartsOn }).IsUnique();
	}

	public void Configure(EntityTypeBuilder<SchoolCpdSession> builder)
	{
		ConfigureRecord(builder, "SchoolCpdSessions", configureByConvention: false);
		builder.Property(x => x.EvidenceReference).HasMaxLength(160);
		builder.Property(x => x.NominationReference).HasMaxLength(160);
	}

	public void Configure(EntityTypeBuilder<TeacherCpdVerification> builder)
	{
		ConfigureRecord(builder, "TeacherCpdVerifications");
		builder.HasOne<TeacherCpdClaim>().WithMany().HasForeignKey(x => new { x.TenantId, x.ClaimId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.ClaimId, x.Revision }).IsUnique();
		builder.Property(x => x.ProfileReference).HasMaxLength(160);
		builder.Property(x => x.EvidenceReference).HasMaxLength(160);
		builder.Property(x => x.Note).HasMaxLength(2000);
	}

	public void Configure(EntityTypeBuilder<TeacherPilotCommandReceipt> builder)
	{
		ConfigureRecord(builder, "TeacherPilotCommandReceipts");
		builder.HasIndex(x => new { x.TenantId, x.ActorId, x.RequestId }).IsUnique();
		builder.Property(x => x.Digest).HasMaxLength(64);
	}

	private static void ConfigureRecord<T>(EntityTypeBuilder<T> builder, string table, bool configureByConvention = true) where T : TeacherPilotRecord
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + table, ShikshaMitraConsts.DbSchema);
		if (configureByConvention) builder.ConfigureByConvention();
		builder.Property(x => x.TenantId).IsRequired();
		builder.Property(x => x.Revision).IsConcurrencyToken();
	}
}
