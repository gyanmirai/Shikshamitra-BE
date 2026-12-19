using System;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record AppraisalEvent(string Action, Guid UserId, DateTimeOffset At,
	Guid? ReviewerId = null, Guid? ReviewerUserId = null, string? Reason = null);
