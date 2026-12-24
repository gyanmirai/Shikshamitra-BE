using System;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

public static class HrSetupReviewTestData
{
	public static Employee Employee(Guid id, Guid tenantId, Guid roleId, int index = 0) => new(id, tenantId, id,
		index == 0 ? "SYNTHETIC-REVIEW" : $"REVIEW-{index}",
		new EmployeeBasicInfo(ProfilePictureBlobName: null, FirstName: "Synthetic", LastName: "Reviewer", MiddleName: null,
			ShortName: "SR", EmployeeStatusType: null, DateOfBirth: null, FamilyCast: null, CastType: null, GenderType: null,
			Religion: null, MaritalStatus: null, BloodGroup: null, MobileNo: null, SecondaryMobileNo: null, Email: "synthetic@example.test",
			PanNo: $"ABCDE{1234 + index:D4}F", AdharNo: $"{index:D12}", Address1: null, Address2: null, Address3: null, Department: null, Designation: null,
			DateOfJoining: new DateOnly(2026, 6, 1), EmployeeGroup: null, Qualification: null, RoleId: roleId,
			IdentificationMark1: null, City: null, State: null, Country: null, PinCode: null, ShiftId: null), null, null);
}
