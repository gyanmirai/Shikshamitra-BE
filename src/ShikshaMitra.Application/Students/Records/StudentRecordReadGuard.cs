using System;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

/// <summary>Shared registration reads honor the record policy once a student is operational.</summary>
public class StudentRecordReadGuard(StudentRecordsAccessService access, IPermissionChecker permissions) : ITransientDependency
{
	public Task EnsureAsync(Guid studentId, string section) => EnsureAsync(studentId, section, null);

	internal async Task EnsureAsync(Guid studentId, string section, StudentProfileReadContext? read)
	{
		await EnsureViewAsync(read);
		await EnsureVisibilityAsync(await access.EnsureReadableAsync(studentId), section);
	}

	internal async Task EnsurePhotoAsync(Student student)
	{
		await EnsureViewAsync(null);
		await EnsureVisibilityAsync(await access.EnsureReadablePhotoAsync(student), "photo");
	}

	private async Task EnsureViewAsync(StudentProfileReadContext? read)
	{
		const string view = ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View;
		var granted = read == null ? await permissions.IsGrantedAsync(view) : await read.HasPermissionAsync(permissions, view);
		if (!granted)
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
	}

	private async Task EnsureVisibilityAsync(StudentRecordsAccess record, string section)
	{
		if (record.Access != "Full") throw new BusinessException("Students:Records:SummaryOnly");
		if (StudentRecordVisibility.IsMasked(record.Policy, section, await access.GetDatabaseRoleNamesAsync()))
			throw new BusinessException("Students:Records:RestrictedFields");
	}
	public static string Section(string operation) => operation switch
	{
		"GetRegistrationGeneralDetailsByIdAsync" => "general", "GetFamilyInfoAsync" => "family",
		"GetCommunicationInfoAsync" => "communication", "GetAdditionalDetailsAsync" => "additional",
		"GetMedicalRecordsAsync" => "medical", "GetBankDetailsAsync" => "bank",
		"GetPreviousSchoolDetailsAsync" => "previous-school", "GetPhotoAsync" => "photo",
		_ => throw new BusinessException("Students:Records:InvalidSection")
	};
}
