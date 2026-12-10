using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.BlobStoring;
using ShikshaMitra.TenantSettings.SchoolIdentity;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
[Authorize]
[ExposeServices(typeof(StudentIdCardAppService), typeof(IStudentIdCardAppService), typeof(IStudentIdCardAssignmentAppService))]
public partial class StudentIdCardAppService(IRepository<StudentIdCard, Guid> cards, IRepository<StudentIdCardTemplate, Guid> templates,
	IRepository<StudentRecordDocumentEvent, Guid> events, StudentDocumentSnapshotService snapshots, StudentRecordsAccessService access,
	StudentRecordsPolicyResolver policies, IBlobContainer blobs,
	SchoolIdentityDocumentService schoolIdentity, SchoolIdentityTemplateAssetService identityAssets)
	: ApplicationService, IStudentIdCardAppService, IStudentIdCardAssignmentAppService
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private const string AssignmentFingerprintField = "_AssignmentBatchFingerprint";
	public async Task<List<StudentIdCardDto>> PreviewAsync(StudentIdCardPreviewRequestDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_StudentICard.View); EnsureTenant(); ValidateStudents(input);
		return await PreviewCoreAsync(input);
	}

	private async Task<List<StudentIdCardDto>> PreviewCoreAsync(StudentIdCardPreviewRequestDto input, StudentIdCardTemplateDto? template = null, bool fitStudentName = false)
	{
		var result = new List<StudentIdCardDto>();
		var identitySnapshots = new Dictionary<IdentityReadKey, SchoolIdentityDocumentSnapshotDto>();
		foreach (var studentId in input.StudentIds)
		{
			var snapshot = await snapshots.CaptureAsync(studentId);
			template ??= await LoadTemplateAsync(input.TemplateId);
			var frozen = await CaptureIdentityTemplateAsync(template, snapshot, identitySnapshots, fitStudentName);
			result.Add(new() { StudentId = studentId, HasPhoto = !string.IsNullOrWhiteSpace(snapshot.Fields.GetValueOrDefault("_PhotoBlobName")), StudentSnapshot = PublicFields(snapshot.Fields), TemplateSnapshot = frozen });
		}
		return await RedactCardSignaturesAsync(result);
	}
	public async Task<List<StudentIdCardDto>> IssueAsync(IssueStudentIdCardsDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_StudentICard.Add); EnsureTenant(); ValidateStudents(input);
		ValidateIdempotencyKey(input.IdempotencyKey);
		for (var attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				using var uow = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
				var result = await IssueCoreAsync(input);
				await uow.CompleteAsync(); return result;
			}
			catch (Exception ex) when (IsRetryable(ex))
			{
				if (attempt == 2) throw new BusinessException("Students:Records:IdNumberConflict");
			}
		}
		throw new BusinessException("Students:Records:IdNumberConflict");
	}

	private async Task<List<StudentIdCardDto>> IssueCoreAsync(IssueStudentIdCardsDto input, StudentIdCardTemplateDto? template = null,
		string? assignmentFingerprint = null)
	{
		var result = new List<StudentIdCardDto>();
		var sequences = new Dictionary<string, int>();
		var identitySnapshots = new Dictionary<IdentityReadKey, SchoolIdentityDocumentSnapshotDto>();
		var cohort = await CapturePhotoCohortAsync(input.StudentIds, input.PhotoEdits);
		foreach (var studentId in input.StudentIds)
		{
			var snapshot = cohort[studentId];
			var key = $"{input.IdempotencyKey.Trim()}:{studentId:N}";
			var existing = await cards.FindAsync(c => c.TenantId == CurrentTenant.Id && c.IdempotencyKey == key);
			if (existing != null) { await EnsureIssuedYearVisibleAsync(existing.AcademicYearId); result.Add(Map(existing)); continue; }
			template ??= await LoadTemplateAsync(input.TemplateId);
			var prefix = $"{snapshot.Policy.Documents.IdNumberPrefix}-{Clock.Now.Year}-";
			if (!sequences.TryGetValue(prefix, out var sequence))
			{
				var numbers = await AsyncExecuter.ToListAsync((await cards.GetQueryableAsync()).Where(c => c.TenantId == CurrentTenant.Id && c.CardNumber.StartsWith(prefix)).Select(c => c.CardNumber));
				sequence = numbers.Select(n => int.TryParse(n[prefix.Length..], out var parsed) ? parsed : 0).DefaultIfEmpty().Max();
			}
			sequences[prefix] = ++sequence;
			var cardNumber = $"{prefix}{sequence:000000}";
			var frozen = await CaptureIdentityTemplateAsync(template, snapshot, identitySnapshots, forAssignment: assignmentFingerprint != null, cardNumber: cardNumber);
			if (assignmentFingerprint != null) snapshot.Fields[AssignmentFingerprintField] = assignmentFingerprint;
			var card = new StudentIdCard(GuidGenerator.Create(), CurrentTenant.Id!.Value, studentId, cardNumber, key,
				JsonSerializer.Serialize(snapshot.Fields, JsonOptions), JsonSerializer.Serialize(frozen, JsonOptions), Clock.Now, CurrentUser.Id!.Value, snapshot.AcademicYearId);
			await cards.InsertAsync(card); await AddEventAsync(card, "Issued", null); result.Add(Map(card));
		}
		return await RedactCardSignaturesAsync(result);
	}

	private static void ValidateIdempotencyKey(string key)
	{
		if (string.IsNullOrWhiteSpace(key) || key.Length > 60) throw new BusinessException("Students:Records:DocumentIdempotencyRequired");
	}
	public async Task<List<StudentIdCardDto>> GetHistoryAsync(Guid studentId)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_StudentICard.View); EnsureTenant();
		await snapshots.CaptureAsync(studentId);
		var history = await AsyncExecuter.ToListAsync((await cards.GetQueryableAsync()).Where(c => c.TenantId == CurrentTenant.Id && c.StudentId == studentId).OrderByDescending(c => c.CreationTime));
		foreach (var year in history.Select(c => c.AcademicYearId).Distinct()) await EnsureIssuedYearVisibleAsync(year);
		return await RedactCardSignaturesAsync(history.Select(Map).ToList());
	}
	private async Task<StudentIdCard> LoadCardAsync(Guid id)
	{
		EnsureTenant(); var card = await cards.FindAsync(c => c.Id == id && c.TenantId == CurrentTenant.Id) ?? throw new EntityNotFoundException(typeof(StudentIdCard), id);
		await snapshots.CaptureAsync(card.StudentId); await EnsureIssuedYearVisibleAsync(card.AcademicYearId); return card;
	}
	private async Task EnsureIssuedYearVisibleAsync(Guid? academicYearId)
	{
		if ((await policies.ResolveAsync(academicYearId)).Policy.IsMasked("Identity", await access.GetDatabaseRoleNamesAsync()))
			throw new BusinessException("Students:Records:DocumentFieldsRestricted");
	}
	private Task AddEventAsync(StudentIdCard card, string action, string? reason) => events.InsertAsync(new StudentRecordDocumentEvent(GuidGenerator.Create(), CurrentTenant.Id!.Value, card.StudentId, card.Id, CurrentUser.Id!.Value, "ID", action, reason, card.AcademicYearId));
	private void EnsureTenant() { if (!CurrentTenant.Id.HasValue || !CurrentUser.Id.HasValue) throw new BusinessException("Students:Records:TenantRequired"); }
	private static void ValidateStudents(StudentIdCardPreviewRequestDto input)
	{
		if (input.TemplateId == Guid.Empty) throw new BusinessException("Students:Records:InvalidIdTemplate");
		if (input.StudentIds == null || input.StudentIds.Count is < 1 or > 100 || input.StudentIds.Any(id => id == Guid.Empty) || input.StudentIds.Distinct().Count() != input.StudentIds.Count)
			throw new BusinessException("Students:Records:InvalidIdStudentSelection");
	}
	private static Dictionary<string, string?> PublicFields(Dictionary<string, string?> snapshot) => snapshot.Where(x => !x.Key.StartsWith("_", StringComparison.Ordinal)).ToDictionary(x => x.Key, x => x.Value);
	private static StudentIdCardDto Map(StudentIdCard card)
	{
		var snapshot = JsonSerializer.Deserialize<Dictionary<string, string?>>(card.StudentSnapshotJson, JsonOptions)!;
		var template = JsonSerializer.Deserialize<StudentIdCardTemplateDto>(card.TemplateSnapshotJson, JsonOptions)!;
		// Older JSON could contain fields that were unknown before the library DTO existed.
		// Redact the returned view without rewriting the issued snapshot used for frozen rendering.
		template.Selection = null; template.SelectionRestricted = false;
		return new() { Id = card.Id, StudentId = card.StudentId, CardNumber = card.CardNumber, Status = card.Status,
			IssuedAt = card.IssuedAt, IssuedByUserId = card.IssuedByUserId, HasPhoto = !string.IsNullOrWhiteSpace(snapshot.GetValueOrDefault("_PhotoBlobName")) || snapshot.ContainsKey("_ProcessedPhotoData"),
			StudentSnapshot = PublicFields(snapshot), TemplateSnapshot = template };
	}
	private static bool IsRetryable(Exception ex) => ex.ToString().Contains("23505", StringComparison.Ordinal) || ex.ToString().Contains("unique constraint", StringComparison.OrdinalIgnoreCase) || ex.ToString().Contains("database is locked", StringComparison.OrdinalIgnoreCase);
}
