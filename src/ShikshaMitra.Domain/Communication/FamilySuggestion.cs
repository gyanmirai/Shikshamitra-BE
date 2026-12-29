using System;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

[DisableAuditing]
public sealed class FamilySuggestion : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid SenderId { get; private set; }
	public string SenderName { get; private set; } = string.Empty;
	public Guid? StandardId { get; private set; }
	public Guid? DivisionId { get; private set; }
	public string Scope { get; private set; } = string.Empty;
	public string Title { get; private set; } = string.Empty;
	public string Description { get; private set; } = string.Empty;
	public string Visibility { get; private set; } = string.Empty;
	public DateTimeOffset CreatedAt { get; private set; }
	public string? Feedback { get; private set; }

	public bool SendFeedback(string message)
	{
		var feedback = FamilyCommunicationValues.Text(message, 4000);
		if (Feedback == feedback) return false;
		if (Feedback != null) throw new BusinessException(FamilyCommunicationErrorCodes.SuggestionFeedbackAlreadySent);
		Feedback = feedback;
		return true;
	}

	private FamilySuggestion() { }

	public FamilySuggestion(Guid id, Guid tenantId, Guid senderId, string senderName,
		Guid? standardId, Guid? divisionId, string scope, string title, string description,
		string visibility, DateTimeOffset createdAt) : base(id)
	{
		TenantId = Check.NotDefaultOrNull<Guid>(tenantId, nameof(tenantId));
		SenderId = Check.NotDefaultOrNull<Guid>(senderId, nameof(senderId));
		Scope = FamilyCommunicationValues.Choice(scope, "School", "Class");
		Visibility = FamilyCommunicationValues.Choice(visibility, "Public", "Private");
		if (Scope == "Class" && (!standardId.HasValue || !divisionId.HasValue))
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidSuggestion);
		StandardId = Scope == "Class" ? standardId : null;
		DivisionId = Scope == "Class" ? divisionId : null;
		// Private records retain only their ownership linkage, never a sender name.
		SenderName = Visibility == "Public" ? FamilyCommunicationValues.Text(senderName, 256) : string.Empty;
		Title = FamilyCommunicationValues.Text(title, 200);
		Description = FamilyCommunicationValues.Text(description, 4000);
		CreatedAt = createdAt.ToUniversalTime();
	}
}

internal static class FamilyCommunicationValues
{
	internal static string Text(string value, int maximumLength)
	{
		var trimmed = value?.Trim();
		if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > maximumLength)
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidRequest);
		return trimmed;
	}

	internal static string Choice(string value, params string[] choices) =>
		Array.Find(choices, option => string.Equals(value, option, StringComparison.OrdinalIgnoreCase))
			?? throw new BusinessException(FamilyCommunicationErrorCodes.InvalidRequest);
}

