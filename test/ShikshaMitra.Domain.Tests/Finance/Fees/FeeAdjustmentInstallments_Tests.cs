using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeAdjustment;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Entities;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Repositories;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund.Repositories;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Domain.Finance.Fees;

public class FeeAdjustmentInstallments_Tests
{
    [Theory]
    [InlineData(FeeAdjustmentKind.OutstandingReduction)]
    [InlineData(FeeAdjustmentKind.UnpaidTransfer)]
    public async Task Approval_reduces_only_the_selected_dues_without_recording_cash(FeeAdjustmentKind kind)
    {
        var (manager, request, july, august, june) = BuildRequest(kind);
        var checker = Guid.NewGuid();

        await manager.ApplyAsync(request, checker, null, [(july.Id, 2000d), (august.Id, 9996d)]);

        july.OutstandingAmount.ShouldBe(92m);
        july.PaidAmount.ShouldBe(7904m);
        july.AdjustmentCreditAmount.ShouldBe(2000m);
        july.Status.ShouldBe(FeeStatus.Partial);
        august.OutstandingAmount.ShouldBe(0m);
        august.PaidAmount.ShouldBe(0m);
        august.AdjustmentCreditAmount.ShouldBe(9996m);
        august.Status.ShouldBe(FeeStatus.Paid);
        june.OutstandingAmount.ShouldBe(1500m);
        request.Kind.ShouldBe(FeeAdjustmentKind.OutstandingReduction);
        request.Status.ShouldBe(FeeAdjustmentStatus.Applied);
        request.TargetAllocations.Select(line => line.DueFeeId).ShouldBe([july.Id, august.Id]);
    }

    [Fact]
    public async Task Changed_balance_blocks_the_entire_approval()
    {
        var (manager, request, july, august, _) = BuildRequest(FeeAdjustmentKind.OutstandingReduction);
        august.ApplyPayment(50m);

        var error = await Should.ThrowAsync<BusinessException>(() =>
            manager.ApplyAsync(request, Guid.NewGuid(), null, [(july.Id, 2000d), (august.Id, 9996d)]));

        error.Code.ShouldBe(FeeAdjustmentErrorCodes.SelectedInstallmentsChanged);
        request.Status.ShouldBe(FeeAdjustmentStatus.Pending);
        july.OutstandingAmount.ShouldBe(2092m);
        july.AdjustmentCreditAmount.ShouldBe(0m);
        august.AdjustmentCreditAmount.ShouldBe(0m);
    }

    private static (FeeAdjustmentManager Manager, FeeAdjustmentRequest Request, DueFee July, DueFee August, DueFee June)
        BuildRequest(FeeAdjustmentKind kind)
    {
        var year = Guid.NewGuid();
        var student = Guid.NewGuid();
        var head = new FeeHead(Guid.NewGuid(), null, year, Guid.NewGuid(), "School Fees",
            FeeHeadModule.Finance, false, null, Guid.NewGuid());
        var july = new DueFee(Guid.NewGuid(), null, student, head.Id, MonthEnum.July, 2026, false, 9996m, new DateTime(2026, 7, 10));
        var august = new DueFee(Guid.NewGuid(), null, student, head.Id, MonthEnum.August, 2026, false, 9996m, new DateTime(2026, 8, 10));
        var june = new DueFee(Guid.NewGuid(), null, student, head.Id, MonthEnum.June, 2026, false, 1500m, new DateTime(2026, 6, 10));
        july.ApplyPayment(7904m);
        var dues = Substitute.For<IDueFeeRepository>();
        dues.GetListAsync(Arg.Any<Expression<Func<DueFee, bool>>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call => new[] { june, july, august }.Where(call.Arg<Expression<Func<DueFee, bool>>>().Compile()).ToList());
        var heads = Substitute.For<IRepository<FeeHead, Guid>>();
        heads.GetListAsync(Arg.Any<Expression<Func<FeeHead, bool>>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call => new[] { head }.Where(call.Arg<Expression<Func<FeeHead, bool>>>().Compile()).ToList());
        var manager = new FeeAdjustmentManager(Substitute.For<IFeeAdjustmentRepository>(),
            Substitute.For<IFeeRefundRepository>(), dues, heads,
            Substitute.For<IRepository<FeeCollectionDueFeeAllocation, Guid>>(),
            Substitute.For<IRepository<FeeRecordMetadata, Guid>>(),
            Substitute.For<IRepository<FeePaymentReceipt, Guid>>(), Substitute.For<IStudentRepository>(),
            Substitute.For<ICurrentTenant>());
        var request = new FeeAdjustmentRequest(Guid.NewGuid(), null, student, year, Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Adjust selected fees", "ADJ-TEST", 11996d);
        request.SetProperty("AdjustmentKind", (int)kind);
        request.SetSourceLines([
            new FeeAdjustmentSourceLine(Guid.NewGuid(), request.Id, july.Id, head.Id, july.Month, july.Year, 2000d),
            new FeeAdjustmentSourceLine(Guid.NewGuid(), request.Id, august.Id, head.Id, august.Month, august.Year, 9996d),
        ]);
        return (manager, request, july, august, june);
    }
}
