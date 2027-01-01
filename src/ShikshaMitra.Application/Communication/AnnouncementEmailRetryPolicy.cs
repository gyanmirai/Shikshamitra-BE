using System;

namespace ShikshaMitra.Communication;

internal static class AnnouncementEmailRetryPolicy
{
	internal static TimeSpan? GetDelay(string? errorCode, int failedAttemptNumber, Guid attemptId,
		DateTimeOffset now, DateTimeOffset? dueAt)
	{
		if (failedAttemptNumber is < 1 or >= 3 || !dueAt.HasValue) return null;

		var delay = errorCode switch
		{
			SmtpCommunicationChannelGateway.TemporaryRejection =>
				TimeSpan.FromMinutes(failedAttemptNumber == 1 ? 1 : 5),
			SmtpCommunicationChannelGateway.QuotaExceeded =>
				TimeSpan.FromHours(failedAttemptNumber == 1 ? 6 : 24),
			_ => (TimeSpan?)null
		};
		if (!delay.HasValue) return null;

		// Stagger retries to avoid simultaneously retrying an entire school's rejected batch.
		var retryDelay = delay.Value + TimeSpan.FromSeconds(attemptId.ToByteArray()[0] % 60);
		return dueAt.Value - now > retryDelay ? retryDelay : null;
	}
}
