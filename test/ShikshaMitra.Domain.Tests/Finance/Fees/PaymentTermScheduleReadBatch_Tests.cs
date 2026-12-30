using System;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Finance.Fees;

public class PaymentTermScheduleReadBatch_Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_term_is_read_once_for_all_heads_without_changing_their_schedules(bool undated)
    {
        var rule = undated ? DemandGenerationRule.OnInstallmentStartDate : DemandGenerationRule.OnDueDate;
        DateTime? dueDate = undated ? null : new DateTime(2026, 4, 10);
        var demandDate = undated ? new DateTime(2026, 4, 1) : new DateTime(2026, 4, 10);
        var term = new PaymentTerm(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), "Shared term", "SHARED", null,
            false, HolidayShiftingMethod.None, rule, null, InitialDemandStatus.Draft);
        var version = new PaymentTermVersion(Guid.NewGuid(), null, term.Id, 1, PaymentTermVersionStatus.Published,
            HolidayShiftingMethod.None, rule, null, null, null);
        version.Installments.Add(new PaymentTermInstallment(Guid.NewGuid(), version.Id, 1, "Annual",
            new(2026, 4, 1), new(2027, 3, 31), demandDate, dueDate, 100m, true, false));
        term.Versions.Add(version);
        var repository = Substitute.For<IRepository<PaymentTerm, Guid>>();
        repository.FindAsync(term.Id, Arg.Any<bool>(), default).Returns(term);
        repository.GetListAsync(Arg.Any<System.Linq.Expressions.Expression<Func<PaymentTerm, bool>>>(), Arg.Any<bool>(), default)
            .Returns([term]);
        var structure = new FeeStructure(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), "Batch read");
        for (var index = 0; index < 10; index++)
        {
            var detail = new FeeStructureDetail(Guid.NewGuid(), null, structure.Id, Guid.NewGuid(), 1000m + index,
                false, false, null, null);
            detail.AttachPaymentTerm(term.Id, version.Id);
            structure.AddDetail(detail);
        }

        var schedules = await new PaymentTermScheduleResolver(repository).ResolveAllAsync(structure);

        Assert.Equal(10, schedules.Count);
        Assert.All(schedules, schedule =>
        {
            Assert.True(schedule.IsValid);
            Assert.Equal(version.Id, schedule.PaymentTermVersionId);
            var installment = Assert.Single(schedule.Installments);
            Assert.Equal(100m, installment.AllocationPercentage);
            Assert.Equal(dueDate, installment.DueDate);
            Assert.Equal(demandDate, installment.DemandDate);
        });
        Assert.Equal(10045m, schedules.Sum(schedule => schedule.AnnualAmount));
        var databaseReads = repository.ReceivedCalls().Count(call => call.GetMethodInfo().Name is "FindAsync" or "GetAsync" or "GetListAsync");
        Assert.Equal(1, databaseReads);
    }
}
