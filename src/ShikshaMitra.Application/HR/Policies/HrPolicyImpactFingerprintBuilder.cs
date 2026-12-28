using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShikshaMitra.HR.Policies;

internal static class HrPolicyImpactFingerprintBuilder
{
	public static string BuildAssignment(
		Guid? tenantId, Guid? userId, string action, HrPolicyAssignmentTargetType targetType, string targetKey,
		CreateUpdateHrPolicyAssignmentDto proposal, HrPolicyAssignment? existing, List<HrPolicyAssignment> otherOverrides)
	{
		var upsert = action == HrPolicyAssignmentImpactService.EmployeeOverrideUpsertAction;
		var removing = action is "delete" or HrPolicyAssignmentImpactService.EmployeeOverrideDisableAction;
		var reason = string.IsNullOrWhiteSpace(proposal.AssignmentReason) ? null : proposal.AssignmentReason.Trim();
		var payload = new
		{
			tenantId,
			userId,
			targetType,
			targetKey,
			Version = existing?.ConcurrencyStamp,
			Overrides = otherOverrides.OrderBy(x => x.Id).Select(x => new { x.Id, x.ConcurrencyStamp }),
			From = DateOnly.FromDateTime(proposal.EffectiveFrom),
			Reason = upsert ? reason ?? "Staff payroll step override" : reason,
			Changes = removing ? null : new
			{
				DisplayName = upsert ? null : proposal.TargetDisplayName?.Trim() ?? "",
				proposal.AttendancePolicyId,
				proposal.PayrollPolicyId,
				proposal.LeavePolicyId,
				To = proposal.EffectiveTo is { } end ? DateOnly.FromDateTime(end) : (DateOnly?)null,
				proposal.Priority,
				proposal.IsActive
			}
		};
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
	}

	public static string Build(HrPolicyImpactPreviewDto preview)
	{
		var payload = new
		{
			LeaveFingerprint = preview.LeaveImpact?.Fingerprint,
			preview.AssessmentFingerprint,
			preview.AffectedEmployeeCount,
			preview.AffectedAssignmentCount,
			Warnings = preview.Warnings
				.Select(x => new { Severity = NormalizeToken(x.Severity), x.Code, x.Message })
				.OrderBy(x => x.Severity)
				.ThenBy(x => x.Code, StringComparer.Ordinal)
				.ThenBy(x => x.Message, StringComparer.Ordinal)
				.ToList(),
			AffectedEmployees = preview.AffectedEmployees
				.Select(x => new { x.EmployeeId, x.EmployeeCode, x.EmployeeName, x.Department, x.RoleId, x.ShiftId, x.EmployeeType })
				.OrderBy(x => x.EmployeeId)
				.ThenBy(x => x.EmployeeCode, StringComparer.Ordinal)
				.ToList(),
			LockedPayrollMonths = preview.LockedPayrollMonths
				.Select(x => new { x.Year, x.Month, x.Label, Status = NormalizeToken(x.Status), x.Count })
				.OrderBy(x => x.Year)
				.ThenBy(x => x.Month)
				.ThenBy(x => x.Status, StringComparer.Ordinal)
				.ToList(),
			AffectedPayrollMonths = preview.AffectedPayrollMonths
				.Select(x => new { x.Year, x.Month, x.Label, Status = NormalizeToken(x.Status), x.Count })
				.OrderBy(x => x.Year)
				.ThenBy(x => x.Month)
				.ThenBy(x => x.Status, StringComparer.Ordinal)
				.ToList(),
			AffectedAttendanceEvaluationMonths = preview.AffectedAttendanceEvaluationMonths
				.Select(x => new { x.Year, x.Month, x.Label, Status = NormalizeToken(x.Status), x.Count })
				.OrderBy(x => x.Year)
				.ThenBy(x => x.Month)
				.ThenBy(x => x.Status, StringComparer.Ordinal)
				.ToList(),
			EffectiveAssignmentConflicts = preview.EffectiveAssignmentConflicts
				.Select(x => new
				{
					x.EmployeeId,
					x.Date,
					WinnerAssignmentId = x.WinningAssignment?.AssignmentId,
					WinnerTargetType = NormalizeToken(x.WinningAssignment?.TargetType),
					WinnerTargetKey = x.WinningAssignment?.TargetKey,
					WinnerPayrollPolicyId = x.WinningAssignment?.PayrollPolicyId,
					WinnerAttendancePolicyId = x.WinningAssignment?.AttendancePolicyId,
					Candidates = x.CandidateAssignments
						.Select(candidate => new
						{
							candidate.AssignmentId,
							TargetType = NormalizeToken(candidate.TargetType),
							candidate.TargetKey,
							candidate.PayrollPolicyId,
							candidate.AttendancePolicyId,
							candidate.EffectiveFrom,
							candidate.EffectiveTo,
							candidate.Priority,
							Status = NormalizeToken(candidate.Status),
							SkipReason = NormalizeToken(candidate.SkipReason)
						})
						.OrderBy(candidate => candidate.AssignmentId)
						.ThenBy(candidate => candidate.TargetType, StringComparer.Ordinal)
						.ThenBy(candidate => candidate.TargetKey, StringComparer.Ordinal)
						.ToList()
				})
				.OrderBy(x => x.EmployeeId)
				.ThenBy(x => x.Date)
				.ToList()
		};
		var json = JsonSerializer.Serialize(payload);
		var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json));
		return Convert.ToHexString(hash);
	}

	private static string NormalizeToken(string? value) =>
		(value ?? string.Empty).Trim().ToLowerInvariant();
}
