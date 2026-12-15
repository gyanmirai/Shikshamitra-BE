using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.Records;

public partial class StudentRecordChangeAppService
{
	internal const string DivisionChangeOrigin = "RecordsDivisionChange";
	private const string PlacementSection = "placement";
	private StudentRecordPlacementService PlacementService => LazyServiceProvider.LazyGetRequiredService<StudentRecordPlacementService>();

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create)]
	public async Task<StudentDivisionChangeOptionsDto> GetDivisionChangeOptionsAsync(Guid studentId)
	{
		var allowed = await access.EnsureWritableAsync(studentId, placement: true);
		await EnsureVisibleAsync(allowed.Policy, PlacementSection);
		var current = await PlacementService.GetDivisionChangeSourceAsync(allowed.Student);
		return await PlacementService.GetDivisionChangeOptionsAsync(current);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create)]
	public Task<StudentRecordChangeDto> CreateDivisionChangeAsync(Guid studentId, CreateStudentDivisionChangeDto input)
	{
		if (input.DivisionId is not { } divisionId || divisionId == Guid.Empty)
			throw new BusinessException(StudentRecordsErrorCodes.DivisionChangeTargetInvalid);
		return CreateCoreAsync(new CreateStudentRecordChangeDto
		{
			StudentId = studentId, Section = PlacementSection, ClientKey = input.ClientKey, Reason = input.Reason,
			ExpectedSnapshot = input.ExpectedSnapshot
		}, joinAdmissionWork: false, divisionId);
	}

	private static string ValidateDivisionChangeRetry(StudentRecordChange existing, CreateStudentRecordChangeDto input, Guid divisionId)
	{
		if (existing.GetProperty<string>("Origin") != DivisionChangeOrigin ||
			StudentRecordPayloadService.Hash(existing.BeforeJson) != input.ExpectedSnapshot ||
			JsonSerializer.Deserialize<StudentRecordPlacementPayload>(existing.PayloadJson, StudentRecordPayloadService.JsonOptions)?.DivisionId != divisionId)
			throw new BusinessException("Students:Records:IdempotencyConflict");
		return StudentRecordPayloadService.Canonical(existing.PayloadJson);
	}
}
