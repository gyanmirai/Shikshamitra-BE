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

		await employeeManager.UpdateFamilyInfoByEmployeeIdAsync(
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

		var existingDetails = await additionalDetailsRepository.GetByEmployeeIdAsync(employeeId);
		if (existingDetails == null)
		{
			await additionalDetailsRepository.InsertAsync(new EmployeeAdditionalDetails(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				employeeId,
				bplCardNo: null,
				personWithDisability: additionalInfo!.PersonWithDisability,
				secondLanguage: additionalInfo.SecondLanguage,
				libraryMember: additionalInfo.IsLibraryMember,
				transportMember: additionalInfo.IsTransportMember));
			return;
		}

		existingDetails.Update(
			bplCardNo: existingDetails.BplCardNo,
			personWithDisability: additionalInfo!.PersonWithDisability,
			secondLanguage: additionalInfo.SecondLanguage,
			libraryMember: additionalInfo.IsLibraryMember,
			transportMember: additionalInfo.IsTransportMember);
		await additionalDetailsRepository.UpdateAsync(existingDetails);
	}

	private static ContactDetails? MapToContactDetails(EmployeeApplicationFamilyMemberDto? input) =>
		input == null || IsEmptyFamilyMember(input)
			? null
			: new ContactDetails(
				name: input.Name,
				occupation: input.Occupation,
				contactNo: input.MobileNo,
				address1: input.Address1,
				address2: input.Address2,
				address3: input.Address3,
				city: input.City,
				stateName: input.State?.Name,
				stateIsoCode: input.State?.IsoCode,
				countryName: input.Country?.Name,
				countryIsoCode: input.Country?.IsoCode,
				pinCode: input.Pincode);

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
		var academicYearQuery = await academicYearRepository.GetQueryableAsync();
		var academicYear = await AsyncExecuter.FirstOrDefaultAsync(academicYearQuery.Where(x =>
			x.StartDate <= dateOfJoining &&
			x.EndDate >= dateOfJoining));

		if (academicYear == null)
		{
			throw new BusinessException(HRErrorCodes.AcademicYearRequiredForPolicyResolution);
		}

		var resolved = await policyResolver.ResolveAsync(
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
		await writer.ApplyAsync(await employeeRepository.GetAsync(employeeId), policyOverride);
	}
}
