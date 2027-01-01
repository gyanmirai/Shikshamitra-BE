using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore.Communication;
using ShikshaMitra.EntityFrameworkCore.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore.Configurations;
using ShikshaMitra.EntityFrameworkCore.Finance.Audit;
using ShikshaMitra.EntityFrameworkCore.Students;
using ShikshaMitra.EntityFrameworkCore.Transport;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore;

/// <summary>Owner-scoped badge queries with live family, Finance and Transport visibility.</summary>
[ConnectionStringName("Default")]
public class NotificationReadDbContext(DbContextOptions<NotificationReadDbContext> options)
	: AbpDbContext<NotificationReadDbContext>(options)
{
	protected override void OnModelCreating(ModelBuilder builder)
	{
		builder.ConfigureIdentity();
		using (builder.Model.DelayConventions())
		{
			AuthenticationDbContext.ConfigurePortalAccess(builder);
			builder.ApplyConfiguration(new StudentGuardianAccessReviewConfiguration());
			builder.ApplyConfiguration(new FamilyAppointmentConfiguration());
			builder.ApplyConfiguration(new FamilySuggestionConfiguration());
			builder.ApplyConfiguration(new SchoolScheduleConfiguration());
			builder.ApplyConfiguration(new FinanceAuditEventConfiguration());
			ConfigureTransport(builder);

			// The badge joins by scalar keys. Avoid discovering delivery, campaign and template graphs.
			builder.Entity<NotificationInboxItem>();
			builder.Entity<NotificationDispatch>();
			builder.Entity<CommunicationTemplateRevision>();
			var campaigns = builder.Entity<CommunicationCampaign>();
			CommunicationCampaignConfiguration.ConfigureRecord(campaigns);
			campaigns.Ignore(x => x.Priority);
			campaigns.Ignore(x => x.AnnouncementType);
		}
		base.OnModelCreating(builder);
		// ABP makes tenant IDs nullable by convention. Configure required composite keys afterwards.
		builder.ApplyConfiguration(new NotificationInboxItemConfiguration());
		NotificationDispatchConfiguration.ConfigureRecord(builder.Entity<NotificationDispatch>());
		NotificationTemplateRevisionConfiguration.ConfigureRecord(builder.Entity<CommunicationTemplateRevision>());
		ScopedModelFilters.Verify(builder);
	}

	private static void ConfigureTransport(ModelBuilder builder)
	{
		builder.ApplyConfiguration(new TransportRequestMessageConfiguration());
		builder.ApplyConfiguration(new TransportApplicationConfiguration());
		builder.ApplyConfiguration(new TransportCancellationRequestConfiguration());
		StudentEnrollmentConfiguration.ConfigureRecord(builder.Entity<StudentEnrollment>());
		// Historical enrollment checks need hierarchy keys, never the auto-included school graph.
		var standard = builder.Entity<Standard>();
		AcademicSetupsConfiguration.ConfigureStandardColumns(standard);
		standard.Ignore(x => x.EducationMediumStage);
		standard.Ignore(x => x.Divisions);
		standard.Ignore(x => x.Shift);
		var stage = builder.Entity<EducationMediumStage>();
		AcademicSetupsConfiguration.ConfigureStageColumns(stage);
		stage.Ignore(x => x.EducationMedium);
		stage.Ignore(x => x.Standards);
		var medium = builder.Entity<EducationMedium>();
		AcademicSetupsConfiguration.ConfigureMediumColumns(medium);
		medium.Ignore(x => x.EducationBoard);
		medium.Ignore(x => x.EducationMediumStages);
		var board = builder.Entity<EducationBoard>();
		AcademicSetupsConfiguration.ConfigureBoardColumns(board);
		board.Ignore(x => x.AcademicYear);
		board.Ignore(x => x.EducationMediums);
	}

	// ABP completes a read unit of work with an empty save.
	public override int SaveChanges(bool acceptAllChangesOnSuccess)
	{
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
		if (ChangeTracker.HasChanges()) throw new NotSupportedException("The notification badge is read-only.");
		return 0;
	}

	public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(SaveChanges(acceptAllChangesOnSuccess));
	}
}
