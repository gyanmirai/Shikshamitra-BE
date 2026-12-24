using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Notification.View)]
public class NotificationInfoAppService(
	IRepository<NotificationInfo, Guid> repository,
	HrNotificationAccess access)
	: ReadOnlyAppService<NotificationInfo, NotificationInfoDto, Guid, NotificationHistoryRequestDto>(repository),
		INotificationInfoAppService
{
	public override async Task<PagedResultDto<NotificationInfoDto>> GetListAsync(NotificationHistoryRequestDto input)
	{
		var school = await access.RequireSchoolAsync();
		await CheckGetListPolicyAsync();
		var query = (await CreateFilteredQueryAsync(input)).Where(x => x.TenantId == school);
		if (input.DeliveryStatus is { } status)
		{
			if (status is not ("PENDING" or "PROCESSING" or "FAILED" or "ACCEPTED" or "CANCELLED" or "UNCERTAIN"))
				throw new AbpValidationException("Choose a valid attendance email status.");
			query = query.Where(x => x.DeliveryStatus == status);
		}
		// Validate even on an empty page. ABP normally skips sorting if the count is zero.
		var ordered = ApplySorting(query, input);
		var count = await AsyncExecuter.CountAsync(query);
		if (count <= input.SkipCount)
			return new(count, []);
		var rows = ApplyPaging(ordered, input).Select(x => new NotificationInfoDto
		{
			Id = x.Id, ReceiverName = x.ReceiverName, ReceiverRole = x.ReceiverRole,
			NotificationTime = x.NotificationTime, NotificationType = x.NotificationType,
			AttendanceDate = x.AttendanceDate, DeliveryStatus = x.DeliveryStatus, IsDelivered = x.IsDelivered
		});
		return new(count, await AsyncExecuter.ToListAsync(rows));
	}

	public override async Task<NotificationInfoDto> GetAsync(Guid id)
	{
		await access.RequireSchoolAsync();
		return await base.GetAsync(id);
	}

	protected override IQueryable<NotificationInfo> ApplySorting(
		IQueryable<NotificationInfo> query, NotificationHistoryRequestDto input)
	{
		var sort = input.Sorting?.Trim().ToLowerInvariant();
		if (string.IsNullOrEmpty(sort) || sort == "notificationtime desc, id desc")
			return query.OrderByDescending(x => x.NotificationTime).ThenByDescending(x => x.Id);

		var parts = sort.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length > 2 || (parts.Length == 2 && parts[1] is not ("asc" or "desc")))
			throw InvalidSort();
		var descending = parts.Length == 2 && parts[1] == "desc";
		return parts[0] switch
		{
			"notificationtime" => Order(x => x.NotificationTime),
			"attendancedate" => Order(x => x.AttendanceDate),
			"deliverystatus" => Order(x => x.DeliveryStatus),
			"notificationtype" => Order(x => x.NotificationType),
			"receivername" => Order(x => x.ReceiverName),
			"receiverrole" => Order(x => x.ReceiverRole),
			"isdelivered" => Order(x => x.IsDelivered),
			"id" => descending ? query.OrderByDescending(x => x.Id) : query.OrderBy(x => x.Id),
			_ => throw InvalidSort()
		};

		IOrderedQueryable<NotificationInfo> Order<TKey>(Expression<Func<NotificationInfo, TKey>> key) =>
			descending ? query.OrderByDescending(key).ThenByDescending(x => x.Id) : query.OrderBy(key).ThenBy(x => x.Id);
		static AbpValidationException InvalidSort() => new("Choose a valid notification history sort.");
	}
}
