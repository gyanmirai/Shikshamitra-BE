using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Transport;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class NotificationReadModel_Tests
{
	[Fact]
	public void Badge_uses_the_same_columns_and_school_filters_without_loading_delivery_graphs()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var badge = new NotificationReadDbContext(Options<NotificationReadDbContext>());
		using var main = new ShikshaMitraDbContext(Options<ShikshaMitraDbContext>());
		Type[] roots = [typeof(NotificationInboxItem), typeof(NotificationDispatch), typeof(CommunicationTemplateRevision),
			typeof(CommunicationCampaign), typeof(SchoolSchedule), typeof(FamilyAppointment), typeof(FamilySuggestion),
			typeof(FinanceAuditEvent), typeof(Student), typeof(StudentPortalAccountLink), typeof(StudentGuardianAccessReview),
			typeof(StudentAppAccessRestriction), typeof(TransportRequestMessage), typeof(TransportApplication),
			typeof(TransportCancellationRequest), typeof(StudentEnrollment), typeof(Standard), typeof(EducationMediumStage),
			typeof(EducationMedium), typeof(EducationBoard)];
		foreach (var root in roots) Assert.NotNull(badge.Model.FindEntityType(root));
		Assert.Null(badge.Model.FindEntityType(typeof(NotificationIntent)));
		Assert.Null(badge.Model.FindEntityType(typeof(StudentOnboardingCase)));
		Assert.Null(badge.Model.FindEntityType(typeof(AcademicYear)));
		Assert.Null(badge.Model.FindEntityType(typeof(Division)));
		EmployeeDirectoryModel_Tests.VerifyMappings(main.Model, badge.Model, nameof(NotificationReadDbContext));
	}

	[Fact]
	public async Task Badge_cannot_save_a_read_receipt()
	{
		using var db = new NotificationReadDbContext(Options<NotificationReadDbContext>());
		Assert.Equal(0, await db.SaveChangesAsync());
		var item = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), "Test", "Test", null, null);
		db.ChangeTracker.AutoDetectChangesEnabled = false;
		db.Attach(item);
		item.MarkRead(DateTimeOffset.UtcNow);
		Assert.Throws<NotSupportedException>(() => db.SaveChanges());
		await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
	}

	private static DbContextOptions<T> Options<T>() where T : DbContext => new DbContextOptionsBuilder<T>().UseNpgsql().Options;
}
