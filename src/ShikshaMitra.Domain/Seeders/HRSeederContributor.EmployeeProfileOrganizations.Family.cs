using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.EducationBoards;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Seeders;

public partial class HRSeederContributor
{
	private static IEnumerable<(FamilyRelationType RelationType, ContactDetails? Details)> BuildSeedFamilyDetails(
		SuratSeedEmployeeProfile profile)
	{
		yield return (FamilyRelationType.Father, new ContactDetails(
			$"{profile.FirstName}bhai {profile.LastName}",
			profile.EmployeeGroup == EmployeeGroupType.Teaching ? "Retired Teacher" : "Retired Service Professional",
			BuildDemoMobile(profile.Mobile, 7),
			profile.Address1,
			profile.Address2,
			profile.Address3,
			profile.City,
			profile.State.Name,
			profile.State.IsoCode,
			profile.Country.Name,
			profile.Country.IsoCode,
			profile.PinCode));
		yield return (FamilyRelationType.Mother, new ContactDetails(
			$"{profile.FirstName}ben {profile.LastName}",
			"Homemaker",
			BuildDemoMobile(profile.Mobile, 8),
			profile.Address1,
			profile.Address2,
			profile.Address3,
			profile.City,
			profile.State.Name,
			profile.State.IsoCode,
			profile.Country.Name,
			profile.Country.IsoCode,
			profile.PinCode));
		if (profile.MaritalStatus == MaritalStatusType.Married)
		{
			yield return (FamilyRelationType.Spouse, new ContactDetails(
				profile.Gender == GenderType.Male ? $"Mitali {profile.LastName}" : $"Nirav {profile.LastName}",
				"Private Sector Professional",
				BuildDemoMobile(profile.Mobile, 9),
				profile.Address1,
				profile.Address2,
				profile.Address3,
				profile.City,
				profile.State.Name,
				profile.State.IsoCode,
				profile.Country.Name,
				profile.Country.IsoCode,
				profile.PinCode));
		}
	}

	private static string NormalizeRoleName(string roleName) => roleName.ToUpperInvariant();

	private static string GetSeedRoleCode(string roleName)
	{
		var normalized = roleName.Trim().ToUpperInvariant().Replace(" ", "");
		return normalized.Length >= 3 ? normalized[..3] : normalized.PadRight(3, 'X');
	}

	private static string ToBase36(int value)
	{
		const string chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
		var result = string.Empty;
		do
		{
			result = chars[value % 36] + result;
			value /= 36;
		} while (value > 0);

		return result;
	}
}
