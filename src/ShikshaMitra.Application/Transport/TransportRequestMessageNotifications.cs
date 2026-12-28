using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportRequestMessageNotifications(IRepository<NotificationInboxItem, Guid> inbox,
	IRepository<StudentPortalAccountLink, Guid> links, IStudentRepository students,
	StudentPortalAccessService studentAccess, IRepository<EducationMedium, Guid> media,
	TransportOfficeRecipients officeRecipients) : ApplicationService, ITransientDependency
{
	internal async Task NotifyAsync(RequestSubject subject, TransportRequestMessage message)
	{
		if (CurrentTenant.Id is not Guid tenantId) throw new AbpAuthorizationException();
		if (message.SenderRole == "Staff")
		{
			var linked = await links.GetListAsync(row => row.TenantId == tenantId && row.StudentId == subject.StudentId);
			var student = await AsyncExecuter.FirstOrDefaultAsync((await students.GetQueryableWithoutAutoIncludesAsync())
				.Where(row => row.TenantId == tenantId && row.Id == subject.StudentId).Select(row => row.UserId));
			var recipients = linked.Select(row => row.UserId).Concat(student.HasValue ? [student.Value] : Array.Empty<Guid>()).Distinct();
			foreach (var userId in recipients.Where(id => id != message.SenderId))
			{
				try
				{
					var owned = (await studentAccess.GetStudentsForUserAsync(userId)).Where(row => row.StudentId == subject.StudentId).ToArray();
					if (owned.Length == 0) continue;
					var kind = owned.Any(row => row.AccountType == "guardian") ? "guardian" : "student";
					var kindQuery = subject.IsCancellation ? "&kind=cancellation" : "";
					await AddAsync(tenantId, userId, kind, subject, message.Id,
						$"/transport?studentId={subject.StudentId:D}&requestId={subject.Id:D}&academicYearId={subject.AcademicYearId:D}{kindQuery}");
				}
				catch (AbpAuthorizationException)
				{
					// A revoked or inactive account must not receive a private notification.
				}
			}
			return;
		}

		var medium = await media.FindAsync(row => row.TenantId == tenantId && row.Id == subject.AcademicMediumId);
		var scope = new NotificationSourceScopeDto(subject.AcademicYearId, medium?.EducationBoardId, subject.AcademicMediumId);
		var offices = await officeRecipients.ReadAsync(tenantId, scope, [], CancellationToken.None);
		var ids = offices.Where(row => row.UserId.HasValue).Select(row => row.UserId!.Value).Distinct().ToArray();
		if (subject.ReviewedById is Guid reviewerId && ids.Contains(reviewerId)) ids = [reviewerId];
		var path = subject.IsCancellation ? "/transport/application-management?view=cancellations&requestId="
			: "/transport/application-management?requestId=";
		foreach (var userId in ids.Where(id => id != message.SenderId))
			await AddAsync(tenantId, userId, "staff", subject, message.Id, path + subject.Id.ToString("D"));
	}

	private Task AddAsync(Guid tenantId, Guid userId, string kind, RequestSubject subject, Guid messageId, string link) =>
		inbox.InsertAsync(NotificationInboxItem.ForTransportRequestMessage(GuidGenerator.Create(), tenantId, userId,
			subject.StudentId, messageId, kind, link), autoSave: false);
}
