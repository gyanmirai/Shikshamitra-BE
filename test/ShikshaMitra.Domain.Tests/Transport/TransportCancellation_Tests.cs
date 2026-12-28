using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportCancellation_Tests
{
	private static TransportCancellationRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
		Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Student", Guid.NewGuid(),
		new DateOnly(2026, 12, 31), "Moving elsewhere");

	[Fact]
	public void Outstanding_dues_do_not_prevent_approval_or_disappear_from_the_record()
	{
		var request = Request();
		request.Approve(new DateOnly(2026, 12, 31), Guid.NewGuid(), DateTime.UtcNow, null, "Settled", 2000m, 1000m, 400m);
		request.Status.ShouldBe(TransportApplicationStatus.Approved);
		request.FinanceOutstanding.ShouldBe(2000m);
		request.FinanceCancelledAmount.ShouldBe(1000m);
		request.FinancePrepaidCredit.ShouldBe(400m);
		Should.Throw<BusinessException>(() => request.Withdraw());
	}

	[Fact]
	public void Hold_and_withdraw_do_not_create_an_effective_service_end()
	{
		var request = Request();
		request.Decide(TransportApplicationStatus.Hold, Guid.NewGuid(), DateTime.UtcNow, "Reviewing the request");
		request.Withdraw();
		request.Status.ShouldBe(TransportApplicationStatus.Cancelled);
		request.EffectiveLastServiceDate.ShouldBeNull();
	}

	[Fact]
	public void Discussion_records_the_request_and_server_supplied_sender_identity()
	{
		var requestId = Guid.NewGuid();
		var senderId = Guid.NewGuid();
		var clientId = Guid.NewGuid();
		var message = new TransportRequestMessage(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			requestId, senderId, clientId, "Parent", "Parent", "  Please clarify the final service date.  ");
		message.RequestId.ShouldBe(requestId);
		message.SenderId.ShouldBe(senderId);
		message.ClientMessageId.ShouldBe(clientId);
		message.Text.ShouldBe("Please clarify the final service date.");
		Should.Throw<ArgumentException>(() => new TransportRequestMessage(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), requestId, senderId, clientId, "Parent", "Unknown", "Message"));
	}
}
