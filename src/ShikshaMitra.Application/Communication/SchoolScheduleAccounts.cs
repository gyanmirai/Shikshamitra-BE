using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Portal;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public class SchoolScheduleAccounts(IRepository<StudentPortalAccountLink, Guid> links, IRepository<IdentityUser, Guid> users,
	IAsyncQueryableExecuter queries, ICurrentTenant tenant, NotificationPersonalStudentAccess studentAccess) : ITransientDependency
{
	internal async Task<List<SchoolScheduleInvitee>> ResolveAsync(List<CommunicationRecipientSnapshot> eligible, bool optional,
		bool captureEmail = false, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, string>>? personalization = null,
		IReadOnlySet<string>? requestedFields = null)
	{
		var students = eligible.Where(item => item.RecipientType is "Student" or "ParentGuardian")
			.Select(item => item.RecipientId).OfType<Guid>().Distinct().ToArray();
		var tenantId = tenant.Id;
		var accounts = (await queries.ToListAsync(
			from link in await links.GetQueryableAsync()
			join user in await users.GetQueryableAsync() on link.UserId equals user.Id
			where link.TenantId == tenantId && user.TenantId == tenantId && user.IsActive && Enumerable.Contains(students, link.StudentId)
			select new { link.StudentId, link.AccountType, link.UserId, user.Email, user.PhoneNumber })).ToLookup(item => item.StudentId);
		return eligible.Select(item =>
		{
			if (item.RecipientType is not ("Student" or "ParentGuardian") || item.RecipientId is not { } student)
				return WithRecipientDetails(new SchoolScheduleInvitee(item.RecipientId ?? item.UserId ?? item.Id, item.UserId, item.DisplayName, optional), item);
			var type = item.RecipientType == "Student" ? "student" : "guardian";
			var matches = accounts[student].Where(account => account.AccountType == type && (type == "student" || MatchesContact(item, account.Email, account.PhoneNumber)))
				.Select(account => account.UserId).Distinct().Take(2).ToArray();
			var key = $"{item.RecipientType}|{student:N}|{item.Email?.Trim().ToUpperInvariant()}|{Digits(item.MobileNumber)}";
			var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
			return WithRecipientDetails(new SchoolScheduleInvitee(id, matches.Length == 1 ? matches[0] : null, item.DisplayName, optional, student, type), item);
		}).ToList();

		SchoolScheduleInvitee WithRecipientDetails(SchoolScheduleInvitee invitee, CommunicationRecipientSnapshot item)
		{
			if (item.RecipientType == "ParentGuardian")
			{
				var presentation = RecipientPresentation.For(item);
				invitee = invitee with { GuardianDisplayName = presentation.Name,
					GuardianStudentName = requestedFields?.Contains("student_name") == true ? presentation.StudentName : null };
			}
			if (captureEmail && CommunicationEmailDelivery.Address(item.Email) is { Length: > 0 } address)
				invitee = invitee with { Email = address, EmailRecipientId = item.RecipientId };
			if (requestedFields is { Count: > 0 } && personalization?.GetValueOrDefault(item.Id) is { } fields)
				invitee = invitee with { Personalization = fields.Where(field => requestedFields.Contains(field.Key))
					.ToDictionary(field => field.Key, field => field.Value) };
			return invitee;
		}
	}

	internal async Task<Dictionary<Guid, bool>> GetActiveInboxAccountsAsync(IEnumerable<SchoolScheduleInvitee> recipients)
	{
		if (tenant.Id is not Guid tenantId) return [];
		var ids = recipients.Select(row => row.UserId).OfType<Guid>().Distinct().ToArray();
		if (ids.Length == 0) return [];
		var now = DateTimeOffset.UtcNow;
		var candidates = await queries.ToListAsync((await users.GetQueryableAsync())
			.Where(user => user.TenantId == tenantId && !user.IsDeleted && user.IsActive &&
				Enumerable.Contains(ids, user.Id))
			.Select(user => new
			{
				user.Id,
				user.LockoutEnabled,
				user.LockoutEnd,
				Verified = user.EmailConfirmed && !user.ShouldChangePasswordOnNextLogin &&
					user.Email != null && user.Email != ""
			}));
		return candidates.Where(user => !user.LockoutEnabled || user.LockoutEnd == null || user.LockoutEnd <= now)
			.ToDictionary(user => user.Id, user => user.Verified);
	}

	internal async Task<HashSet<(Guid Student, string Type)>> GetCurrentLinksAsync(Guid user)
	{
		var result = new HashSet<(Guid, string)>();
		if (tenant.Id is not { } tenantId) return result;
		foreach (var type in new[] { "student", "guardian" })
		{
			var owner = new NotificationSelfContext(tenantId, user);
			var query = await studentAccess.GetStudentIdsQueryAsync(owner, type);
			result.UnionWith((await queries.ToListAsync(query.Distinct())).Select(id => (id, type)));
		}
		return result;
	}

	internal static IEnumerable<SchoolSchedulePortalAssociation> Associations(SchoolScheduleInvitee item) =>
		item.PortalAssociations.Count > 0 ? item.PortalAssociations :
		item.PortalStudentId is { } student && item.PortalAccountType is { } type
			? [new SchoolSchedulePortalAssociation(student, type)] : [];

	internal static bool Includes(SchoolScheduleInvitee item, Guid user, HashSet<(Guid Student, string Type)> links) =>
		item.UserId == user && (!Associations(item).Any() ||
			Associations(item).Any(link => links.Contains((link.StudentId, link.AccountType))));

	internal static bool IncludesChild(SchoolScheduleInvitee item, Guid user, Guid student,
		HashSet<(Guid Student, string Type)> links, string? accountType = null) =>
		item.UserId == user && Associations(item).Any(link => link.StudentId == student &&
			(accountType == null || link.AccountType == accountType) && links.Contains((link.StudentId, link.AccountType)));

	private static bool MatchesContact(CommunicationRecipientSnapshot item, string? email, string? phone)
	{
		var digits = Digits(item.MobileNumber);
		return !string.IsNullOrWhiteSpace(item.Email) && string.Equals(item.Email.Trim(), email?.Trim(), StringComparison.OrdinalIgnoreCase) ||
			digits.Length >= 7 && digits == Digits(phone);
	}

	private static string Digits(string? value) => new((value ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
}
