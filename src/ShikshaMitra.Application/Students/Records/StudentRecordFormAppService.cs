using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.Students.Records;

/// <summary>Inline profile edits apply immediately as one audited transaction; generic approval commands retain their policy.</summary>
[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Changes.View)]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create)]
public class StudentRecordFormAppService(StudentRecordCustomDetailsService customDetails, StudentRecordFormProjection projection,
	StudentRecordsAccessService access, StudentRecordsPolicyResolver policies, IRepository<StudentRecordChange, Guid> changes,
	StudentRecordChangeAppService changeReader, StudentGuardianAccessReviewService guardianReviews) : ApplicationService, IStudentRecordFormAppService
{
	public async Task<StudentRecordSectionSnapshotDto> GetSnapshotAsync(Guid studentId)
	{
		await EnsurePermissionsAsync();
		using var profileRead = access.BeginProfileRead(studentId);
		await access.EnsureWritableAsync(studentId);
		var sections = CurrentUnitOfWork == null ? null : new StudentRecordSectionReadScope(studentId, CurrentTenant.Id, CurrentUser.Id, CurrentUnitOfWork);
		var json = await CaptureAsync(studentId, sections: sections);
		return new() { Section = "registration-form", Snapshot = StudentRecordPayloadService.Hash(json), Data = JsonSerializer.Deserialize<JsonElement>(json) };
	}
	public async Task<StudentRecordChangeDto> SaveAsync(Guid studentId, SaveStudentRecordFormDto input)
	{
		await EnsurePermissionsAsync();
		try { return await SaveCoreAsync(studentId, input); }
		catch (AbpDbConcurrencyException) { throw new BusinessException("Students:Records:ConcurrencyConflict"); }
		catch (Exception exception) when (StudentOnboardingRollConflictMapper.IsSerializationConflict(exception))
		{ throw new BusinessException("Students:Records:ConcurrencyConflict"); }
	}
	private async Task<StudentRecordChangeDto> SaveCoreAsync(Guid studentId, SaveStudentRecordFormDto input)
	{
		Guid id;
		using (var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true))
		{
			var record = await access.EnsureWritableAsync(studentId);
			if (input.Payload.ValueKind != JsonValueKind.Object || input.Payload.GetRawText().Length > 65536)
				throw new BusinessException("Students:Records:InvalidPayload");
			var rawHash = StudentRecordPayloadService.Hash(input.Payload.GetRawText());
			var existing = await changes.FindAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.ClientKey == input.ClientKey);
			if (existing != null)
			{
				if (existing.Section != "registration-form" || existing.GetProperty<string>("FormRequestHash") != rawHash || existing.Reason != input.Reason.Trim())
					throw new BusinessException("Students:Records:IdempotencyConflict");
				id = existing.Id;
			}
			else
			{
				var readScope = new StudentRecordRegistrationReadScope(studentId, CurrentTenant.Id, CurrentUser.Id, work);
				var sections = new StudentRecordSectionReadScope(studentId, CurrentTenant.Id, CurrentUser.Id, work);
				string before, json;
				bool guardianChanged;
				using (access.BeginProfileRead(studentId))
				{
					var sources = await CaptureSourcesAsync(studentId, readScope, sections);
					before = SerializeSnapshot(sources);
					if (StudentRecordPayloadService.Hash(before) != input.ExpectedSnapshot) throw new BusinessException("Students:Records:StaleSnapshot");
					json = await customDetails.ValidateAndNormalizePreparedFormAsync(studentId, input.Payload, readScope, sources);
					if (StudentRecordPayloadService.Canonical(before) == json) throw new BusinessException("Students:Records:NoChanges");
					guardianChanged = HasGuardianChanges(sources, before, json);
				}
				var year = record.Student.AcademicYearId ?? throw new BusinessException("Students:Records:EnrollmentMissing");
				var policy = await policies.ResolveAsync(year);
				var now = new DateTimeOffset(Clock.Now.ToUniversalTime());
				var item = new StudentRecordChange(GuidGenerator.Create(), CurrentTenant.Id, studentId, year, CurrentUser.GetId(),
					"registration-form", "Correction", input.ClientKey, input.Reason, before, json, policy.Policy.ToJson(), policy.VersionId, "[]", 0, now);
				item.SetProperty("FormRequestHash", rawHash);
				await changes.InsertAsync(item);
				await customDetails.ApplyAsync(studentId, json, readScope, registrationForm: true);
				if (guardianChanged) await guardianReviews.CaptureAsync(studentId, item.Id, item.PolicyJson);
				item.Apply(now);
				await changes.UpdateAsync(item);
				id = item.Id;
			}
			await work.CompleteAsync();
		}
		return await changeReader.GetAsync(id);
	}
	private async Task EnsurePermissionsAsync()
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_Changes.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create);
	}
	private static bool HasGuardianChanges(List<StudentRecordRegistrationSourceDto> sources, string beforeJson, string afterJson)
	{
		var before = JsonSerializer.Deserialize<StudentRecordCustomDetailsPayload>(beforeJson, StudentRecordPayloadService.JsonOptions)!;
		var after = JsonSerializer.Deserialize<StudentRecordCustomDetailsPayload>(afterJson, StudentRecordPayloadService.JsonOptions)!;
		foreach (var source in sources)
			foreach (var field in StudentRecordFormProjection.Fields(source).Where(f => f.BindingType == AdmissionFormBindingType.System && StudentRecordFormProjection.Target(f.BindingKey)?.Section == "family"))
				if (!StudentRecordCustomDetailsService.Equal(before.Sources.Single(x => x.SubmissionId == source.SubmissionId).Values[field.Code],
					after.Sources.Single(x => x.SubmissionId == source.SubmissionId).Values[field.Code])) return true;
		return false;
	}
	private async Task<string> CaptureAsync(Guid studentId, StudentRecordRegistrationReadScope? readScope = null,
		StudentRecordSectionReadScope? sections = null) => SerializeSnapshot(await CaptureSourcesAsync(studentId, readScope, sections));
	private async Task<List<StudentRecordRegistrationSourceDto>> CaptureSourcesAsync(Guid studentId, StudentRecordRegistrationReadScope? readScope,
		StudentRecordSectionReadScope? sections)
	{
		var sources = await customDetails.ReadForFormAsync(studentId, readScope, sections);
		if (sources.Count == 0) throw new BusinessException("Students:Records:InvalidCustomSource");
		if (sections == null) await projection.PopulateAsync(studentId, sources, true);
		else await projection.PopulateAsync(studentId, sources, true, sections);
		if (!sources.Any(x => x.FormEditableFieldCodes.Count > 0)) throw new BusinessException("Students:Records:ReadOnly");
		return sources;
	}
	private static string SerializeSnapshot(List<StudentRecordRegistrationSourceDto> sources) =>
		StudentRecordPayloadService.Canonical(JsonSerializer.Serialize(StudentRecordCustomDetailsService.ToPayload(sources, true), StudentRecordPayloadService.JsonOptions));
}
