using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public partial class StudentOnboardingAppService
{
	private static readonly Expression<Func<WorklistRow, int>> SetupStatusOrder = row =>
		row.Case.Status == StudentOnboardingStatus.NeedsAttention ? 1 :
		row.Case.Status == StudentOnboardingStatus.ReadyForActivation ? 2 :
		row.Case.Status == StudentOnboardingStatus.Completed ? 3 :
		row.Case.Status == StudentOnboardingStatus.Cancelled ? 4 : 0;

	private sealed class WorklistRow
	{
		public StudentOnboardingCase Case { get; set; } = null!;
		public string StudentName { get; set; } = string.Empty;
		public string OwnerName { get; set; } = string.Empty;
		public Guid StandardId { get; set; }
		public string StandardName { get; set; } = string.Empty;
		public Guid? DivisionId { get; set; }
		public string DivisionName { get; set; } = string.Empty;
		public int? RollNumber { get; set; }
	}

	// The input query is already tenant- and academically scoped. Keep filtering, counting and paging in SQL.
	private async Task<IQueryable<WorklistRow>> GetWorklistQueryAsync(
		IQueryable<StudentOnboardingCase> cases, StudentOnboardingListInput input)
	{
		var students = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
		var owners = await LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>().GetQueryableAsync();
		var divisions = await divisionRepository.GetQueryableAsync();
		var standards = AdmissionStandardLabelQuery.ForDetail(await standardRepository.GetQueryableAsync(), await boardRepository.GetQueryableAsync());
		var enrollments = await GetScopedCurrentOnboardingEnrollmentsAsync();
		var useCurrentPlacement = input.UseCurrentPlacement;
		var query = from item in cases
			join student in students on item.StudentId equals student.Id into studentGroup
			from student in studentGroup.DefaultIfEmpty()
			join owner in owners on item.AssignedToUserId equals (Guid?)owner.Id into ownerGroup
			from owner in ownerGroup.DefaultIfEmpty()
			join enrollment in enrollments on new { Id = item.StudentEnrollmentId, item.StudentId, item.AcademicYearId }
				equals new { Id = (Guid?)enrollment.Id, enrollment.StudentId, enrollment.AcademicYearId } into enrollmentGroup
			from enrollment in enrollmentGroup.DefaultIfEmpty()
			let useEnrollment = useCurrentPlacement && enrollment != null && item.Status != StudentOnboardingStatus.Cancelled
			let standardId = useEnrollment ? enrollment!.StandardId ?? item.IntendedStandardId : item.IntendedStandardId
			let divisionId = useEnrollment ? enrollment!.DivisionId : item.DivisionId
			join division in divisions on divisionId equals (Guid?)division.Id into divisionGroup
			from division in divisionGroup.DefaultIfEmpty()
			join standard in standards on standardId equals standard.Id into standardGroup
			from standard in standardGroup.DefaultIfEmpty()
			select new WorklistRow
			{
				Case = item,
				StudentName = student == null ? "" : ((student.FirstName ?? "") +
					((student.MiddleName ?? "").Trim() == "" ? "" : " " + student.MiddleName) +
					((student.LastName ?? "").Trim() == "" ? "" : " " + student.LastName)).Trim(),
				OwnerName = owner == null ? "Not assigned" :
					((owner.Name ?? "").Trim() == "" && (owner.Surname ?? "").Trim() == "" ? owner.UserName :
					((owner.Name ?? "") + " " + (owner.Surname ?? "")).Trim()),
				StandardId = standardId,
				StandardName = standard == null ? "" : standard!.Name,
				DivisionId = divisionId,
				DivisionName = division == null ? "" : division!.Name,
				RollNumber = enrollment != null && item.Status != StudentOnboardingStatus.Cancelled ? enrollment.RollNumber : item.RollNumber
			};
		if (input.IncludeUnassignedDivisions == true)
		{
			var selectedDivisionId = input.DivisionId ?? input.DivisionIds[0];
			query = query.Where(row => (!row.DivisionId.HasValue || row.DivisionId == selectedDivisionId) &&
				divisions.Any(division => division.Id == selectedDivisionId && division.StandardId == row.StandardId));
		}
		else if (input.UnassignedDivisionOnly == true)
			query = query.Where(row => !row.DivisionId.HasValue);
		else
		{
			if (input.DivisionId.HasValue) query = query.Where(row => row.DivisionId == input.DivisionId.Value);
			if (input.DivisionIds.Count > 0) query = query.Where(row => row.DivisionId.HasValue && Enumerable.Contains(input.DivisionIds, row.DivisionId.Value));
		}
		if (input.PlacementDivisionId.HasValue)
			query = query.Where(row => row.DivisionId == input.PlacementDivisionId.Value);
		query = FilterWorklistText(query, input.StudentNameFilter, input.StudentNameOperator, false);
		query = FilterWorklistText(query, input.OwnerNameFilter, input.OwnerNameOperator, true);

		if (input.RollNumberFilter.HasValue || input.RollNumberMin.HasValue || input.RollNumberMax.HasValue)
		{
			var operation = input.RollNumberOperator ?? "equals";
			if (operation == "between")
			{
				// The contract validator guarantees both bounds before this query is constructed.
				var minimum = input.RollNumberMin.GetValueOrDefault();
				var maximum = input.RollNumberMax.GetValueOrDefault();
				query = query.Where(row => row.RollNumber >= minimum && row.RollNumber <= maximum);
			}
			else
			{
				var value = input.RollNumberFilter.GetValueOrDefault();
				query = operation switch
				{
					"equals" => query.Where(row => row.RollNumber == value),
					"greaterThan" => query.Where(row => row.RollNumber > value),
					"lessThan" => query.Where(row => row.RollNumber < value),
					_ => throw OnboardingRuleConfiguration.Invalid("Choose a supported Roll number filter.")
				};
			}
		}
		return query;
	}

	private static IQueryable<WorklistRow> FilterWorklistText(
		IQueryable<WorklistRow> query, string? filter, string? operation, bool owner)
	{
		if (string.IsNullOrWhiteSpace(filter)) return query;
		var value = filter.Trim().ToLowerInvariant();
		return (owner, operation ?? "contains") switch
		{
			(false, "contains") => query.Where(row => row.StudentName.ToLower().Contains(value)),
			(false, "equals") => query.Where(row => row.StudentName.ToLower() == value),
			(false, "startsWith") => query.Where(row => row.StudentName.ToLower().StartsWith(value)),
			(false, "endsWith") => query.Where(row => row.StudentName.ToLower().EndsWith(value)),
			(true, "contains") => query.Where(row => row.OwnerName.ToLower().Contains(value)),
			(true, "equals") => query.Where(row => row.OwnerName.ToLower() == value),
			(true, "startsWith") => query.Where(row => row.OwnerName.ToLower().StartsWith(value)),
			(true, "endsWith") => query.Where(row => row.OwnerName.ToLower().EndsWith(value)),
			_ => throw OnboardingRuleConfiguration.Invalid("Choose a supported student or owner name filter.")
		};
	}

	private static IOrderedQueryable<WorklistRow> SortWorklist(IQueryable<WorklistRow> query, string? sorting)
	{
		if (string.IsNullOrWhiteSpace(sorting))
			return query.OrderByDescending(row => row.Case.CreationTime).ThenBy(row => row.Case.Id);
		var parts = sorting.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var descending = parts.Length == 2 && string.Equals(parts[1], "desc", StringComparison.OrdinalIgnoreCase);
		var ordered = (parts[0], descending) switch
		{
			("StudentName", false) => query.OrderBy(row => row.StudentName),
			("StudentName", true) => query.OrderByDescending(row => row.StudentName),
			("OwnerName" or "AssignedToUserName", false) => query.OrderBy(row => row.OwnerName),
			("OwnerName" or "AssignedToUserName", true) => query.OrderByDescending(row => row.OwnerName),
			("DivisionName", false) => query.OrderBy(row => row.DivisionName),
			("DivisionName", true) => query.OrderByDescending(row => row.DivisionName),
			("Placement", false) => query.OrderBy(row => row.StandardName).ThenBy(row => row.DivisionName),
			("Placement", true) => query.OrderByDescending(row => row.StandardName).ThenByDescending(row => row.DivisionName),
			("RollNumber", false) => query.OrderBy(row => row.RollNumber == null).ThenBy(row => row.RollNumber),
			("RollNumber", true) => query.OrderBy(row => row.RollNumber == null).ThenByDescending(row => row.RollNumber),
			("Status", false) => query.OrderBy(row => row.Case.Status),
			("Status", true) => query.OrderByDescending(row => row.Case.Status),
			("SetupStatus", false) => query.OrderBy(SetupStatusOrder),
			("SetupStatus", true) => query.OrderByDescending(SetupStatusOrder),
			_ => throw OnboardingRuleConfiguration.Invalid("Choose a supported worklist sort.")
		};
		return ordered.ThenBy(row => row.Case.Id);
	}
}
