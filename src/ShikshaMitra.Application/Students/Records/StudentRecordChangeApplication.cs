using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

/// <summary>Approval may remain valid while application reports a recoverable conflict.</summary>
[RemoteService(false)]
public class StudentRecordChangeApplication(IRepository<StudentRecordChange, Guid> changes,
	IRepository<StudentRecordChangeDecision, Guid> decisions, StudentRecordPayloadService payloads,
	StudentRecordsAccessService access, IPermissionChecker permissions, IdentityUserManager users,
	ICurrentPrincipalAccessor principals, StudentGuardianAccessReviewService guardianReviews) : ApplicationService, ITransientDependency
{
	public async Task ApplyOrScheduleAsync(Guid id)
	{
		const int maxAttempts = 3;
		for (var attempt = 1; attempt <= maxAttempts; attempt++)
		{
			try { await ApplyAttemptAsync(id); return; }
			catch (Exception exception) when (exception is AbpDbConcurrencyException || StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
			{
				if (attempt == maxAttempts) await MarkConflictAsync(id, "Students:Records:ConcurrencyConflict");
				else await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt));
			}
		}
	}

	private async Task ApplyAttemptAsync(Guid id)
	{
		var grAssignment = false;
		var dedicatedPlacement = false;
		try
		{
			Guid? photoStudentId;
			using (var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
			{
				photoStudentId = await AsyncExecuter.FirstOrDefaultAsync((await changes.GetQueryableAsync())
					.Where(x => x.Id == id && x.TenantId == CurrentTenant.Id && x.Section == "photo").Select(x => (Guid?)x.StudentId));
				await read.CompleteAsync();
			}
			using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true,
				IsolationLevel = photoStudentId.HasValue ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable }, requiresNew: true);
			if (photoStudentId.HasValue) await LazyServiceProvider.LazyGetRequiredService<IStudentPhotoChangeLock>().AcquireAsync(CurrentTenant.Id, photoStudentId.Value);
			var item = await changes.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			grAssignment = item.Section == StudentRecordGrNumberService.Section;
			var origin = item.GetProperty<string>("Origin");
			var divisionChange = origin == StudentRecordChangeAppService.DivisionChangeOrigin;
			var rollNumberChange = origin == StudentRecordChangeAppService.RollNumberChangeOrigin;
			dedicatedPlacement = divisionChange || rollNumberChange;
			if (item.Status is not ("Approved" or "Scheduled")) return;
			var now = new DateTimeOffset(Clock.Now.ToUniversalTime());
			await EnsureApplicationActorAsync(item);
			if (item.EffectiveAt > now)
			{
				if (item.Status == "Approved") item.Schedule();
				await changes.UpdateAsync(item);
				await work.CompleteAsync();
				return;
			}
			var portalPhoto = item.Section == "photo" && item.GetProperty<string>("Origin") == MobileStudentPhotoAppService.PortalOrigin;
			var portalStudent = portalPhoto
				? await LazyServiceProvider.LazyGetRequiredService<StudentPortalPhotoAuthority>().EnsureAsync(item.StudentId, true, item.RequestedBy)
				: null;
			if (!portalPhoto || item.RequiredApprovals > 0)
			{
				var allowed = await access.EnsureWritableAsync(item.StudentId, item.Section == "placement");
				if (StudentRecordVisibility.IsMasked(allowed.Policy, item.Section, await access.GetDatabaseRoleNamesAsync()))
					throw new BusinessException("Students:Records:RestrictedFields");
				var permission = item.RequiredApprovals > 0 ? ShikshaMitraSubmodulePermissions.Students.Records_Changes.Approve
					: ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create;
				if (!await permissions.IsGrantedAsync(permission)) throw new AbpAuthorizationException();
			}
			var before = portalStudent == null
				? await payloads.CaptureAsync(item.StudentId, item.Section, item.Section == "custom-details" ? item.BeforeJson : null)
				: StudentRecordPayloadService.CapturePhoto(portalStudent);
			if (StudentRecordPayloadService.Hash(before) != StudentRecordPayloadService.Hash(item.BeforeJson))
				throw new BusinessException("Students:Records:StaleSnapshot");
			if (rollNumberChange)
				await LazyServiceProvider.LazyGetRequiredService<StudentRecordPlacementService>().ApplyRollNumberChangeAsync(item.StudentId,
					JsonSerializer.Deserialize<StudentRecordPlacementPayload>(item.PayloadJson, StudentRecordPayloadService.JsonOptions)!, item.Reason);
			else await payloads.ApplyAsync(item.StudentId, item.Section, item.PayloadJson, item.Id, divisionChange);
			if (item.Section == "family")
			{
				var existingAccess = await guardianReviews.GetLinksAsync(item.StudentId);
				if (StudentFamilyContactSelection.RequiresAccessReview(before, item.PayloadJson, existingAccess.Select(link => link.Relationship).ToArray()))
					await guardianReviews.CaptureAsync(item.StudentId, item.Id, item.PolicyJson);
			}
			item.Apply(now);
			await changes.UpdateAsync(item);
			await work.CompleteAsync();
		}
		catch (BusinessException exception) { await MarkConflictAsync(id, exception.Code ?? "Students:Records:ValidationConflict"); }
		catch (AbpAuthorizationException) { await MarkConflictAsync(id, "Students:Records:AuthorityChanged"); }
		catch (Exception exception) when ((grAssignment || dedicatedPlacement) && IsUniqueConflict(exception))
		{ await MarkConflictAsync(id, "Students:Records:ConcurrencyConflict"); }
	}
	public async Task ApplyScheduledAsync(Guid id)
	{
		Guid actor;
		using (var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
		{
			var item = await changes.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
			if (item.Status is not ("Approved" or "Scheduled")) return;
			actor = item.RequestedBy;
			if (item.RequiredApprovals > 0)
			{
				var last = (await decisions.GetListAsync(x => x.ChangeId == id && x.TenantId == CurrentTenant.Id && x.Decision == "Approved"))
					.OrderByDescending(x => x.Stage).FirstOrDefault();
				if (last == null) throw new BusinessException("Students:Records:ApprovalMissing");
				actor = last.ActorId;
			}
			await read.CompleteAsync();
		}
		var user = await users.FindByIdAsync(actor.ToString());
		if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive)
		{
			await MarkConflictAsync(id, "Students:Records:AuthorityChanged");
			return;
		}
		var claims = new List<Claim> { new(AbpClaimTypes.UserId, actor.ToString()), new(AbpClaimTypes.UserName, user.UserName) };
		if (CurrentTenant.Id.HasValue) claims.Add(new(AbpClaimTypes.TenantId, CurrentTenant.Id.Value.ToString()));
		foreach (var role in await users.GetRolesAsync(user)) claims.Add(new(AbpClaimTypes.Role, role));
		using var identity = principals.Change(new ClaimsPrincipal(new ClaimsIdentity(claims, "RecordsScheduledCommand")));
		await ApplyOrScheduleAsync(id);
	}
	private async Task EnsureApplicationActorAsync(StudentRecordChange item)
	{
		if (item.RequiredApprovals == 0)
		{
			if (CurrentUser.Id != item.RequestedBy) throw new AbpAuthorizationException();
			return;
		}
		var history = await decisions.GetListAsync(x => x.ChangeId == item.Id && x.TenantId == CurrentTenant.Id && x.Decision == "Approved");
		var last = history.OrderByDescending(x => x.Stage).FirstOrDefault();
		var stages = JsonSerializer.Deserialize<List<StudentRecordsApprovalStage>>(item.ApprovalStagesJson, StudentRecordPayloadService.JsonOptions)!;
		if (last == null || history.Count != item.RequiredApprovals || last.Stage != item.RequiredApprovals - 1 ||
			last.ActorId != CurrentUser.Id || !stages[last.Stage].RoleNames.Intersect(await access.GetDatabaseRoleNamesAsync(), StringComparer.OrdinalIgnoreCase).Any())
			throw new AbpAuthorizationException();
	}
	private async Task MarkConflictAsync(Guid id, string code)
	{
		using var work = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var item = await changes.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
		if (item.Status is "Approved" or "Scheduled")
		{
			item.MarkConflict(code);
			await changes.UpdateAsync(item);
		}
		await work.CompleteAsync();
	}

	internal static bool IsUniqueConflict(Exception exception)
	{
		for (Exception? cause = exception; cause != null; cause = cause.InnerException)
			if (cause is DbException { SqlState: "23505" }) return true;
		return false;
	}
}
