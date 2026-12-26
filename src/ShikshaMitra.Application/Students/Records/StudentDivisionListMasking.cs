using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.Students.Records;

public sealed class StudentDivisionListMasking(
	StudentRecordsPolicyResolver policies,
	StudentRecordsAccessService access,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	internal async Task<Visibility> ResolveAsync(IQueryable<Student> query)
	{
		var roles = await access.GetDatabaseRoleNamesAsync();
		var academicYears = await asyncExecuter.ToListAsync(query.Select(student => student.AcademicYearId).Distinct());
		var (defaultPolicy, yearPolicies) = await policies.ResolvePoliciesAsync(academicYears.OfType<Guid>().ToArray());
		return new Visibility(defaultPolicy, yearPolicies, roles, academicYears.Contains(null));
	}

	internal sealed class Visibility(
		StudentRecordsPolicy defaultPolicy,
		IReadOnlyDictionary<Guid, StudentRecordsPolicy> yearPolicies,
		IReadOnlyList<string> roles,
		bool includesUnassignedYear)
	{
		public bool HasMaskedIdentity => (includesUnassignedYear && defaultPolicy.IsMasked("Identity", roles)) ||
			yearPolicies.Values.Any(policy => policy.IsMasked("Identity", roles));

		public IQueryable<Student> RestrictIdentitySearch(IQueryable<Student> query, bool includeContactMask = false)
		{
			bool IsVisible(StudentRecordsPolicy policy) => !policy.IsMasked("Identity", roles) &&
				(!includeContactMask || !policy.IsMasked("Contact", roles));
			var visibleYears = yearPolicies.Where(entry => IsVisible(entry.Value)).Select(entry => entry.Key).ToArray();
			var defaultVisible = IsVisible(defaultPolicy);
			return query.Where(student => (student.AcademicYearId.HasValue && Enumerable.Contains(visibleYears, student.AcademicYearId.Value)) ||
				(!student.AcademicYearId.HasValue && defaultVisible));
		}

		public void Apply(StudentDto student)
		{
			// A year introduced after the policy snapshot cannot disclose fields until its policy is resolved.
			var policy = student.AcademicYearId.HasValue ? yearPolicies.GetValueOrDefault(student.AcademicYearId.Value) : defaultPolicy;
			var identityMasked = policy == null || policy.IsMasked("Identity", roles);
			var generalMasked = policy == null || StudentRecordVisibility.IsMasked(policy, "general", roles);
			if (identityMasked)
			{
				student.StudentName = "Restricted";
				student.FirstName = student.MiddleName = student.LastName = null;
				student.GrNo = null;
				student.GrNumber = null;
				student.InquiryNo = string.Empty;
				student.FormNo = null;
				student.DateOfInquiry = null;
				student.Gender = null;
				student.Category = null;
				student.PreviousSchool = null;
				student.InquiryPreferenceId = null;
				student.InquiryPreference = null;
				student.HasPhoto = false;
				student.PhotoUrl = null;
			}
			if (generalMasked)
			{
				student.DateOfBirth = null;
				student.Age = null;
				student.Address = student.Address1 = student.Address2 = student.Address3 = null;
				student.City = null;
				student.State = null;
				student.Country = null;
				student.PinCode = null;
				student.PrimaryContactNo = student.SecondaryContactNo = student.Email = null;
			}
		}
	}
}
