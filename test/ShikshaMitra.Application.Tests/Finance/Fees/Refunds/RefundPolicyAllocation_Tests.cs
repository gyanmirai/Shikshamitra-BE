using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Finance.Fees.FeeRefund;
using Xunit;

namespace ShikshaMitra.Application.Tests.Finance.Fees.Refunds;

public class RefundPolicyAllocation_Tests
{
    [Fact]
    public void Combined_Request_Allocates_Only_Within_Each_Payments_Remaining_Entitlement()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var lines = new[]
        {
            new RefundLineSpec(Guid.NewGuid(), first, Guid.NewGuid(), null, "Fee", "Term", 5000m, 5000m, 0m),
            new RefundLineSpec(Guid.NewGuid(), second, Guid.NewGuid(), null, "Fee", "Term", 10000m, 10000m, 0m)
        };
        var caps = new Dictionary<Guid, decimal> { [first] = 0m, [second] = 5000m };

        var result = FeeRefundAppService.AllocateCalculatedAmounts(lines, 5000m, caps);

        Assert.Equal(0m, result.Single(x => x.SourceAllocationId == first).CalculatedAmount);
        Assert.Equal(5000m, result.Single(x => x.SourceAllocationId == second).CalculatedAmount);
        Assert.Equal(15000m, result.Sum(x => x.Amount));
    }
}
