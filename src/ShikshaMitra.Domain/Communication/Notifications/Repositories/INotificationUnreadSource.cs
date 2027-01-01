using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Transport;

namespace ShikshaMitra.Communication.Notifications;

/// <summary>Read-only school query roots for the badge. The inbox policy still determines visibility.</summary>
public interface INotificationUnreadSource
{
	Task<NotificationUnreadQueries> GetAsync();
}

public sealed record NotificationUnreadQueries(
	IQueryable<NotificationInboxItem> Items,
	IQueryable<NotificationDispatch> Dispatches,
	IQueryable<CommunicationTemplateRevision> Revisions,
	IQueryable<CommunicationCampaign> Campaigns,
	IQueryable<SchoolSchedule> Schedules,
	IQueryable<FamilyAppointment> Appointments,
	IQueryable<FamilySuggestion> Suggestions,
	IQueryable<FinanceAuditEvent> Audits,
	IQueryable<StudentPortalAccountLink> Links,
	IQueryable<Student> Students,
	IQueryable<StudentGuardianAccessReview> Reviews,
	IQueryable<StudentAppAccessRestriction> Restrictions,
	Lazy<NotificationTransportQueries> Transport);

public sealed record NotificationTransportQueries(
	IQueryable<TransportRequestMessage> Messages,
	IQueryable<TransportApplication> Applications,
	IQueryable<TransportCancellationRequest> Cancellations,
	IQueryable<StudentEnrollment> Enrollments,
	IQueryable<Standard> Standards,
	IQueryable<EducationMediumStage> Stages,
	IQueryable<EducationMedium> Mediums,
	IQueryable<EducationBoard> Boards);
