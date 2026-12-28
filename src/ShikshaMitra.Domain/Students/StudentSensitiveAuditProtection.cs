using System;
using System.Linq;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Students;

/// <summary>Retains audit action metadata without storing identity, bank, or student form input values.</summary>
public sealed class StudentSensitiveAuditProtection : AuditLogContributor
{
	public override void PostContribute(AuditLogContributionContext context)
	{
		foreach (var action in context.AuditInfo.Actions)
		{
			if (IsStudentService(action.ServiceName))
				action.Parameters = "{}";
		}
		foreach (var entity in context.AuditInfo.EntityChanges)
		{
			if (entity.EntityTypeFullName?.StartsWith("ShikshaMitra.Students.", StringComparison.Ordinal) != true) continue;
			foreach (var change in entity.PropertyChanges)
			{
				if (!IsSensitiveProperty(change.PropertyName)) continue;
				change.OriginalValue = null;
				change.NewValue = null;
			}
		}
	}

	private static bool IsStudentService(string? service) =>
		service?.StartsWith("ShikshaMitra.Students.", StringComparison.Ordinal) == true ||
		service?.StartsWith("ShikshaMitra.Controllers.Student", StringComparison.Ordinal) == true ||
		service?.StartsWith("ShikshaMitra.HttpApi.Controllers.Student", StringComparison.Ordinal) == true;

	private static bool IsSensitiveProperty(string property) =>
		SensitiveFragments.Any(fragment => property.Contains(fragment, StringComparison.OrdinalIgnoreCase));

	private static readonly string[] SensitiveFragments =
		["Aadhaar", "Aadhar", "Adhar", "PanNo", "AccountNo", "Hash", "PayloadJson", "BeforeJson",
		 "SnapshotJson", "ValueJson", "ChangedFieldsJson", "ProposedValuesJson", "ValuesJson", "ExtraProperties"];
}
