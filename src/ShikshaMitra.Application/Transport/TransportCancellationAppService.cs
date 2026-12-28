using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;
using ShikshaMitra.Finance.Mobile;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport;

[Authorize, RemoteService(false)]
[ExposeServices(typeof(ITransportCancellationAppService), typeof(TransportCancellationAppService))]
public class TransportCancellationAppService(IRepository<TransportCancellationRequest, Guid> requests,
	IRepository<TransportApplication, Guid> applications, IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	TransportRequestLifecycleAccess access, TransportAcademicScope years, TransportPricingModelReader pricing,
	ITransportSettingsDependencyLock dependencyLock, StudentFeeStructureAppService finance,
	TransportSeatingWriter seating, IBackgroundJobManager backgroundJobs,
	NotificationSchoolTimeZone schoolTimeZone,
	TransportRequestDiscussionAppService discussion, TransportCancellationNotificationCapture notifications,
	IUnitOfWorkManager units) : ApplicationService, ITransportCancellationAppService
{
	internal const string ScheduledEndProperty = "TransportCancellationEndDate";

	public virtual async Task<TransportCancellationPreviewDto> PreviewFamilyAsync(Guid studentId, TransportCancellationPreviewInput input)
	{
		await access.RequireFamilyAsync(studentId);
		var active = await RequireActiveAsync(studentId, input.AcademicYearId);
		await ValidateDateAsync(input.AcademicYearId, active.Assignment, input.LastServiceDate);
		var facts = await finance.ReadTransportCancellationFinanceAsync(studentId, input.AcademicYearId, input.LastServiceDate,
			GuidGenerator.Create(), "Transport cancellation preview", false);
		return Preview(input.AcademicYearId, input.LastServiceDate, facts);
	}

	[UnitOfWork(true)]
	public virtual async Task<TransportCancellationDto> CreateFamilyAsync(Guid studentId, TransportCancellationCreateInput input)
	{
		var role = await access.RequireFamilyAsync(studentId);
		if (input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 500)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		await dependencyLock.AcquireAsync();
		if (await applications.AnyAsync(row => row.TenantId == CurrentTenant.Id && row.Id == input.RequestId))
			throw new BusinessException(TransportErrorCodes.ApplicationDuplicate);
		var existing = await requests.FindAsync(row => row.TenantId == CurrentTenant.Id && row.Id == input.RequestId);
		if (existing != null)
		{
			if (existing.StudentId != studentId || existing.AcademicYearId != input.AcademicYearId || existing.RequesterId != CurrentUser.Id ||
				existing.RequestedLastServiceDate != input.LastServiceDate || existing.Reason != input.Reason.Trim())
				throw new BusinessException(TransportErrorCodes.ApplicationDuplicate);
			return Map(existing, await FamilyFinanceViewAsync(role));
		}
		var active = await RequireActiveAsync(studentId, input.AcademicYearId);
		await ValidateDateAsync(input.AcademicYearId, active.Assignment, input.LastServiceDate);
		if (active.Member.GetProperty<DateTime?>(ScheduledEndProperty).HasValue ||
			await requests.AnyAsync(row => row.TenantId == CurrentTenant.Id && row.MemberId == active.Member.Id &&
				(row.Status == TransportApplicationStatus.Pending || row.Status == TransportApplicationStatus.Hold)))
			throw new BusinessException(TransportErrorCodes.ApplicationDuplicate);
		var request = new TransportCancellationRequest(input.RequestId, CurrentTenant.Id!.Value, input.AcademicYearId,
			active.Member.AcademicMediumId, studentId, active.Member.Id, active.Assignment.Id, active.Member.DisplayName,
			CurrentUser.Id!.Value, input.LastServiceDate, input.Reason);
		await requests.InsertAsync(request, autoSave: true);
		await notifications.CaptureAsync(request, CancellationSubmitted);
		var configuredReview = await notifications.CaptureAsync(request, CancellationReviewRequested);
		await discussion.AddFamilyActivityAsync(new(request.Id, studentId, request.AcademicYearId, request.AcademicMediumId, true, null),
			"Cancellation requested. " + request.Reason, role, notify: !configuredReview);
		return Map(request, await FamilyFinanceViewAsync(role));
	}

	public virtual async Task<PagedResultDto<TransportCancellationDto>> GetFamilyListAsync(Guid studentId, TransportCancellationListInput input)
	{
		var role = await access.RequireFamilyAsync(studentId);
		await years.RequireTenantYearAsync(input.AcademicYearId);
		var query = (await requests.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			row.AcademicYearId == input.AcademicYearId && row.StudentId == studentId);
		return await PageAsync(query, input, await FamilyFinanceViewAsync(role));
	}

	public virtual async Task<TransportCancellationDto> GetFamilyAsync(Guid studentId, Guid id)
	{
		var role = await access.RequireFamilyAsync(studentId);
		return Map(await RequireFamilyRequestAsync(studentId, id), await FamilyFinanceViewAsync(role));
	}

	[UnitOfWork(true)]
	public virtual async Task<TransportCancellationDto> WithdrawFamilyAsync(Guid studentId, Guid id)
	{
		var role = await access.RequireFamilyAsync(studentId);
		await dependencyLock.AcquireAsync();
		var row = await RequireFamilyRequestAsync(studentId, id);
		if (row.Status != TransportApplicationStatus.Cancelled)
		{
			row.Withdraw();
			await requests.UpdateAsync(row, autoSave: true);
			await notifications.CaptureAsync(row, CancellationWithdrawn);
			await discussion.AddFamilyActivityAsync(new(row.Id, studentId, row.AcademicYearId, row.AcademicMediumId, true, row.ReviewedById),
				"Cancellation request withdrawn.", role);
		}
		return Map(row, await FamilyFinanceViewAsync(role));
	}

	public virtual async Task<PagedResultDto<TransportCancellationDto>> GetStaffListAsync(TransportCancellationListInput input)
	{
		await access.RequireStaffYearAsync(input.AcademicYearId, false);
		return await PageAsync(await access.StaffCancellationsAsync(input.AcademicYearId), input, await StaffFinanceViewAsync());
	}

	public virtual async Task<TransportCancellationDto> GetStaffAsync(Guid yearId, Guid id) =>
		Map(await RequireStaffRequestAsync(yearId, id, false), await StaffFinanceViewAsync());

	public virtual async Task<TransportCancellationPreviewDto> PreviewStaffAsync(Guid id, TransportCancellationPreviewInput input)
	{
		var row = await RequireStaffRequestAsync(input.AcademicYearId, id, false);
		if (!row.IsOpen)
		{
			var canView = await StaffFinanceViewAsync();
			return new(row.AcademicYearId, input.LastServiceDate, row.FinanceStatus, canView ? row.FinanceOutstanding : null,
				canView ? row.FinanceCancelledAmount : null, canView ? row.FinancePrepaidCredit : null);
		}
		var active = await RequireActiveAsync(row.StudentId, row.AcademicYearId);
		await ValidateDateAsync(row.AcademicYearId, active.Assignment, input.LastServiceDate);
		var facts = await finance.ReadTransportCancellationFinanceAsync(row.StudentId, row.AcademicYearId, input.LastServiceDate,
			row.Id, row.Reason, true);
		if (!await AuthorizationService.IsGrantedAsync(TransportRequestLifecycleAccess.WritePermission))
			facts = facts with { CanApprove = false, PreviewToken = null };
		return Preview(row.AcademicYearId, input.LastServiceDate, facts);
	}

	public virtual async Task<TransportCancellationDto> DecideStaffAsync(Guid yearId, Guid id, TransportCancellationDecisionInput input)
	{
		using var work = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true,
			IsolationLevel = System.Data.IsolationLevel.Serializable }, requiresNew: true);
		await access.RequireStaffYearAsync(yearId, true);
		await dependencyLock.AcquireAsync();
		var row = await RequireStaffRequestAsync(yearId, id, true);
		if (!Enum.TryParse<TransportApplicationStatus>(input.Status, true, out var status) ||
			status is TransportApplicationStatus.Cancelled || !string.Equals(status.ToString(), input.Status, StringComparison.OrdinalIgnoreCase))
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		var requestedRemarks = string.IsNullOrWhiteSpace(input.Remarks) ? null : input.Remarks.Trim();
		if (row.IsOpen && (row.Status != status || row.Remarks != requestedRemarks))
		{
			if (status == TransportApplicationStatus.Approved) await ApproveAsync(row, input);
			else row.Decide(status, CurrentUser.Id!.Value, Clock.Now, input.Remarks);
			await requests.UpdateAsync(row, autoSave: true);
			var eventKey = status switch
			{
				TransportApplicationStatus.Approved => CancellationApproved,
				TransportApplicationStatus.Rejected => CancellationRejected,
				TransportApplicationStatus.Hold => CancellationOnHold,
				_ => CancellationSubmitted
			};
			var configured = await notifications.CaptureAsync(row, eventKey);
			await discussion.AddDecisionAsync(new(row.Id, row.StudentId, row.AcademicYearId, row.AcademicMediumId, true, CurrentUser.Id),
				$"Cancellation status: {row.Status}." + (row.Remarks == null ? "" : " " + row.Remarks), notify: !configured);
		}
		else if (row.Status != status || status == TransportApplicationStatus.Approved &&
			row.EffectiveLastServiceDate != input.EffectiveLastServiceDate)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		var result = Map(row, await StaffFinanceViewAsync());
		await work.CompleteAsync();
		return result;
	}

	private async Task ApproveAsync(TransportCancellationRequest row, TransportCancellationDecisionInput input)
	{
		if (input.EffectiveLastServiceDate is not DateOnly date) throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
		var active = await RequireActiveAsync(row.StudentId, row.AcademicYearId);
		if (active.Member.Id != row.MemberId || active.Member.GetProperty<DateTime?>(ScheduledEndProperty).HasValue)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		await ValidateDateAsync(row.AcademicYearId, active.Assignment, date);
		var today = await pricing.GetSchoolDateAsync(Clock.Now);
		var todayTimestamp = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		if (await assignments.AnyAsync(assignment => assignment.TenantId == CurrentTenant.Id && assignment.MemberId == row.MemberId &&
			assignment.AcademicYearId == row.AcademicYearId && assignment.EffectiveFrom > todayTimestamp &&
			(assignment.EffectiveTo == null || assignment.EffectiveTo > assignment.EffectiveFrom)))
			throw new BusinessException(TransportErrorCodes.ApplicationTransferChanged);

		var facts = await finance.ReadTransportCancellationFinanceAsync(row.StudentId, row.AcademicYearId, date, row.Id, row.Reason, true);
		if (!facts.CanApprove) throw new BusinessException(TransportErrorCodes.FeeConfigurationInvalid);
		var financeStatus = facts.Status;
		decimal? cancelled = facts.Cancelled, prepaid = facts.PrepaidCredit;
		if (facts.FeeHeadId is Guid headId)
		{
			var stopped = await finance.StopOptionalServiceForTransportAsync(row.StudentId,
				new OptionalServiceStopInput(row.AcademicYearId, headId, date, row.Reason, row.Id) { PreviewToken = input.PreviewToken });
			financeStatus = "Settled";
			cancelled = stopped.CancelledAmount;
			prepaid = stopped.PrepaidCredit;
		}
		var end = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var remarks = string.IsNullOrWhiteSpace(input.Remarks) ? row.Reason : input.Remarks.Trim();
		await seating.CloseAssignmentAsync(active.Assignment.Id, end);
		if (!active.Assignment.EffectiveTo.HasValue || active.Assignment.EffectiveTo.Value > end)
			active.Assignment.Close(end, remarks);
		await assignments.UpdateAsync(active.Assignment, autoSave: false);
		active.Member.SetProperty(ScheduledEndProperty, end);
		await members.UpdateAsync(active.Member, autoSave: false);
		var utcEnd = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), await schoolTimeZone.GetAsync());
		var delay = utcEnd - Clock.Now.ToUniversalTime();
		await backgroundJobs.EnqueueAsync(new TransportCancellationActivationArgs(CurrentTenant.Id!.Value, row.MemberId, end, remarks),
			delay: delay > TimeSpan.Zero ? delay : null);
		row.Approve(date, CurrentUser.Id!.Value, Clock.Now, input.Remarks, financeStatus, facts.Outstanding, cancelled, prepaid);
	}

	private async Task<(TransportMember Member, TransportMemberRouteAssignment Assignment)> RequireActiveAsync(Guid studentId, Guid yearId)
	{
		await years.RequireTenantYearAsync(yearId);
		var day = (await pricing.GetSchoolDateAsync(Clock.Now)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var memberQuery = (await members.GetQueryableAsync()).Where(member => member.TenantId == CurrentTenant.Id &&
			member.AcademicYearId == yearId && member.StudentId == studentId && member.MemberType == TransportMemberType.Student &&
			member.Status == TransportMemberStatus.Active);
		var assignmentQuery = (await assignments.GetQueryableAsync()).Where(assignment => assignment.TenantId == CurrentTenant.Id &&
			assignment.AcademicYearId == yearId && assignment.EffectiveFrom <= day && (assignment.EffectiveTo == null || assignment.EffectiveTo > day));
		var active = await AsyncExecuter.ToListAsync((from member in memberQuery
			join assignment in assignmentQuery on member.Id equals assignment.MemberId
			select new { Member = member, Assignment = assignment }).Take(2));
		if (active.Count != 1) throw new BusinessException(TransportErrorCodes.MemberNotFound);
		return (active[0].Member, active[0].Assignment);
	}

	private async Task ValidateDateAsync(Guid yearId, TransportMemberRouteAssignment assignment, DateOnly date)
	{
		var year = await years.RequireTenantYearAsync(yearId);
		var today = await pricing.GetSchoolDateAsync(Clock.Now);
		if (!TransportPricingModelReader.CoversDate(year, date) || date < today || date < DateOnly.FromDateTime(assignment.EffectiveFrom))
			throw new BusinessException(TransportErrorCodes.ApplicationDateInvalid);
	}

	private async Task<TransportCancellationRequest> RequireFamilyRequestAsync(Guid studentId, Guid id) =>
		await requests.FindAsync(row => row.TenantId == CurrentTenant.Id && row.StudentId == studentId && row.Id == id)
		?? throw new EntityNotFoundException(typeof(TransportCancellationRequest), id);

	private async Task<TransportCancellationRequest> RequireStaffRequestAsync(Guid yearId, Guid id, bool write)
	{
		await access.RequireStaffYearAsync(yearId, write);
		return await AsyncExecuter.FirstOrDefaultAsync((await access.StaffCancellationsAsync(yearId)).Where(row => row.Id == id))
			?? throw new EntityNotFoundException(typeof(TransportCancellationRequest), id);
	}

	private async Task<PagedResultDto<TransportCancellationDto>> PageAsync(IQueryable<TransportCancellationRequest> query,
		TransportCancellationListInput input, bool financeDetails)
	{
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		if (input.AcademicMediumId.HasValue) query = query.Where(row => row.AcademicMediumId == input.AcademicMediumId);
		if (!string.IsNullOrWhiteSpace(input.Status))
		{
			if (!Enum.TryParse<TransportApplicationStatus>(input.Status, true, out var status) ||
				!string.Equals(status.ToString(), input.Status, StringComparison.OrdinalIgnoreCase))
				throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
			query = query.Where(row => row.Status == status);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(row => row.StudentName.ToLower().Contains(search));
		}
		var count = await AsyncExecuter.LongCountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderByDescending(row => row.CreationTime).ThenByDescending(row => row.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		return new(count, rows.Select(row => Map(row, financeDetails)).ToArray());
	}

	private Task<bool> StaffFinanceViewAsync() => AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View);
	private async Task<bool> FamilyFinanceViewAsync(string role) => role == "Parent" &&
		await AuthorizationService.IsGrantedAsync(MobileFinancePermissions.View);

	private static TransportCancellationPreviewDto Preview(Guid yearId, DateOnly date, TransportCancellationFinanceFacts facts) =>
		new(yearId, date, facts.Status, facts.Outstanding, facts.Cancelled, facts.PrepaidCredit, facts.PreviewToken, facts.CanApprove);

	private static TransportCancellationDto Map(TransportCancellationRequest row, bool financeDetails) => new(row.Id, row.StudentId,
		row.AcademicYearId, row.AcademicMediumId, row.StudentName, row.MemberId, row.AssignmentId, row.RequestedLastServiceDate,
		row.Reason, row.Status.ToString(), row.CreationTime, row.ReviewedAt, row.ReviewedById, row.Remarks,
		row.EffectiveLastServiceDate, row.FinanceStatus, financeDetails ? row.FinanceOutstanding : null,
		financeDetails ? row.FinanceCancelledAmount : null, financeDetails ? row.FinancePrepaidCredit : null);
}
