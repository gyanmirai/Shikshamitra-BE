using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using ShikshaMitra.Common;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeOnboardingProfileWriter(
	IEmployeeRepository employeeRepository,
	IEmployeeAdditionalDetailsRepository additionalDetailsRepository,
	EmployeeManager employeeManager,
	IGuidGenerator guids,
	ICurrentTenant tenant) : ITransientDependency
{
	internal async Task ApplyAsync(Guid employeeId, List<WorkExperience> workExperiences,
		EmployeeApplicationFamilyInfoDto? family, EmployeeApplicationAdditionalInfoDto? additional)
	{
		if (workExperiences.Count > 0)
		{
			var updatedEmployee = await employeeManager.UpdateExperienceInfoByEmployeeIdAsync(employeeId, workExperiences);
			await employeeRepository.UpdateAsync(updatedEmployee, autoSave: true);
		}

		await ApplyFamilyInfoAsync(employeeId, family);
		await ApplyAdditionalInfoAsync(employeeId, additional);
	}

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
				guids.Create(),
				tenant.Id,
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
		await additionalDetailsRepository.UpdateAsync(existingDetails);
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
}
