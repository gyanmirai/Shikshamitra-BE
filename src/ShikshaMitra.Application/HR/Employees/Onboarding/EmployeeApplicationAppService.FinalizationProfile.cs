using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Policies;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService
{
	private const string DefaultPolicyAssignmentReason = "Staff onboarding default policy assignment";
	private const string DefaultPolicyConfirmationTokenMarker = "__employee_onboarding_default_policy_assignment__";

	private async Task ApplyFamilyInfoAsync(Guid employeeId, EmployeeApplicationFamilyInfoDto? familyInfo)
	{
		if (!HasFamilyInfo(familyInfo))
		{
			return;
		}

		await employeeManager.Value.UpdateFamilyInfoByEmployeeIdAsync(
			employeeId,
			MapToContactDetails(familyInfo?.FatherDetails),
			MapToContactDetails(familyInfo?.MotherDetails),
			MapToContactDetails(familyInfo?.SpouseDetails));
	}

	private async Task ApplyAdditionalInfoAsync(Guid employeeId, EmployeeApplicationAdditionalInfoDto? additionalInfo)
	{
		if (!HasAdditionalInfo(additionalInfo))
		{
			return;
		}

		var existingDetails = await additionalDetailsRepository.Value.GetByEmployeeIdAsync(employeeId);
		if (existingDetails == null)
		{
			await additionalDetailsRepository.Value.InsertAsync(new EmployeeAdditionalDetails(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				employeeId,
				bplCardNo: null,
				personWithDisability: additionalInfo!.PersonWithDisability,
				secondLanguage: additionalInfo.SecondLanguage?.Trim(),
				libraryMember: additionalInfo.IsLibraryMember,
				transportMember: additionalInfo.IsTransportMember));
			return;
		}

		existingDetails.Update(
			bplCardNo: existingDetails.BplCardNo,
			personWithDisability: additionalInfo!.PersonWithDisability,
			secondLanguage: additionalInfo.SecondLanguage?.Trim(),
			libraryMember: additionalInfo.IsLibraryMember,
			transportMember: additionalInfo.IsTransportMember);
		await additionalDetailsRepository.Value.UpdateAsync(existingDetails);
	}

	private static ContactDetails? MapToContactDetails(EmployeeApplicationFamilyMemberDto? input) =>
		input == null || IsEmptyFamilyMember(input)
			? null
			: new ContactDetails(
				name: input.Name?.Trim(),
				occupation: input.Occupation?.Trim(),
				contactNo: input.MobileNo?.Trim(),
				address1: input.Address1?.Trim(),
				address2: input.Address2?.Trim(),
				address3: input.Address3?.Trim(),
				city: input.City?.Trim(),
				stateName: input.State?.Name?.Trim(),
				stateIsoCode: input.State?.IsoCode?.Trim(),
				countryName: input.Country?.Name?.Trim(),
				countryIsoCode: input.Country?.IsoCode?.Trim(),
				pinCode: input.Pincode?.Trim());

	private static bool HasFamilyInfo(EmployeeApplicationFamilyInfoDto? input) =>
		input != null &&
		(!IsEmptyFamilyMember(input.FatherDetails) ||
		 !IsEmptyFamilyMember(input.MotherDetails) ||
		 !IsEmptyFamilyMember(input.SpouseDetails));

	private static bool HasAdditionalInfo(EmployeeApplicationAdditionalInfoDto? input) =>
		input != null &&
		(input.PersonWithDisability ||
		 input.IsLibraryMember ||
		 input.IsTransportMember ||
		 !string.IsNullOrWhiteSpace(input.SecondLanguage));

	private static bool IsEmptyFamilyMember(EmployeeApplicationFamilyMemberDto? input) =>
		input == null ||
		(string.IsNullOrWhiteSpace(input.Name) &&
		 string.IsNullOrWhiteSpace(input.Occupation) &&
		 string.IsNullOrWhiteSpace(input.MobileNo) &&
		 string.IsNullOrWhiteSpace(input.Address1) &&
		 string.IsNullOrWhiteSpace(input.Address2) &&
		 string.IsNullOrWhiteSpace(input.Address3) &&
		 string.IsNullOrWhiteSpace(input.City) &&
		 string.IsNullOrWhiteSpace(input.Pincode) &&
		 IsEmptyLocation(input.Country) &&
		 IsEmptyLocation(input.State));

	private static bool IsEmptyLocation(EmployeeApplicationLocationInfo? input) =>
		input == null ||
		(string.IsNullOrWhiteSpace(input.Name) && string.IsNullOrWhiteSpace(input.IsoCode));

	private async Task EnsureFinalizationPolicyOverrideAsync(CreateEmployeePersonalInfoDto personalInfo, Guid employeeId)
	{
		if (personalInfo.PolicyOverride != null)
		{
			return;
		}

		var dateOfJoining = personalInfo.DateOfJoining.ToDateTime(TimeOnly.MinValue);
		var academicYearQuery = await academicYearRepository.Value.GetQueryableAsync();
		var academicYear = await AsyncExecuter.FirstOrDefaultAsync(academicYearQuery.Where(x =>
			x.StartDate <= dateOfJoining &&
			x.EndDate >= dateOfJoining));

		if (academicYear == null)
		{
			throw new BusinessException(HRErrorCodes.AcademicYearRequiredForPolicyResolution);
		}

		var resolved = await policyResolver.Value.ResolveAsync(
			employeeId,
			dateOfJoining,
			academicYear.Id);
		if (resolved.Assignment != null)
			return;

		var policyOverride = new CreateEmployeePolicyOverrideDto
		{
			AcademicYearId = resolved.AcademicYearId,
			AttendancePolicyId = resolved.AttendancePolicy.Id,
			PayrollPolicyId = resolved.PayrollPolicy.Id,
			LeavePolicyId = resolved.LeavePolicy?.Id
				?? throw new BusinessException(HRErrorCodes.DefaultLeavePolicyRequired),
			EffectiveFrom = dateOfJoining,
			AssignmentReason = DefaultPolicyAssignmentReason,
			ConfirmationToken = DefaultPolicyConfirmationTokenMarker
		};
		var writer = LazyServiceProvider.LazyGetRequiredService<EmployeePersonalInfoPolicyOverrideWriter>();
		await writer.CheckAccessAsync(policyOverride);
		await writer.ApplyAsync(await employeeRepository.Value.GetAsync(employeeId), policyOverride);
	}
}
