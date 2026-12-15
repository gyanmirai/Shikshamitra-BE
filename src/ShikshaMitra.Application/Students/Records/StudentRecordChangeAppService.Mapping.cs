using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.Records;

public partial class StudentRecordChangeAppService
{
	private sealed record ChangeStudentIdentity(Guid Id, Guid? AcademicYearId, string? FirstName, string? LastName);

	private async Task<StudentRecordChangeDto> MapAsync(StudentRecordChange item, bool includePayload, ChangeStudentIdentity? suppliedStudent = null,
		StudentRecordsPolicy? suppliedPolicy = null, List<string>? suppliedRoles = null,
		List<StudentRecordChangeDecision>? suppliedDecisions = null, bool? suppliedCanApprove = null, bool? suppliedCanCancel = null,
		Dictionary<Guid, string>? suppliedActorNames = null, StudentRecordsPolicy? suppliedCurrentPolicy = null,
		bool includeFamilyEmailRelationships = false)
	{
		var student = suppliedStudent;
		if (student == null)
		{
			var scoped = await access.GetScopedStudentAsync(item.StudentId);
			student = new(scoped.Id, scoped.AcademicYearId, scoped.FirstName, scoped.LastName);
		}
		var policy = suppliedPolicy ?? (await policies.ResolveAsync(item.AcademicYearId)).Policy;
		var currentPolicy = suppliedCurrentPolicy ?? (student.AcademicYearId == item.AcademicYearId ? policy : (await policies.ResolveAsync(student.AcademicYearId)).Policy);
		var roles = suppliedRoles ?? await access.GetDatabaseRoleNamesAsync();
		var history = suppliedDecisions ?? await decisions.GetListAsync(x => x.ChangeId == item.Id && x.TenantId == CurrentTenant.Id);
		var actorNames = suppliedActorNames ?? await GetActorNamesAsync(history.Select(x => x.ActorId).Append(item.RequestedBy).Distinct().ToArray());
		var canApprove = suppliedCanApprove ?? await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Approve);
		var canCancel = suppliedCanCancel ?? await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Cancel);
		var masked = StudentRecordVisibility.IsMasked(policy, item.Section, roles) || StudentRecordVisibility.IsMasked(currentPolicy, item.Section, roles);
		if (!masked && item.Section == "custom-details") masked = await payloads.IsCustomMaskedAsync(item.StudentId, item.BeforeJson);
		if (!masked && item.Section == "registration-form") masked = await LazyServiceProvider.LazyGetRequiredService<StudentRecordFormProjection>().IsAuditMaskedAsync(item.StudentId, item.BeforeJson);
		var result = new StudentRecordChangeDto
		{
			Id = item.Id, StudentId = item.StudentId, StudentName = policy.IsMasked("Identity", roles) || currentPolicy.IsMasked("Identity", roles)
				? "Restricted student" : $"{student.FirstName} {student.LastName}".Trim(),
			AcademicYearId = item.AcademicYearId, RequestedBy = item.RequestedBy, CorrectsChangeId = item.CorrectsChangeId,
			RequestedByName = actorNames.GetValueOrDefault(item.RequestedBy),
			PolicyVersionId = item.PolicyVersionId, Section = item.Section, Action = item.Action,
			IsDivisionChange = item.GetProperty<string>("Origin") == DivisionChangeOrigin,
			IsRollNumberChange = item.GetProperty<string>("Origin") == RollNumberChangeOrigin,
			Reason = masked ? "Restricted record change" : item.Reason, Status = item.Status, ConcurrencyStamp = item.ConcurrencyStamp,
			EffectiveAt = item.EffectiveAt, AppliedAt = item.AppliedAt, CreationTime = item.CreationTime,
			ApprovalCount = item.ApprovalCount, RequiredApprovals = item.RequiredApprovals, ExceptionCode = item.ExceptionCode,
			PayloadMasked = masked, CanApprove = !masked && canApprove && IsStageApprover(item, roles, history),
			CanCancel = item.RequestedBy == CurrentUser.Id && (item.Status is "Pending" or "Scheduled") && canCancel
		};
		if (includeFamilyEmailRelationships && !masked && item.Section == "family")
			result.FamilyEmailRelationships = GetChangedFamilyEmails(item);
		if (includePayload && !masked)
		{
			result.Before = JsonSerializer.Deserialize<JsonElement>(item.BeforeJson);
			result.Proposed = JsonSerializer.Deserialize<JsonElement>(item.PayloadJson);
			if (item.Section == "photo" && result.Proposed.Value.TryGetProperty("photoDraftId", out var photoId) && photoId.TryGetGuid(out var draftId))
				result.PhotoPreviewUrl = $"/api/students/records/changes/students/{item.StudentId}/photo-drafts/{draftId}";
		}
		if (includePayload)
			result.Decisions = history
				.OrderBy(x => x.Stage).Select(x => new StudentRecordDecisionHistoryDto { ActorId = x.ActorId, ActorName = actorNames.GetValueOrDefault(x.ActorId), Stage = x.Stage,
					Decision = x.Decision, Reason = masked ? "Restricted" : x.Reason, CreationTime = x.CreationTime }).ToList();
		return result;
	}

	private static string[] GetChangedFamilyEmails(StudentRecordChange item)
	{
		try
		{
			using var before = JsonDocument.Parse(item.BeforeJson);
			using var proposed = JsonDocument.Parse(item.PayloadJson);
			return new[] { "father", "mother", "guardian" }
				.Where(relationship => !StudentPortalProfileEmail.Same(
					ReadFamilyEmail(before.RootElement, relationship), ReadFamilyEmail(proposed.RootElement, relationship))).ToArray();
		}
		catch (JsonException)
		{
			return [];
		}
	}

	private static string? ReadFamilyEmail(JsonElement family, string relationship) =>
		family.ValueKind == JsonValueKind.Object && family.TryGetProperty(relationship + "Details", out var person) &&
		person.ValueKind == JsonValueKind.Object && person.TryGetProperty("email", out var email) &&
		email.ValueKind == JsonValueKind.String ? email.GetString() : null;

	private async Task<Dictionary<Guid, string>> GetActorNamesAsync(Guid[] ids)
	{
		var query = await actors.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(query.Where(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, x.Id))
			.Select(x => new { x.Id, x.Name, x.Surname, x.UserName }));
		return rows.ToDictionary(x => x.Id, x => string.IsNullOrWhiteSpace($"{x.Name} {x.Surname}".Trim()) ? x.UserName : $"{x.Name} {x.Surname}".Trim());
	}
}
