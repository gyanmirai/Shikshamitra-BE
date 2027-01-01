using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Portal;

/// <summary>Resolves persisted portal and legacy student-self associations within the current tenant.</summary>
[Authorize]
[RemoteService(false)]
public class StudentPortalAccessService(
	IRepository<StudentPortalAccountLink, Guid> links,
	IRepository<IdentityUser, Guid> users,
	IStudentRepository students,
	IDataFilter dataFilter,
	StudentAppAccessEnforcement appAccess) : ApplicationService, ITransientDependency
{
	public Task<IReadOnlyList<StudentPortalAccountDto>> GetMyStudentsAsync() => GetStudentsForUserAsync(CurrentUser.Id);

	internal Task<IReadOnlyList<StudentPortalAccountDto>> GetStudentsForUserAsync(Guid? userId) =>
		GetAssociationsAsync(userId, enforceAppAccess: true);

	internal Task<IReadOnlyList<StudentPortalAccountDto>> GetDeliveryAssociationsAsync(Guid userId) =>
		GetAssociationsAsync(userId, enforceAppAccess: false);

	internal static bool IsVerifiedAccount(IdentityUser? user) => user is { IsActive: true, EmailConfirmed: true,
		ShouldChangePasswordOnNextLogin: false } && !string.IsNullOrWhiteSpace(user.Email);

	private async Task<IReadOnlyList<StudentPortalAccountDto>> GetAssociationsAsync(Guid? userId, bool enforceAppAccess, Guid? studentId = null)
	{
		if (!CurrentTenant.Id.HasValue || !userId.HasValue) throw new AbpAuthorizationException();
		var user = await users.FindAsync(x => x.Id == userId.Value && x.TenantId == CurrentTenant.Id);
		if (user == null || !IsVerifiedAccount(user)) throw new AbpAuthorizationException();

		var activeLinks = await links.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == user.Id && (!studentId.HasValue || x.StudentId == studentId.Value) &&
			(x.AccountType == "guardian" || (x.AccountType == "student" && x.Relationship == "self")));
		var studentQuery = await students.GetQueryableAsync();
		// Association lists need names, not the Student aggregate's auto-included relationships.
		var selfStudents = await AsyncExecuter.ToListAsync(studentQuery.Where(x => x.TenantId == CurrentTenant.Id && x.UserId == user.Id &&
			(!studentId.HasValue || x.Id == studentId.Value) && x.Status != StudentLifeCycleStatusEnum.Left)
			.Select(x => new PersonalStudent { Id = x.Id, FirstName = x.FirstName, LastName = x.LastName }));
		List<Guid> selfLinkHistory;
		// A soft-deleted explicit self link must not regain access through Student.UserId.
		// Tenant filtering remains enabled while inspecting revocations.
		using (dataFilter.Disable<ISoftDelete>())
			selfLinkHistory = await AsyncExecuter.ToListAsync((await links.GetQueryableAsync())
				.Where(x => x.TenantId == CurrentTenant.Id && x.UserId == user.Id && (!studentId.HasValue || x.StudentId == studentId.Value) &&
					x.AccountType == "student" && x.Relationship == "self").Select(x => x.StudentId));

		var linkedIds = activeLinks.Select(x => x.StudentId).Distinct().ToArray();
		var linkedStudents = linkedIds.Length == 0 ? [] :
			await AsyncExecuter.ToListAsync(studentQuery.Where(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(linkedIds, x.Id) && x.Status != StudentLifeCycleStatusEnum.Left)
				.Select(x => new PersonalStudent { Id = x.Id, FirstName = x.FirstName, LastName = x.LastName }));
		var result = new List<StudentPortalAccountDto>();
		List<StudentAppAccessRestriction> off = [];
		if (enforceAppAccess)
		{
			var studentIds = linkedIds.Concat(selfStudents.Select(x => x.Id)).Distinct().ToArray();
			if (studentIds.Length > 0)
			off = await AsyncExecuter.ToListAsync((await appAccess.GetOffRestrictionsAsync(CurrentTenant.Id))
				.Where(x => Enumerable.Contains(studentIds, x.StudentId) && (x.UserId == null || x.UserId == user.Id)));
		}
		foreach (var link in activeLinks)
		{
			var student = linkedStudents.FirstOrDefault(x => x.Id == link.StudentId);
			var blocked = off.Any(x => x.StudentId == link.StudentId &&
				(link.AccountType == "student" && x.UserId == null ||
					link.Relationship is "father" or "mother" && x.UserId == user.Id));
			if (student != null && !blocked)
				result.Add(Map(student, user, link.AccountType, link.Relationship));
		}
		foreach (var student in selfStudents)
			if (!selfLinkHistory.Contains(student.Id) && !off.Any(x => x.StudentId == student.Id && x.UserId == null))
				result.Add(Map(student, user, "student", "self"));
		return result;
	}

	public Task<Student> ResolveStudentAsync(Guid? studentId)
	{
		var read = studentId.HasValue ? StudentProfileReadContext.Get(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id, studentId.Value) : null;
		return read == null ? ResolveStudentForUserAsync(CurrentUser.Id, studentId) :
			read.ReadAsync("portal:authorized-student", () => ResolveStudentForUserAsync(CurrentUser.Id, studentId));
	}

	internal async Task<Student> ResolveStudentForUserAsync(Guid? userId, Guid? studentId)
	{
		var owned = await GetAssociationsAsync(userId, enforceAppAccess: true, studentId: studentId);
		if (owned.Count == 0) throw new AbpAuthorizationException();
		if (owned.Select(x => x.StudentId).Distinct().Count() != 1)
			throw new BusinessException(StudentOnboardingErrorCodes.PortalAccountInvalid).WithData("Reason", "Select one linked student.");
		return await AsyncExecuter.FirstOrDefaultAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(x => x.Id == owned[0].StudentId && x.TenantId == CurrentTenant.Id))
			?? throw new AbpAuthorizationException();
	}

	private sealed class PersonalStudent
	{
		public Guid Id { get; init; }
		public string? FirstName { get; init; }
		public string? LastName { get; init; }
	}

	private static StudentPortalAccountDto Map(PersonalStudent student, IdentityUser user, string accountType, string relationship) => new()
	{
		StudentId = student.Id, UserId = user.Id,
		StudentName = string.Join(" ", new[] { student.FirstName, student.LastName }.Where(x => !string.IsNullOrWhiteSpace(x))),
		AccountType = accountType, Relationship = relationship, Email = user.Email,
		EmailConfirmed = user.EmailConfirmed, IsActive = user.IsActive
	};
}
