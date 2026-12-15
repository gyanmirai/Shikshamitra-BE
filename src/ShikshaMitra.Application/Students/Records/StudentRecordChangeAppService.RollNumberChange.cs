using System;
using System.Linq;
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
	internal const string RollNumberChangeOrigin = "RecordsRollNumberChange";

	[Authorize(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create)]
	public Task<StudentRecordChangeDto> CreateRollNumberChangeAsync(Guid studentId, CreateStudentRollNumberChangeDto input)
	{
		var expected = new StudentRecordPlacementPayload
		{
			AcademicYearId = input.AcademicYearId, StandardId = input.StandardId, DivisionId = input.DivisionId, RollNumber = input.ExpectedRollNumber
		};
		return CreateCoreAsync(new CreateStudentRecordChangeDto
		{
			StudentId = studentId, Section = PlacementSection, ClientKey = input.ClientKey, Reason = input.Reason,
			ExpectedSnapshot = StudentRecordPayloadService.Hash(JsonSerializer.Serialize(expected, StudentRecordPayloadService.JsonOptions))
		}, joinAdmissionWork: false, targetRollNumber: input.RollNumber);
	}

	private static string ValidateRollNumberChangeRetry(StudentRecordChange existing, CreateStudentRecordChangeDto input, int rollNumber)
	{
		if (existing.GetProperty<string>("Origin") != RollNumberChangeOrigin ||
			StudentRecordPayloadService.Hash(existing.BeforeJson) != input.ExpectedSnapshot ||
			JsonSerializer.Deserialize<StudentRecordPlacementPayload>(existing.PayloadJson, StudentRecordPayloadService.JsonOptions)?.RollNumber != rollNumber)
			throw new BusinessException("Students:Records:IdempotencyConflict");
		return StudentRecordPayloadService.Canonical(existing.PayloadJson);
	}

	private async Task EnsureNoPendingRollNumberChangeAsync(Guid studentId)
	{
		var pending = await changes.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId &&
			x.Section == PlacementSection && (x.Status == "Pending" || x.Status == "Approved" || x.Status == "Scheduled"));
		if (pending.Any(x => x.GetProperty<string>("Origin") == RollNumberChangeOrigin))
			throw new BusinessException(StudentRecordsErrorCodes.RollNumberChangePending);
	}
}
