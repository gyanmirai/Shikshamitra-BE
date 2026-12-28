using System;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

/// <summary>
/// Accepts concurrent requests to process due outbox rows. False signals a full queue.
/// Acceptance never confirms delivery or transfers ownership of the rows.
/// </summary>
public interface IAttendanceMailQueue
{
	Task<bool> TryEnqueueAsync(AttendanceMailBatch batch, CancellationToken token);
}

/// <summary>A repeatable request for one school. Recipient data stays in the database.</summary>
public sealed record AttendanceMailBatch
{
	public const int MaxSize = 10;
	public Guid SchoolId { get; }
	public DateTime CutoffUtc { get; }
	public int Limit { get; }

	public AttendanceMailBatch(Guid schoolId, DateTime cutoffUtc, int limit)
	{
		if (schoolId == Guid.Empty) throw new ArgumentException("A school is required.", nameof(schoolId));
		if (cutoffUtc == default || cutoffUtc.Kind != DateTimeKind.Utc)
			throw new ArgumentException("A UTC cutoff is required.", nameof(cutoffUtc));
		if (limit is < 1 or > MaxSize) throw new ArgumentOutOfRangeException(nameof(limit));
		SchoolId = schoolId;
		CutoffUtc = cutoffUtc;
		Limit = limit;
	}
}
