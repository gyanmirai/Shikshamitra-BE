using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class NotificationInfo : AggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }

	public Guid? EmployeeId { get; private set; }
	public Guid? RuleId { get; private set; }
	public DateOnly? AttendanceDate { get; private set; }
	public DateTime? DueAt { get; private set; }
	public int Attempts { get; private set; }
	public string DeliveryStatus { get; private set; } = "PENDING";

	public string ReceiverName { get; set; } = string.Empty;

	public DateTimeOffset NotificationTime { get; set; }

	public string ReceiverRole { get; set; } = string.Empty;

	public EmployeeAttendanceStatusType NotificationType { get; set; }

	public bool IsDelivered { get; private set; }

	public static NotificationInfo Queue(Guid school, Guid employee, Guid rule, DateOnly date,
		EmployeeAttendanceStatusType status, string name, DateTime utcNow) =>
		new()
		{
			Id = Guid.NewGuid(), TenantId = school, EmployeeId = employee, RuleId = rule,
			AttendanceDate = date, NotificationType = status, ReceiverName = name, ReceiverRole = "Staff",
			NotificationTime = new DateTimeOffset(utcNow), DueAt = utcNow
		};

	public bool TryClaim(DateTime utcNow, bool eligible)
	{
		if (DueAt is null || DueAt > utcNow) return false;
		if (DeliveryStatus == "PROCESSING")
		{
			// A crash after the handoff cannot prove whether SMTP accepted the message.
			Finish("UNCERTAIN");
			return false;
		}
		if (DeliveryStatus != "PENDING") return false;
		if (!eligible)
		{
			Finish("CANCELLED");
			return false;
		}
		Attempts++;
		DeliveryStatus = "PROCESSING";
		DueAt = utcNow.AddMinutes(15);
		return true;
	}

	public void RecordOutcome(int attempt, DateTime utcNow, bool? accepted, bool temporary)
	{
		if (DeliveryStatus != "PROCESSING" || Attempts != attempt) return;
		if (accepted == false && temporary && Attempts < 3)
		{
			DeliveryStatus = "PENDING";
			DueAt = utcNow.AddMinutes(Attempts == 1 ? 1 : 5);
			return;
		}
		Finish(accepted switch { true => "ACCEPTED", false => "FAILED", null => "UNCERTAIN" });
	}

	// Only a definite rejection may be retried. Keep the original row so the
	// worker rechecks the attendance mark, rule and current login on every claim.
	public bool TryRequestRetry(string token, DateTime utcNow)
	{
		if (DeliveryStatus != "FAILED" || IsDelivered || DueAt != null || Attempts is < 1 or > 3 ||
			RuleId == null || EmployeeId == null || AttendanceDate == null || token != ConcurrencyStamp)
			return false;
		DeliveryStatus = "PENDING";
		DueAt = utcNow;
		return true;
	}

	private void Finish(string status)
	{
		DeliveryStatus = status;
		IsDelivered = status == "ACCEPTED";
		DueAt = null;
	}
}
