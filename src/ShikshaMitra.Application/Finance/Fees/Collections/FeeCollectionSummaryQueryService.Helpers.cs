using ShikshaMitra.Finance.Common;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Students;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Validation;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class FeeCollectionSummaryQueryService
{
	private static void EnsureNotEmpty(Guid value, string fieldName)
	{
		if (value != Guid.Empty) return;
		throw new AbpValidationException(
			"Validation failed",
			[new ValidationResult($"{fieldName} is required.", new[] { fieldName })]);
	}

	private static void EnsureSummaryContextIsValid(GetFeeCollectionSummaryInput input)
	{
		EnsureNotEmpty(input.AcademicYearId, nameof(input.AcademicYearId));
		EnsureNotEmpty(input.BoardId, nameof(input.BoardId));
		EnsureNotEmpty(input.EducationMediumId, nameof(input.EducationMediumId));
		FinanceClassDivisionFilterValidator.Validate(input);
	}

	private static List<FeeCollectionSummaryItemDto> MapToDto(List<FeeCollectionRawRow> rows)
		=> rows.ConvertAll(r =>
		{
			var overdue     = r.OverdueFees;
			return new FeeCollectionSummaryItemDto
			{
				StudentId        = r.StudentId,
				FinanceFeeAccountId = r.FinanceFeeAccountId,
				StudentName      = BuildFullName(r.FirstName, r.MiddleName, r.LastName),
				GrNumber         = r.GrNo,
				RollNumber       = r.RollNo,
				StandardId       = r.StandardId,
				DivisionId       = r.DivisionId,
				StandardDivision = string.IsNullOrEmpty(r.DivisionName)
					? r.StandardName
					: $"{r.StandardName} - {r.DivisionName}",
				TotalFees              = r.TotalFees ?? 0d,
				PaidFees               = r.PaidFees ?? 0d,
				RefundAmount           = r.RefundAmount,
				PendingFees            = FinanceMoneyPrecision.ToLegacyDouble(r.OutstandingFees),
				OverdueFees            = overdue ?? 0d,
				TotalCharges           = r.TotalCharges ?? 0d,
				PaidCharges            = r.PaidCharges,
				RefundChargeAmount     = r.RefundChargeAmount,
				RefundedCharges        = r.RefundedCharges,
				PendingCharges         = r.PendingCharges ?? 0d,
				TotalConcessionAmount  = r.TotalConcessionAmount ?? 0d,
				IsFeeStructureAssigned = r.IsFeeStructureAssigned,
				Status = GetSummaryStatus(r),
			};
		});

	private static string BuildFullName(string? first, string? middle, string? last)
		=> string.Join(" ", new[] { first, middle, last }.Where(p => !string.IsNullOrWhiteSpace(p)));

	private static FeeCollectionStatus GetSummaryStatus(FeeCollectionRawRow row)
	{
		if (!row.IsFeeStructureAssigned
			&& (row.TotalFees ?? 0d) == 0d
			&& (row.PaidFees ?? 0d) == 0d
			&& row.OutstandingFees == 0m
			&& (row.OverdueFees ?? 0d) == 0d
			&& (row.TotalCharges ?? 0d) == 0d
			&& (row.PendingCharges ?? 0d) == 0d)
			return FeeCollectionStatus.NoFeeAssigned;

		return row.OutstandingFees <= 0m && (row.PendingCharges ?? 0d) <= 0d
			? FeeCollectionStatus.Paid
			: (row.OverdueFees ?? 0d) > 0d
				? FeeCollectionStatus.Overdue
				: FeeCollectionStatus.Pending;
	}

	private static List<FeeCollectionRawRow> ApplyStatusFilter(
		List<FeeCollectionRawRow> rows, FeeCollectionStatus? status)
	{
		if (!status.HasValue) return rows;
		return status.Value switch
		{
			FeeCollectionStatus.Paid or FeeCollectionStatus.Overdue
				or FeeCollectionStatus.Pending or FeeCollectionStatus.NoFeeAssigned
				=> rows.Where(x => GetSummaryStatus(x) == status.Value).ToList(),
			_                           => rows,
		};
	}

	private static IOrderedEnumerable<FeeCollectionRawRow> ApplySorting(
		List<FeeCollectionRawRow> rows, string? sorting)
	{
		var sort = (sorting ?? string.Empty).Trim().ToLower();
		return sort switch
		{
			"studentname asc"      or "studentname"       => rows.OrderBy(x => x.LastName).ThenBy(x => x.FirstName),
			"studentname desc"                            => rows.OrderByDescending(x => x.LastName).ThenByDescending(x => x.FirstName),
			"rollnumber asc"       or "rollnumber"        => rows.OrderBy(x => x.RollNo),
			"rollnumber desc"                             => rows.OrderByDescending(x => x.RollNo),
			"grnumber asc"         or "grnumber"          => rows.OrderBy(x => x.GrNo),
			"grnumber desc"                               => rows.OrderByDescending(x => x.GrNo),
			"totalfees asc"        or "totalfees"         => rows.OrderBy(x => x.TotalFees),
			"totalfees desc"                              => rows.OrderByDescending(x => x.TotalFees),
			"paidfees asc"         or "paidfees"          => rows.OrderBy(x => x.PaidFees),
			"paidfees desc"                               => rows.OrderByDescending(x => x.PaidFees),
			"refundamount asc"     or "refundamount"      => rows.OrderBy(x => x.RefundAmount),
			"refundamount desc"                           => rows.OrderByDescending(x => x.RefundAmount),
			"pendingfees asc"      or "pendingfees"       => rows.OrderBy(x => x.OutstandingFees),
			"pendingfees desc"                            => rows.OrderByDescending(x => x.OutstandingFees),
			"overduefees asc"      or "overduefees"       => rows.OrderBy(x => x.OverdueFees),
			"overduefees desc"                            => rows.OrderByDescending(x => x.OverdueFees),
			"totalcharges asc"     or "totalcharges"      => rows.OrderBy(x => x.TotalCharges),
			"totalcharges desc"                           => rows.OrderByDescending(x => x.TotalCharges),
			"paidcharges asc"      or "paidcharges"       => rows.OrderBy(x => x.PaidCharges),
			"paidcharges desc"                            => rows.OrderByDescending(x => x.PaidCharges),
			"refundchargeamount asc" or "refundchargeamount" => rows.OrderBy(x => x.RefundChargeAmount),
			"refundchargeamount desc"                    => rows.OrderByDescending(x => x.RefundChargeAmount),
			"pendingcharges asc"   or "pendingcharges"    => rows.OrderBy(x => x.PendingCharges),
			"pendingcharges desc"                         => rows.OrderByDescending(x => x.PendingCharges),
			"standarddivision asc" or "standarddivision"  => rows.OrderBy(x => x.StandardName).ThenBy(x => x.DivisionName),
			"standarddivision desc"                       => rows.OrderByDescending(x => x.StandardName).ThenByDescending(x => x.DivisionName),
			_                                             => rows.OrderBy(x => x.LastName).ThenBy(x => x.FirstName),
		};
	}

	private async Task<IQueryable<Student>> BuildFilteredStudentQueryAsync(
		GetFeeCollectionSummaryInput input,
		CancellationToken cancellationToken = default)
	{
		var privileged = !input.StudentRecordsOnly && IsPrivilegedUser();
		var studentQ = (await financeScopeAccessService.GetScopedStudentsQueryAsync()).Where(s =>
			s.AcademicYearId == input.AcademicYearId && s.AcademicBoardId == input.BoardId &&
			s.AcademicMediumId == input.EducationMediumId &&
			(!input.StandardId.HasValue || s.StandardId == input.StandardId.Value) &&
			(!input.DivisionId.HasValue || s.DivisionId == input.DivisionId.Value) &&
			(s.Status == StudentLifeCycleStatusEnum.Enrolled ||
			 privileged && (s.Status == StudentLifeCycleStatusEnum.Left ||
			                s.Status == StudentLifeCycleStatusEnum.InActive)));
		if (!input.StudentRecordsOnly)
		{
			var historicalIds = await financeScopeAccessService.GetScopedFeeCollectionEnrollmentIdsQueryAsync(
				input.AcademicYearId, input.BoardId, input.EducationMediumId, input.StandardId,
				input.DivisionId, cancellationToken);
			var historical = (await studentRepository.GetQueryableAsync()).Where(s =>
				s.AcademicYearId != input.AcademicYearId && historicalIds.Contains(s.Id));
			studentQ = studentQ.Concat(historical);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var terms = input.Search.Split((char[]?)null,
				StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (terms.Length == 1 && terms[0].Length >= 2)
			{
				var term = terms[0].ToLower();
				studentQ = studentQ.Where(s =>
					(s.FirstName  != null && s.FirstName.ToLower().Contains(term))  ||
					(s.MiddleName != null && s.MiddleName.ToLower().Contains(term)) ||
					(s.LastName   != null && s.LastName.ToLower().Contains(term))   ||
					(s.RollNo     != null && s.RollNo.ToString()!.Contains(term)) ||
					(s.GrNumber   != null && s.GrNumber.ToLower().Contains(term)) ||
					(s.GrNo       != null && s.GrNo.ToString()!.Contains(term)));
			}
			else if (terms.Length > 1)
			{
				foreach (var word in terms)
				{
					var term = word.ToLower();
					studentQ = studentQ.Where(s =>
						(s.FirstName  != null && s.FirstName.ToLower().Contains(term))  ||
						(s.MiddleName != null && s.MiddleName.ToLower().Contains(term)) ||
						(s.LastName   != null && s.LastName.ToLower().Contains(term)) ||
						(s.GrNumber   != null && s.GrNumber.ToLower().Contains(term)) ||
						(s.GrNo       != null && s.GrNo.ToString()!.Contains(term)));
				}
			}
		}
		return studentQ;
	}

	private bool IsPrivilegedUser() =>
		CurrentUser.IsInRole("admin") || CurrentUser.IsInRole("Finance Officer");

	private async Task<IQueryable<FinanceFeeAccount>> BuildFilteredFeeAccountQueryAsync(
		GetFeeCollectionSummaryInput input, IQueryable<Guid> matchingStudentIds)
	{
		var query = (await financeScopeAccessService.GetScopedFeeCollectionAccountsQueryAsync(input.AcademicYearId))
			.Where(a => a.StructureId.HasValue);
		if (input.StudentRecordsOnly)
			return query.Where(a => a.StudentId.HasValue && matchingStudentIds.Contains(a.StudentId.Value));

		query = query.Where(a => a.BoardId == input.BoardId && a.EducationMediumId == input.EducationMediumId);
		if (input.StandardId.HasValue) query = query.Where(a => a.StandardId == input.StandardId.Value);
		if (input.DivisionId.HasValue) query = query.Where(a => a.DivisionId == input.DivisionId.Value);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var terms = input.Search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (terms.Length > 1 || terms.Length == 1 && terms[0].Length >= 2)
			{
				foreach (var word in terms)
				{
					var term = word.ToLower();
					query = query.Where(a => a.ApplicantName.ToLower().Contains(term) ||
						a.StudentId.HasValue && matchingStudentIds.Contains(a.StudentId.Value));
				}
			}
		}
		return query;
	}

	private readonly record struct StudentChargeAggregate(decimal TotalCharges, decimal PaidCharges, decimal PendingCharges)
	{
		public static StudentChargeAggregate Empty => new(0m, 0m, 0m);
	}

	private sealed class FeeCollectionRawRow
	{
		public Guid?   StudentId       { get; init; }
		public Guid?   FinanceFeeAccountId { get; init; }
		public string? FirstName       { get; init; }
		public string? MiddleName      { get; init; }
		public string? LastName        { get; init; }
		public string  GrNo            { get; init; } = string.Empty;
		public string  RollNo          { get; init; } = string.Empty;
		public Guid    StandardId      { get; set; }
		public string  StandardName    { get; init; } = string.Empty;
		public Guid    DivisionId      { get; set; }
		public string  DivisionName    { get; init; } = string.Empty;
		public double? TotalFees       { get; set; }
		public double? PaidFees        { get; set; }
		public decimal RefundAmount    { get; set; }
		public decimal OutstandingFees { get; set; }
		public double? OverdueFees     { get; set; }
		public double? TotalCharges    { get; set; }
		public decimal PaidCharges     { get; set; }
		public IReadOnlyList<RefundedChargeSummaryDto> RefundedCharges { get; set; } = [];
		public decimal RefundChargeAmount => RefundedCharges.Sum(charge => charge.Amount);
		public double? PendingCharges  { get; set; }
		public double? TotalConcessionAmount   { get; set; }
		public bool    IsFeeStructureAssigned  { get; set; }
	}
}
