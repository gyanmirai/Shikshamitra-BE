using System;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add)]
[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.StopOptionalService)]
public class TransportStudentDiscontinuationAppService(TransportStudentProfileAccess access,
	IRepository<TransportMember, Guid> members, IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportApplication, Guid> applications, ITransportSettingsDependencyLock dependencyLock,
	StudentFeeStructureAppService finance, TransportSeatingWriter seating, TransportPricingModelReader pricing,
	NotificationSchoolTimeZone timeZones, IBackgroundJobManager backgroundJobs,
	IDataProtectionProvider dataProtection, IUnitOfWorkManager units) : ApplicationService, ITransportStudentDiscontinuationAppService
{
	private IDataProtector Protector => dataProtection.CreateProtector("Transport.Student.Discontinuation.v1");

	public async Task<TransportDiscontinuationResult> PreviewAsync(Guid studentId, TransportDiscontinuationInput input)
	{
		var year = await AuthorizeAsync(studentId, input);
		var (source, member) = await LoadSourceAsync(studentId, input);
		await ValidateCurrentAsync(studentId, input, source, member, year);
		var plan = await finance.PlanTransportDiscontinuationAsync(FinanceRequest(studentId, input));
		if (plan.Outcome.Status == "Blocked") return Describe(input, plan.Outcome);
		var assertion = new PreviewAssertion(Command(studentId, input), Fingerprint(source, member, plan), Clock.Now.AddMinutes(20));
		return Describe(input, plan.Outcome, Protector.Protect(JsonSerializer.Serialize(assertion)));
	}

	public async Task<TransportDiscontinuationResult> ConfirmAsync(Guid studentId, TransportDiscontinuationInput input)
	{
		var acceptedAt = Clock.Now;
		using var unit = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
		await dependencyLock.AcquireAsync();
		var year = await AuthorizeAsync(studentId, input);
		var (source, member) = await LoadSourceAsync(studentId, input);
		var command = Command(studentId, input);
		if (source.GetDiscontinuation() is { } recorded)
		{
			if (recorded.RequestId != input.RequestId || recorded.CommandHash != command) throw Changed();
			await unit.CompleteAsync();
			return Describe(input, recorded.Finance);
		}
		PreviewAssertion? assertion;
		try { assertion = JsonSerializer.Deserialize<PreviewAssertion>(Protector.Unprotect(input.PreviewToken ?? "")); }
		catch (Exception exception) when (exception is CryptographicException or JsonException or ArgumentException)
		{ throw Changed(); }
		if (assertion == null || assertion.Command != command || assertion.Expires <= acceptedAt) throw Changed();
		await ValidateCurrentAsync(studentId, input, source, member, year);
		var request = FinanceRequest(studentId, input);
		var plan = await finance.PlanTransportDiscontinuationAsync(request);
		if (plan.Outcome.Status == "Blocked") throw new BusinessException(TransportErrorCodes.DiscontinuationBlocked)
			.WithData("Reason", plan.Outcome.BlockedReason ?? "Finance review is required.");
		if (assertion.Fingerprint != Fingerprint(source, member, plan)) throw Changed();
		// Both aggregates and the durable activation job are committed with the Finance owner's audit in one UOW.
		await finance.ApplyTransportDiscontinuationAsync(request, plan);
		source.Discontinue(new(input.RequestId, CurrentUser.Id!.Value, command, input.LastServiceDate,
			Clock.Now, input.Reason.Trim(), plan.Outcome));
		var end = source.EffectiveTo!.Value;
		await seating.CloseAssignmentAsync(source.Id, end);
		await assignments.UpdateAsync(source, autoSave: false);
		var schoolMidnight = input.LastServiceDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
		var utcMidnight = TimeZoneInfo.ConvertTimeToUtc(schoolMidnight, await timeZones.GetAsync());
		var now = Clock.Now.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(Clock.Now, DateTimeKind.Utc) : Clock.Now.ToUniversalTime();
		var delay = utcMidnight - now;
		await backgroundJobs.EnqueueAsync(new TransportDiscontinuationActivationArgs(CurrentTenant.Id!.Value, source.Id, input.RequestId),
			delay: delay > TimeSpan.Zero ? delay : null);
		await unit.CompleteAsync();
		return Describe(input, plan.Outcome);
	}

	private async Task<AcademicYear> AuthorizeAsync(Guid studentId, TransportDiscontinuationInput input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.Add);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.StopOptionalService);
		if (studentId == Guid.Empty || input.AcademicYearId == Guid.Empty || input.AssignmentId == Guid.Empty || input.RequestId == Guid.Empty ||
			string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 500) throw Changed();
		if (input.LastServiceDate == DateOnly.MaxValue) throw new BusinessException(TransportErrorCodes.DiscontinuationDateInvalid);
		return await access.EnsureAsync(studentId, input.AcademicYearId, "transport discontinuation");
	}

	private async Task<(TransportMemberRouteAssignment Source, TransportMember Member)> LoadSourceAsync(Guid studentId, TransportDiscontinuationInput input)
	{
		var source = await assignments.FindAsync(a => a.Id == input.AssignmentId && a.TenantId == CurrentTenant.Id &&
			a.AcademicYearId == input.AcademicYearId);
		var member = source == null ? null : await members.FindAsync(m => m.Id == source.MemberId && m.TenantId == CurrentTenant.Id &&
			m.AcademicYearId == input.AcademicYearId && m.StudentId == studentId && m.MemberType == TransportMemberType.Student);
		if (source == null || member == null) throw new AbpAuthorizationException();
		return (source, member);
	}

	private async Task ValidateCurrentAsync(Guid studentId, TransportDiscontinuationInput input, TransportMemberRouteAssignment source,
		TransportMember member, AcademicYear year)
	{
		var today = await pricing.GetSchoolDateAsync(Clock.Now);
		var yearStart = DateOnly.FromDateTime(year.StartDate);
		var yearEnd = DateOnly.FromDateTime(year.EndDate);
		if (input.LastServiceDate < today || input.LastServiceDate < yearStart || input.LastServiceDate > yearEnd ||
			input.LastServiceDate < DateOnly.FromDateTime(source.EffectiveFrom))
			throw new BusinessException(TransportErrorCodes.DiscontinuationDateInvalid);
		if (!source.IsCurrent || source.GetDiscontinuation() != null || DateOnly.FromDateTime(source.EffectiveFrom) > today ||
			member.Status != TransportMemberStatus.Active || member.CurrentRouteId != source.RouteId) throw Changed();
		var studentMembers = (await AsyncExecuter.ToListAsync((await members.GetQueryableAsync()).Where(m => m.TenantId == CurrentTenant.Id &&
			m.AcademicYearId == input.AcademicYearId && m.StudentId == studentId && m.MemberType == TransportMemberType.Student).Select(m => m.Id))).ToArray();
		var tomorrow = today.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		if (await assignments.AnyAsync(a => a.TenantId == CurrentTenant.Id && a.AcademicYearId == input.AcademicYearId &&
			a.Id != source.Id && Enumerable.Contains(studentMembers, a.MemberId) && (a.EffectiveTo == null || a.EffectiveTo >= tomorrow)) ||
			await applications.AnyAsync(a => a.TenantId == CurrentTenant.Id && a.AcademicYearId == input.AcademicYearId &&
				a.StudentId == studentId && a.MemberType == TransportMemberType.Student &&
				(a.Status == TransportApplicationStatus.Pending || a.Status == TransportApplicationStatus.Hold)))
			throw Changed().WithData("Reason", "Resolve the student's pending request or scheduled route change before discontinuing transport.");
	}

	private TransportStudentFeeDiscontinuationV1 FinanceRequest(Guid studentId, TransportDiscontinuationInput input) =>
		new(CurrentTenant.Id!.Value, input.AcademicYearId, studentId, input.AssignmentId, input.RequestId, input.LastServiceDate, input.Reason.Trim());

	private string Command(Guid studentId, TransportDiscontinuationInput input) => Hash(new
	{
		CurrentTenant.Id, ActorId = CurrentUser.Id, StudentId = studentId, input.AcademicYearId, input.AssignmentId,
		input.LastServiceDate, input.RequestId, Reason = input.Reason.Trim()
	});

	private static string Fingerprint(TransportMemberRouteAssignment source, TransportMember member, StudentFeeStructureAppService.TransportDiscontinuationPlan plan) =>
		Hash(new { source.Id, SourceStamp = source.ConcurrencyStamp, member.Status, MemberStamp = member.ConcurrencyStamp, plan.Fingerprint });

	private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
	private static BusinessException Changed() => new(TransportErrorCodes.DiscontinuationChanged);
	private static TransportDiscontinuationResult Describe(TransportDiscontinuationInput input, TransportDiscontinuationFinanceOutcome outcome, string? token = null) =>
		new(input.AssignmentId, input.LastServiceDate, input.LastServiceDate.AddDays(1), outcome.Status != "Blocked", outcome.Status,
			outcome.CancelledInstallmentCount, outcome.CancelledAmount, outcome.RetainedInstallmentCount, outcome.RetainedAmount,
			outcome.ReviewMessage, outcome.BlockedReason, token);
	private sealed record PreviewAssertion(string Command, string Fingerprint, DateTime Expires);
}
