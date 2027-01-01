using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ShikshaMitra.Students.Enrollments.Registrations;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.Students.Records;

/// <summary>Reuses section contracts and validators; it does not create another student schema.</summary>
public class StudentRecordPayloadService(
	IStudentGeneralInfoAppService general, IStudentFamilyInfoAppService family,
	IStudentCommunicationInfoAppService communication, IStudentAdditionalDetailsAppService additional,
	IStudentMedicalRecordsAppService medical, IStudentPreviousSchoolDetailsAppService previous,
	IStudentBankDetailsAppService bank, IStudentRepository students, IObjectValidator validator,
	StudentRecordApplyContext context, StudentRecordPlacementService placement,
	IRepository<StudentRecordPhotoDraft, Guid> photoDrafts,
	IRepository<StudentRecordChange, Guid> changes, StudentRecordCustomDetailsService customDetails,
	StudentRecordSectionReader sectionReader, StudentRecordGrNumberService grNumbers,
	IRepository<StudentBankDetail, Guid> bankDetails) : ITransientDependency
{
	public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		Converters = { new JsonStringEnumConverter() }
	};
	private static readonly JsonSerializerOptions ValueJsonOptions = new(JsonSerializerDefaults.Web);
	public Task<bool> IsCustomMaskedAsync(Guid studentId, string? recordedSourceSet = null) => customDetails.IsMaskedAsync(studentId, recordedSourceSet);
	public static readonly string[] Sections = ["general", "family", "communication", "additional", "medical", "bank", "previous-school", "placement", "status", "photo", "custom-details", StudentRecordGrNumberService.Section];
	public static string ActionFor(string section) => section switch
	{
		"general" => "Identity", "family" => "Guardian", "communication" => "Contact",
		"additional" => "Additional", "medical" => "Medical", "bank" => "Bank",
		"previous-school" => "PreviousSchool", "placement" => "Placement", "status" => "Status", "photo" => "Photo",
		"custom-details" or StudentRecordGrNumberService.Section => "Correction",
		_ => throw new BusinessException("Students:Records:InvalidSection")
	};
	internal static string CapturePhoto(Guid studentId, string? blobName) =>
		Canonical(JsonSerializer.Serialize(new { photoDraftId = (Guid?)null, currentBlobName = blobName,
			photoUrl = string.IsNullOrWhiteSpace(blobName) ? null : $"/api/students/records/{studentId}/photo" }, ValueJsonOptions));

	public Task<string> CaptureAsync(Guid studentId, string section, string? recordedSourceSet = null) => CaptureCoreAsync(studentId, section, recordedSourceSet, null);
	internal Task<string> CaptureAsync(Guid studentId, string section, StudentRecordSectionReadScope scope) => CaptureCoreAsync(studentId, section, null, scope);
	private async Task<string> CaptureCoreAsync(Guid studentId, string section, string? recordedSourceSet, StudentRecordSectionReadScope? scope)
	{
		if (section == "custom-details") return await customDetails.CaptureAsync(studentId, recordedSourceSet);
		if (section == StudentRecordGrNumberService.Section) return await grNumbers.CaptureAsync(studentId);
		if (section == "photo")
		{
			var student = await students.GetAsync(studentId);
			return CapturePhoto(student);
		}
		var supplied = scope == null ? null : await sectionReader.ReadAsync(studentId, section, scope);
		object value;
		if (supplied != null) value = supplied.Value;
		else value = section switch
		{
			"general" => await general.GetRegistrationGeneralDetailsByIdAsync(studentId),
			"family" => await family.GetFamilyInfoAsync(studentId),
			"communication" => await communication.GetCommunicationInfoAsync(studentId),
			"additional" => await additional.GetAdditionalDetailsAsync(studentId),
			"medical" => await medical.GetMedicalRecordsAsync(studentId),
			"bank" => await bank.GetBankDetailsAsync(studentId),
			"previous-school" => await previous.GetPreviousSchoolDetailsAsync(studentId),
			"placement" => await placement.GetAsync(studentId),
			"status" => new StudentRecordStatusPayload { Status = (await students.GetAsync(studentId)).Status },
			_ => throw new BusinessException("Students:Records:InvalidSection")
		};
		var node = JsonSerializer.SerializeToNode(value, ValueJsonOptions)!.AsObject();
		if (section == "general")
		{
			node["formNumber"] = node["formNo"]?.DeepClone() ?? JsonValue.Create(string.Empty);
			node["aadharNo"] = node["adharNo"]?.DeepClone();
			node["apparId"] = node["apparId"]?.DeepClone();
			if (supplied?.HasGeneralFields == true)
			{
				node["divisionId"] = JsonSerializer.SerializeToNode(supplied.DivisionId);
				node["profilePictureUrl"] = JsonSerializer.SerializeToNode(supplied.ProfilePictureUrl);
			}
			else
			{
				var student = await students.GetRegistrationAggregateAsync(studentId);
				node["divisionId"] = JsonSerializer.SerializeToNode(student!.DivisionId);
				node["profilePictureUrl"] = JsonSerializer.SerializeToNode(student.AdditionalDetail?.ProfilePictureUrl);
			}
		}
		// Change concurrency snapshots retain canonical identifiers internally. API projections mask them.
		if (scope == null && (section is "general" or "family" or "bank"))
		{
			if (section == "bank")
				node["accountNo"] = (await bankDetails.FindAsync(studentId))?.AccountNo;
			else
			{
				var aggregate = await students.GetRegistrationAggregateAsync(studentId);
				if (section == "general" && node["panNo"] != null) node["panNo"] = aggregate?.AdditionalDetail?.PanNo;
				if (section == "family")
				{
					var details = aggregate?.FamilyDetail;
					if (node["fatherDetails"] is JsonObject father) father["aadharNo"] = details?.FatherDetails?.AadharNo;
					if (node["motherDetails"] is JsonObject mother) mother["aadharNo"] = details?.MotherDetails?.AadharNo;
					if (node["guardianDetails"] is JsonObject guardian) guardian["aadharNo"] = details?.GuardianDetails?.AadharNo;
				}
			}
		}
		var output = new JsonObject();
		foreach (var prop in PayloadType(section).GetProperties().OrderBy(x => x.Name, StringComparer.Ordinal))
		{
			var name = JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
			output[name] = node[name]?.DeepClone();
		}
		return output.ToJsonString(JsonOptions);
	}
	public async Task<string> ValidateAndNormalizeAsync(string section, JsonElement payload, Guid? studentId = null)
	{
		if (payload.ValueKind != JsonValueKind.Object || payload.GetRawText().Length > 65536)
			throw new BusinessException("Students:Records:InvalidPayload");
		if (section == "custom-details") return await customDetails.ValidateAndNormalizeAsync(studentId ??
			throw new BusinessException("Students:Records:InvalidCustomSource"), payload);
		try
		{
			var json = payload.GetRawText();
			if (studentId.HasValue && (section is "general" or "family" or "bank") && StudentRecordSensitiveJson.HasMasked(JsonNode.Parse(json)))
			{
				var node = JsonNode.Parse(json)!;
				StudentRecordSensitiveJson.RestoreMasked(node, JsonNode.Parse(await CaptureAsync(studentId.Value, section)));
				json = node.ToJsonString();
			}
			var input = JsonSerializer.Deserialize(json, PayloadType(section), JsonOptions)
				?? throw new BusinessException("Students:Records:InvalidPayload");
			if (input is StudentRecordGrNumberPayload grNumber)
				input = StudentRecordGrNumberService.Normalize(grNumber);
			await validator.ValidateAsync(input);
			return Canonical(JsonSerializer.Serialize(input, ValueJsonOptions));
		}
		catch (JsonException) { throw new BusinessException("Students:Records:InvalidPayload"); }
	}
	public async Task ValidateImpactAsync(Guid studentId, string section, string json)
	{
		if (section == StudentRecordGrNumberService.Section)
			await grNumbers.ValidateAsync(studentId, Deserialize<StudentRecordGrNumberPayload>(json));
		if (section == "placement") await placement.ValidateImpactAsync(studentId, Deserialize<StudentRecordPlacementPayload>(json));
		if (section == "family")
		{
			var input = Deserialize<UpdateFamilyInfoDto>(json);
			bool Present(ParentGuardianDto? person) => person != null &&
				(!string.IsNullOrWhiteSpace(person.FullName) || !string.IsNullOrWhiteSpace(person.Email) || !string.IsNullOrWhiteSpace(person.ContactNo));
			var implicitGuardian = input.GuardianResponsibilityConfirmed != true && input.MainContactRelationship == null &&
				!Present(input.FatherDetails) && !Present(input.MotherDetails) && Present(input.GuardianDetails) &&
				string.IsNullOrEmpty((await students.GetAsync(studentId)).GetProperty<string>(StudentFamilyContactSelection.SelectionKey));
			if ((input.MainContactRelationship == "guardian" || implicitGuardian) && input.GuardianResponsibilityConfirmed != true &&
				(await family.GetFamilyInfoAsync(studentId)).MainContactRelationship != "guardian")
				throw new BusinessException("Students:Family:GuardianResponsibilityConfirmationRequired",
					"Confirm that neither parent is handling school-contact responsibility before choosing Guardian.");
		}
	}
	public async Task ApplyAsync(Guid studentId, string section, string json, Guid? changeRequestId = null, bool divisionOnly = false)
	{
		using var applying = context.Begin(studentId, section);
		switch (section)
		{
			case "custom-details": await customDetails.ApplyAsync(studentId, json); break;
			case "general": await general.UpdateGeneralInfoAsync(studentId, Deserialize<UpdateGeneralInfoDto>(json)); break;
			case "family": await family.UpdateFamilyInfoAsync(studentId, Deserialize<UpdateFamilyInfoDto>(json)); break;
			case "communication": await communication.UpdateCommunicationInfoAsync(studentId, Deserialize<UpdateCommunicationInfoDto>(json)); break;
			case "additional": await additional.UpdateAdditionalDetailsAsync(studentId, Deserialize<UpdateAdditionalDetailsDto>(json)); break;
			case "medical": await medical.UpdateMedicalRecordsAsync(studentId, Deserialize<UpdateMedicalRecordsDto>(json)); break;
			case "bank": await bank.UpdateBankDetailsAsync(studentId, Deserialize<UpdateBankDetailsDto>(json)); break;
			case "previous-school": await previous.UpdatePreviousSchoolDetailsAsync(studentId, Deserialize<UpdatePreviousSchoolDetailsDto>(json)); break;
			case "placement": await placement.ApplyAsync(studentId, Deserialize<StudentRecordPlacementPayload>(json), divisionOnly); break;
			case StudentRecordGrNumberService.Section: await grNumbers.AssignAsync(studentId, Deserialize<StudentRecordGrNumberPayload>(json)); break;
			case "status": await placement.ApplyStatusAsync(studentId, Deserialize<StudentRecordStatusPayload>(json)); break;
			case "photo":
				var photo = Deserialize<StudentRecordPhotoPayload>(json);
				var student = await students.GetAsync(studentId);
				var change = changeRequestId.HasValue ? await changes.FindAsync(c => c.Id == changeRequestId && c.TenantId == student.TenantId && c.StudentId == studentId && c.Section == "photo") : null;
				if (change == null || change.Status is not ("Approved" or "Scheduled") || Canonical(change.PayloadJson) != Canonical(json))
					throw new BusinessException("Students:Records:InvalidPhotoDraft");
				var draft = await photoDrafts.GetAsync(x => x.Id == photo.PhotoDraftId && x.StudentId == studentId && x.TenantId == student.TenantId);
				if (draft.UploadedBy != change.RequestedBy) throw new BusinessException("Students:Records:InvalidPhotoDraft");
				student.SetPhotoBlobName(draft.BlobName);
				await students.UpdateAsync(student);
				break;
			default: throw new BusinessException("Students:Records:InvalidSection");
		}
	}
	internal static string CapturePhoto(Student student) => CapturePhoto(student.Id, student.PhotoBlobName);

	public static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(json))));
	public static string Canonical(string json)
	{
		var node = JsonNode.Parse(json);
		return Sort(node)?.ToJsonString(JsonOptions) ?? "null";
	}
	private static JsonNode? Sort(JsonNode? node) => node switch
	{
		JsonObject obj => new JsonObject(obj.OrderBy(x => x.Key, StringComparer.Ordinal)
			.Select(x => new KeyValuePair<string, JsonNode?>(x.Key, Sort(x.Value)))),
		JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
		_ => node?.DeepClone()
	};
	private static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOptions)!;
	private static Type PayloadType(string section) => section switch
	{
		"general" => typeof(UpdateGeneralInfoDto), "family" => typeof(UpdateFamilyInfoDto),
		"communication" => typeof(UpdateCommunicationInfoDto), "additional" => typeof(UpdateAdditionalDetailsDto),
		"medical" => typeof(UpdateMedicalRecordsDto), "bank" => typeof(UpdateBankDetailsDto),
		"previous-school" => typeof(UpdatePreviousSchoolDetailsDto), "placement" => typeof(StudentRecordPlacementPayload),
		"status" => typeof(StudentRecordStatusPayload), "photo" => typeof(StudentRecordPhotoPayload),
		StudentRecordGrNumberService.Section => typeof(StudentRecordGrNumberPayload),
		_ => throw new BusinessException("Students:Records:InvalidSection")
	};
	public async Task EnsurePhotoDraftAsync(Guid studentId, Guid requester, string json)
	{
		var payload = Deserialize<StudentRecordPhotoPayload>(json);
		var student = await students.GetAsync(studentId);
		var draft = await photoDrafts.FindAsync(x => x.Id == payload.PhotoDraftId && x.StudentId == studentId && x.TenantId == student.TenantId && x.UploadedBy == requester);
		if (draft == null || draft.ExpiresAt < DateTimeOffset.UtcNow)
			throw new BusinessException("Students:Records:InvalidPhotoDraft");
	}
}
