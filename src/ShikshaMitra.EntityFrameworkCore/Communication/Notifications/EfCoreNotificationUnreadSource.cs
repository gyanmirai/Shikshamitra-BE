using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Transport;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication.Notifications;

public sealed class EfCoreNotificationUnreadSource(IDbContextProvider<NotificationReadDbContext> contexts, ICurrentTenant tenant)
	: INotificationUnreadSource, ITransientDependency
{
	public async Task<NotificationUnreadQueries> GetAsync()
	{
		var school = tenant.Id;
		var db = await contexts.GetDbContextAsync();
		IQueryable<T> Query<T>() where T : class, IMultiTenant =>
			db.Set<T>().AsNoTracking().Where(row => row.TenantId == school);

		return new(Query<NotificationInboxItem>(), Query<NotificationDispatch>(), Query<CommunicationTemplateRevision>(),
			Query<CommunicationCampaign>(), Query<SchoolSchedule>(), Query<FamilyAppointment>(), Query<FamilySuggestion>(),
			Query<FinanceAuditEvent>(), Query<StudentPortalAccountLink>(), Query<Student>(), Query<StudentGuardianAccessReview>(),
			Query<StudentAppAccessRestriction>(), new(() => new NotificationTransportQueries(Query<TransportRequestMessage>(),
				Query<TransportApplication>(), Query<TransportCancellationRequest>(), Query<StudentEnrollment>(),
				Query<Standard>(), Query<EducationMediumStage>(), Query<EducationMedium>(), Query<EducationBoard>())));
	}
}
