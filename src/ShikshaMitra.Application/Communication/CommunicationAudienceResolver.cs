using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public interface ICommunicationAudienceResolver
{
	Task<CommunicationAudienceResolutionResult> ResolveAsync(Guid campaignId, CommunicationAudienceDefinitionDto audience,
		Guid? academicYearId = null, UserScopeContext? scope = null, bool includeEmailAudience = false,
		bool includeAnnouncementFields = false);
}

public class CommunicationAudienceResolutionResult
{
	public List<CommunicationRecipientSnapshot> Recipients { get; set; } = new();
	public List<string> Issues { get; set; } = new();
	public List<string> BlockingIssues { get; set; } = new();
	public int GroupRecipientCount { get; set; }
	public int ExplicitRecipientCount { get; set; }
	public int FilterMatchedCount { get; set; }
	public bool HasInvalidAcademicScope { get; set; }
	internal Dictionary<Guid, IReadOnlyDictionary<string, string>> AnnouncementFields { get; } = new();
}

public partial class CommunicationAudienceResolver(
	IGroupAppService groupAppService,
	IGroupRepository groupRepository,
	IRepository<IdentityUser, Guid> userRepository,
	IStudentRepository studentRepository,
	IEmployeeRepository employeeRepository,
	EmployeeOrganizationScopeResolver organizationResolver,
	EmployeeOrganizationScopeLookupReader organizationLookup,
	IRepository<EducationBoard, Guid> boardRepository,
	IRepository<EducationMedium, Guid> mediumRepository,
	IRepository<Standard, Guid> standardRepository,
	IRepository<Division, Guid> divisionRepository,
	IRepository<StudentEnrollment, Guid> enrollmentRepository,
	IRepository<HouseSettings, Guid> houseRepository,
	IRepository<EmployeeOrganizationAssignment, Guid> employeeOrganizationAssignmentRepository,
	IGuidGenerator guidGenerator,
	ICurrentTenant currentTenant,
	IDataFilter dataFilter,
	IAsyncQueryableExecuter asyncExecuter)
	: ICommunicationAudienceResolver, ITransientDependency
{
	private readonly EmployeeOrganizationScopeResolver _announcementOrganizationResolver = organizationResolver;
	private readonly EmployeeOrganizationScopeLookupReader _announcementOrganizationLookup = organizationLookup;
	private readonly IRepository<EducationBoard, Guid> _announcementBoards = boardRepository;
	private readonly IRepository<EducationMedium, Guid> _announcementMediums = mediumRepository;
	private readonly IRepository<Standard, Guid> _announcementStandards = standardRepository;
	private readonly IRepository<Division, Guid> _announcementDivisions = divisionRepository;
	private readonly IEmployeeRepository _employees = employeeRepository;
	private readonly IAsyncQueryableExecuter _queries = asyncExecuter;
	private readonly IRepository<StudentEnrollment, Guid> _announcementEnrollments = enrollmentRepository;
	private readonly IRepository<HouseSettings, Guid> _announcementHouses = houseRepository;
	private readonly IRepository<EmployeeOrganizationAssignment, Guid> _announcementEmployeeOrganizations = employeeOrganizationAssignmentRepository;
	public async Task<CommunicationAudienceResolutionResult> ResolveAsync(Guid campaignId, CommunicationAudienceDefinitionDto audience,
		Guid? academicYearId = null, UserScopeContext? scope = null, bool includeEmailAudience = false,
		bool includeAnnouncementFields = false)
	{
		if (audience.AutoGroup is { } auto)
		{
			var autoResult = await ResolveAnnouncementAutoGroupAsync(campaignId, auto, academicYearId, scope, includeEmailAudience);
			if (includeAnnouncementFields && autoResult.BlockingIssues.Count == 0)
				await PopulateAnnouncementFieldsAsync(autoResult, academicYearId, scope, autoResult.Recipients);
			return autoResult;
		}

		var result = new CommunicationAudienceResolutionResult();
		var recipients = new Dictionary<string, CommunicationRecipientSnapshot>(StringComparer.OrdinalIgnoreCase);

		foreach (var explicitRecipient in NormalizeExplicitRecipients(audience.ExplicitRecipients))
		{
			AddRecipient(recipients, CreateRecipient(
				campaignId,
				explicitRecipient.RecipientType,
				explicitRecipient.RecipientId,
				explicitRecipient.UserId,
				explicitRecipient.DisplayName,
				explicitRecipient.Email,
				explicitRecipient.MobileNumber,
				explicitRecipient.PreferredLanguageCode,
				explicitRecipient.IsParentDefault));
		}

		result.ExplicitRecipientCount = recipients.Count;
		HashSet<Guid> explicitSnapshotIds = includeAnnouncementFields ? recipients.Values.Select(recipient => recipient.Id).ToHashSet() : [];

		var groupIds = audience.GroupIds.Distinct().ToList();
		if (academicYearId.HasValue && groupIds.Count > 0)
		{
			var requestedGroups = groupIds;
			var groups = await groupRepository.GetQueryableAsync();
			groupIds = await _queries.ToListAsync(groups.Where(group => group.AcademicYearId == academicYearId
				&& Enumerable.Contains(requestedGroups, group.Id)).Select(group => group.Id));
			if (groupIds.Count != requestedGroups.Count)
				result.BlockingIssues.Add("Select audience groups from the campaign academic year.");
		}

		var groupUsers = new HashSet<Guid>();
		var groupStudents = new HashSet<Guid>();
		foreach (var groupId in groupIds)
		{
			if (!includeEmailAudience && !audience.ParentsFirst && !audience.IncludeStudentsWhenEligible)
			{
				groupUsers.UnionWith(await groupAppService.GetGroupMembersAsync(groupId));
				continue;
			}
			var members = await groupAppService.GetGroupAudienceAsync(groupId);
			groupUsers.UnionWith(members.EmployeeUserIds);
			groupStudents.UnionWith(members.StudentIds);
		}

		var userIds = audience.UserIds.Concat(groupUsers).Distinct().ToList();
		if (academicYearId.HasValue && userIds.Count > 0)
			userIds = await FilterStudentUsersAsync(userIds, academicYearId.Value, scope);

		result.GroupRecipientCount = userIds.Count(groupUsers.Contains);
		await AddIdentityUsersAsync(campaignId, recipients, userIds, result);
		await AddEmployeesAsync(campaignId, recipients, audience.EmployeeIds.Distinct().ToList(), result);
		await AddStudentAudienceAsync(campaignId, recipients, audience, result, groupStudents, academicYearId, scope, includeEmailAudience);

		if (audience.ParentGuardianIds.Count > 0)
		{
			result.BlockingIssues.Add("Parent/guardian IDs are not a stable source entity yet; select students or explicit recipients for parent-first delivery.");
		}

		AddUnsupportedAudienceIssues(audience, result);

		result.Recipients = recipients.Values.ToList();
		if (includeAnnouncementFields && result.BlockingIssues.Count == 0)
			await PopulateAnnouncementFieldsAsync(result, academicYearId, scope,
				result.Recipients.Where(recipient => !explicitSnapshotIds.Contains(recipient.Id)).ToList());
		return result;
	}

	private async Task<List<Guid>> FilterStudentUsersAsync(List<Guid> userIds, Guid yearId, UserScopeContext? scope)
	{
		if (scope == null) return [];

		using var includeArchivedPlacements = dataFilter.Disable<ISoftDelete>();
		var students = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
		var visibleStudentUsers = CommunicationAcademicAudience.InYear(students, yearId, scope)
			.Where(student => !student.IsDeleted && student.UserId.HasValue).Select(student => student.UserId!.Value);
		var excluded = await _queries.ToListAsync(students
			.Where(student => student.UserId.HasValue && Enumerable.Contains(userIds, student.UserId.Value)
				&& !visibleStudentUsers.Contains(student.UserId.Value))
			.Select(student => student.UserId!.Value)
			.Distinct());
		var excludedIds = excluded.ToHashSet();
		return userIds.Where(id => !excludedIds.Contains(id)).ToList();
	}

	private async Task AddIdentityUsersAsync(
		Guid campaignId,
		Dictionary<string, CommunicationRecipientSnapshot> recipients,
		List<Guid> userIds,
		CommunicationAudienceResolutionResult result)
	{
		if (userIds.Count == 0)
		{
			return;
		}

		var userQuery = await userRepository.GetQueryableAsync();
		var users = await _queries.ToListAsync(userQuery.Where(x => userIds.Contains(x.Id)));
		var foundIds = users.Select(x => x.Id).ToHashSet();

		foreach (var user in users)
		{
			AddRecipient(recipients, CreateRecipient(
				campaignId,
				"User",
				user.Id,
				user.Id,
				BuildUserDisplayName(user),
				user.Email,
				user.PhoneNumber,
				"en",
				false));
		}

		foreach (var missingUserId in userIds.Where(x => !foundIds.Contains(x)))
		{
			result.Issues.Add($"Identity user {missingUserId} was not found and was excluded from the audience.");
		}
	}

	private async Task AddEmployeesAsync(
		Guid campaignId,
		Dictionary<string, CommunicationRecipientSnapshot> recipients,
		List<Guid> employeeIds,
		CommunicationAudienceResolutionResult result)
	{
		if (employeeIds.Count == 0)
		{
			return;
		}

		var employeeQuery = await _employees.GetQueryableAsync();
		var employees = await _queries.ToListAsync(employeeQuery.Where(x => employeeIds.Contains(x.Id)));
		var foundIds = employees.Select(x => x.Id).ToHashSet();

		foreach (var employee in employees)
		{
			AddRecipient(recipients, CreateRecipient(
				campaignId,
				"Employee",
				employee.Id,
				employee.UserId,
				employee.EmployeeName.IsNullOrWhiteSpace() ? employee.EmployeeCode : employee.EmployeeName,
				employee.Email,
				employee.MobileNo,
				"en",
				false));
		}

		foreach (var missingEmployeeId in employeeIds.Where(x => !foundIds.Contains(x)))
		{
			result.Issues.Add($"Employee {missingEmployeeId} was not found and was excluded from the audience.");
		}
	}

	private async Task AddStudentAudienceAsync(
		Guid campaignId,
		Dictionary<string, CommunicationRecipientSnapshot> recipients,
		CommunicationAudienceDefinitionDto audience,
		CommunicationAudienceResolutionResult result,
		HashSet<Guid> groupStudents,
		Guid? academicYearId, UserScopeContext? scope, bool includeEmailAudience)
	{
		var studentIds = audience.StudentIds.Concat(groupStudents).ToList();
		if (audience.ClassIds.Count > 0 || audience.DivisionIds.Count > 0)
		{
			var studentQuery = await GetStudentAudienceQueryAsync(academicYearId, scope);

			if (audience.ClassIds.Count > 0)
			{
				var classIds = audience.ClassIds.Distinct().ToList();
				studentQuery = studentQuery.Where(x => x.StandardId.HasValue && classIds.Contains(x.StandardId.Value));
			}

			if (audience.DivisionIds.Count > 0)
			{
				var divisionIds = audience.DivisionIds.Distinct().ToList();
				studentQuery = studentQuery.Where(x => x.DivisionId.HasValue && divisionIds.Contains(x.DivisionId.Value));
			}

			var matchedStudentIds = await _queries.ToListAsync(studentQuery.Select(x => x.Id));
			result.FilterMatchedCount += matchedStudentIds.Count;
			studentIds.AddRange(matchedStudentIds);
		}

		if (studentIds.Count == 0)
		{
			return;
		}

		var distinctStudentIds = studentIds.Distinct().ToList();
		var directStudentQuery = await GetStudentAudienceQueryAsync(academicYearId, scope);
		var students = await _queries.ToListAsync(
			directStudentQuery
				.Where(x => distinctStudentIds.Contains(x.Id))
				.Select(x => new StudentAudienceProjection
				{
					Id = x.Id,
					ExtraProperties = x.ExtraProperties,
					FirstName = x.FirstName,
					MiddleName = x.MiddleName,
					LastName = x.LastName,
					ContactEmail = x.ContactDetail == null ? null : x.ContactDetail.Email,
					ContactMobileNumber = x.ContactDetail == null ? null : x.ContactDetail.PrimaryContactNo,
					FatherFullName = x.FamilyDetail == null || x.FamilyDetail.FatherDetails == null ? null : x.FamilyDetail.FatherDetails.FullName,
					FatherEmail = x.FamilyDetail == null || x.FamilyDetail.FatherDetails == null ? null : x.FamilyDetail.FatherDetails.Email,
					FatherContactNo = x.FamilyDetail == null || x.FamilyDetail.FatherDetails == null ? null : x.FamilyDetail.FatherDetails.ContactNo,
					MotherFullName = x.FamilyDetail == null || x.FamilyDetail.MotherDetails == null ? null : x.FamilyDetail.MotherDetails.FullName,
					MotherEmail = x.FamilyDetail == null || x.FamilyDetail.MotherDetails == null ? null : x.FamilyDetail.MotherDetails.Email,
					MotherContactNo = x.FamilyDetail == null || x.FamilyDetail.MotherDetails == null ? null : x.FamilyDetail.MotherDetails.ContactNo,
					GuardianFullName = x.FamilyDetail == null || x.FamilyDetail.GuardianDetails == null ? null : x.FamilyDetail.GuardianDetails.FullName,
					GuardianEmail = x.FamilyDetail == null || x.FamilyDetail.GuardianDetails == null ? null : x.FamilyDetail.GuardianDetails.Email,
					GuardianContactNo = x.FamilyDetail == null || x.FamilyDetail.GuardianDetails == null ? null : x.FamilyDetail.GuardianDetails.ContactNo
				}));
		var foundIds = students.Select(x => x.Id).ToHashSet();

		foreach (var student in students)
		{
			var before = recipients.Count;
			AddStudentRecipients(campaignId, recipients, student, audience, includeEmailAudience,
				groupStudents.Contains(student.Id));
			if (groupStudents.Contains(student.Id)) result.GroupRecipientCount += recipients.Count - before;
		}

		foreach (var missingStudentId in distinctStudentIds.Where(x => !foundIds.Contains(x)))
		{
			result.Issues.Add($"Student {missingStudentId} was not found and was excluded from the audience.");
		}
	}

	private async Task<IQueryable<Student>> GetStudentAudienceQueryAsync(Guid? academicYearId, UserScopeContext? scope)
	{
		var query = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
		if (!academicYearId.HasValue)
			return query;
		return scope == null
			? query.Where(_ => false)
			: CommunicationAcademicAudience.InYear(query, academicYearId.Value, scope);
	}

	private void AddStudentRecipients(
		Guid campaignId,
		Dictionary<string, CommunicationRecipientSnapshot> recipients,
		StudentAudienceProjection student,
		CommunicationAudienceDefinitionDto audience, bool includeEmailAudience, bool fromGroup)
	{
		var studentName = BuildStudentDisplayName(student);
		var parentRecipients = new List<CommunicationRecipientSnapshot>();
		var selected = student.ExtraProperties.GetValueOrDefault(StudentFamilyContactSelection.SelectionKey)?.ToString();

		if (audience.ParentsFirst)
		{
			var available = new List<string>();
			if (!student.FatherFullName.IsNullOrWhiteSpace() || !student.FatherEmail.IsNullOrWhiteSpace() || !student.FatherContactNo.IsNullOrWhiteSpace()) available.Add("father");
			if (!student.MotherFullName.IsNullOrWhiteSpace() || !student.MotherEmail.IsNullOrWhiteSpace() || !student.MotherContactNo.IsNullOrWhiteSpace()) available.Add("mother");
			if (!student.GuardianFullName.IsNullOrWhiteSpace() || !student.GuardianEmail.IsNullOrWhiteSpace() || !student.GuardianContactNo.IsNullOrWhiteSpace()) available.Add("guardian");
			foreach (var relationship in StudentFamilyContactSelection.MessageRelationships(available, selected))
			{
				if (relationship == "father") AddParentRecipient(parentRecipients, campaignId, student, "Father", student.FatherFullName, student.FatherEmail, student.FatherContactNo, studentName);
				else if (relationship == "mother") AddParentRecipient(parentRecipients, campaignId, student, "Mother", student.MotherFullName, student.MotherEmail, student.MotherContactNo, studentName);
				else
				{
					var label = student.ExtraProperties.GetValueOrDefault(StudentFamilyContactSelection.GuardianRelationshipKey)?.ToString();
					AddParentRecipient(parentRecipients, campaignId, student, string.IsNullOrWhiteSpace(label) ? "Guardian" : $"Guardian ({label})", student.GuardianFullName, student.GuardianEmail, student.GuardianContactNo, studentName);
				}
			}
		}

		if (audience.AutoGroup == null && parentRecipients.Count == 0 && (!includeEmailAudience || !fromGroup || audience.ParentsFirst) &&
			(!audience.ParentsFirst || selected.IsNullOrWhiteSpace()) && (!student.ContactEmail.IsNullOrWhiteSpace() || !student.ContactMobileNumber.IsNullOrWhiteSpace()))
		{
			parentRecipients.Add(CreateRecipient(
				campaignId,
				"ParentGuardian",
				student.Id,
				null,
				$"Parent/Guardian of {studentName}",
				student.ContactEmail,
				student.ContactMobileNumber,
				"en",
				true));
		}

		foreach (var parentRecipient in parentRecipients)
		{
			if (audience.AutoGroup == null)
				AddRecipient(recipients, parentRecipient);
			else if (parentRecipient.IsEligible)
				recipients.TryAdd($"guardian:{parentRecipient.Email}:{parentRecipient.MobileNumber}", parentRecipient);
			else
				AddRecipient(recipients, parentRecipient);
		}

		if ((audience.IncludeStudentsWhenEligible || includeEmailAudience && fromGroup) &&
			(includeEmailAudience || !student.ContactEmail.IsNullOrWhiteSpace() || !student.ContactMobileNumber.IsNullOrWhiteSpace()))
		{
			AddRecipient(recipients, CreateRecipient(
				campaignId,
				"Student",
				student.Id,
				null,
				studentName,
				student.ContactEmail,
				student.ContactMobileNumber,
				"en",
				false));
		}
	}

	private void AddParentRecipient(
		List<CommunicationRecipientSnapshot> recipients,
		Guid campaignId,
		StudentAudienceProjection student,
		string relationship,
		string? fullName,
		string? email,
		string? contactNo,
		string studentName)
	{
		if (fullName.IsNullOrWhiteSpace() && email.IsNullOrWhiteSpace() && contactNo.IsNullOrWhiteSpace())
		{
			return;
		}

		var recipient = CreateRecipient(
			campaignId,
			"ParentGuardian",
			student.Id,
			null,
			fullName.IsNullOrWhiteSpace() ? $"{relationship} of {studentName}" : $"{fullName} ({relationship} of {studentName})",
			email,
			contactNo,
			"en",
			true);
		recipient.SetProperty("GuardianDisplayName", fullName?.Trim() ?? string.Empty);
		recipient.SetProperty("GuardianStudentName", studentName);
		recipient.SetProperty("GuardianRelationship", relationship);
		recipients.Add(recipient);
	}

	private static void AddUnsupportedAudienceIssues(
		CommunicationAudienceDefinitionDto audience,
		CommunicationAudienceResolutionResult result)
	{
		if (audience.OrganizationIds.Count > 0)
		{
			result.BlockingIssues.Add("Organization audience filters need the organization/user-scope adapter before publish.");
		}

		if (audience.Roles.Count > 0)
		{
			result.BlockingIssues.Add("Role audience filters need the role adapter before publish.");
		}

		foreach (var filter in audience.Filters)
		{
			if (filter.Field.StartsWith("finance", StringComparison.OrdinalIgnoreCase)
				|| filter.Field.StartsWith("fee", StringComparison.OrdinalIgnoreCase)
				|| filter.Field.StartsWith("transport", StringComparison.OrdinalIgnoreCase)
				|| filter.Field.StartsWith("route", StringComparison.OrdinalIgnoreCase)
				|| filter.Field.StartsWith("hostel", StringComparison.OrdinalIgnoreCase))
			{
				result.BlockingIssues.Add($"{filter.Field} audience filter needs its source-module adapter before publish.");
			}
			else
			{
				result.BlockingIssues.Add($"{filter.Field} audience filter is not supported by the V1 resolver.");
			}
		}
	}

	private CommunicationRecipientSnapshot CreateRecipient(
		Guid campaignId,
		string recipientType,
		Guid? recipientId,
		Guid? userId,
		string displayName,
		string? email,
		string? mobileNumber,
		string preferredLanguageCode,
		bool isParentDefault)
	{
		var normalizedEmail = email?.Trim();
		var normalizedMobile = mobileNumber?.Trim();
		var hasDestination = !normalizedEmail.IsNullOrWhiteSpace() || !normalizedMobile.IsNullOrWhiteSpace() || userId.HasValue;

		return new CommunicationRecipientSnapshot(guidGenerator.Create(), currentTenant.Id)
		{
			CampaignId = campaignId,
			RecipientType = recipientType,
			RecipientId = recipientId,
			UserId = userId,
			DisplayName = displayName.IsNullOrWhiteSpace() ? "Recipient" : displayName.Trim(),
			Email = normalizedEmail,
			MobileNumber = normalizedMobile,
			PreferredLanguageCode = preferredLanguageCode.IsNullOrWhiteSpace() ? "en" : preferredLanguageCode.Trim(),
			IsParentDefault = isParentDefault,
			ChannelEligibilityJson = BuildChannelEligibilityJson(normalizedEmail, normalizedMobile, userId),
			IsEligible = hasDestination,
			BlockedReason = hasDestination ? null : "No channel destination is available."
		};
	}

	private static void AddRecipient(Dictionary<string, CommunicationRecipientSnapshot> recipients, CommunicationRecipientSnapshot recipient)
	{
		var key = recipient.UserId.HasValue
			? $"user:{recipient.UserId}"
			: $"{recipient.RecipientType}:{recipient.RecipientId}:{recipient.Email}:{recipient.MobileNumber}:{recipient.DisplayName}";

		recipients.TryAdd(key, recipient);
	}

	private static string BuildUserDisplayName(IdentityUser user)
	{
		var name = string.Join(" ", new[] { user.Name, user.Surname }.Where(x => !x.IsNullOrWhiteSpace()));
		return name.IsNullOrWhiteSpace() ? user.UserName : name;
	}

	private static string BuildStudentDisplayName(StudentAudienceProjection student)
	{
		var name = string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }.Where(x => !x.IsNullOrWhiteSpace()));
		return name.IsNullOrWhiteSpace() ? $"Student {student.Id}" : name;
	}

	private sealed class StudentAudienceProjection
	{
		public ExtraPropertyDictionary ExtraProperties { get; init; } = new();
		public Guid Id { get; init; }
		public string? FirstName { get; init; }
		public string? MiddleName { get; init; }
		public string? LastName { get; init; }
		public string? ContactEmail { get; init; }
		public string? ContactMobileNumber { get; init; }
		public string? FatherFullName { get; init; }
		public string? FatherEmail { get; init; }
		public string? FatherContactNo { get; init; }
		public string? MotherFullName { get; init; }
		public string? MotherEmail { get; init; }
		public string? MotherContactNo { get; init; }
		public string? GuardianFullName { get; init; }
		public string? GuardianEmail { get; init; }
		public string? GuardianContactNo { get; init; }
	}

	private static List<CommunicationExplicitRecipientDto> NormalizeExplicitRecipients(List<CommunicationExplicitRecipientDto> recipients)
	{
		return recipients
			.Where(x => !x.DisplayName.IsNullOrWhiteSpace() || x.RecipientId.HasValue || x.UserId.HasValue || !x.Email.IsNullOrWhiteSpace() || !x.MobileNumber.IsNullOrWhiteSpace())
			.Select(x => new CommunicationExplicitRecipientDto
			{
				RecipientType = x.RecipientType.IsNullOrWhiteSpace() ? "ParentGuardian" : x.RecipientType.Trim(),
				RecipientId = x.RecipientId,
				UserId = x.UserId,
				DisplayName = x.DisplayName.IsNullOrWhiteSpace() ? x.Email ?? x.MobileNumber ?? "Recipient" : x.DisplayName.Trim(),
				Email = x.Email?.Trim(),
				MobileNumber = x.MobileNumber?.Trim(),
				PreferredLanguageCode = x.PreferredLanguageCode.IsNullOrWhiteSpace() ? "en" : x.PreferredLanguageCode.Trim(),
				IsParentDefault = x.IsParentDefault
			})
			.ToList();
	}

	private static string BuildChannelEligibilityJson(string? email, string? mobileNumber, Guid? userId)
	{
		return System.Text.Json.JsonSerializer.Serialize(new Dictionary<CommunicationChannelType, bool>
		{
			[CommunicationChannelType.WhatsApp] = !mobileNumber.IsNullOrWhiteSpace(),
			[CommunicationChannelType.Sms] = !mobileNumber.IsNullOrWhiteSpace(),
			[CommunicationChannelType.Email] = !email.IsNullOrWhiteSpace(),
			[CommunicationChannelType.InApp] = userId.HasValue
		});
	}
}
