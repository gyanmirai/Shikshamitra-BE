using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Records;

public class StudentDashboardPreviewBatch_Tests
{
	private readonly ICurrentTenant _tenant = new CurrentTenant(AsyncLocalCurrentTenantAccessor.Instance);
	private readonly IUnitOfWorkManager _units = Substitute.For<IUnitOfWorkManager>();

	private StudentDashboardPreviewBatch Batch() =>
		new(_tenant, _units, NullLogger<StudentDashboardPreviewBatch>.Instance);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_failed_school_does_not_skip_the_next_school_or_leak_its_context(bool failOnComplete)
	{
		var schools = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
		var visits = new List<Guid>();
		var first = Substitute.For<IUnitOfWork>();
		var middle = Substitute.For<IUnitOfWork>();
		var last = Substitute.For<IUnitOfWork>();
		_units.Begin(Arg.Is<AbpUnitOfWorkOptions>(o => !o.IsTransactional), true).Returns(first, middle, last);
		if (failOnComplete)
			middle.CompleteAsync(default).Returns(Task.FromException(new InvalidOperationException()));

		var result = await Batch().RunAsync(schools, () =>
		{
			visits.Add(_tenant.Id!.Value);
			if (!failOnComplete && _tenant.Id == schools[1])
				throw new InvalidOperationException();
			return Task.CompletedTask;
		}, default);

		result.ShouldBe((2, 1));
		visits.ShouldBe(schools);
		_tenant.Id.ShouldBeNull();
		await first.Received(1).CompleteAsync(default);
		await middle.Received(failOnComplete ? 1 : 0).CompleteAsync(default);
		await last.Received(1).CompleteAsync(default);
		middle.Received(1).Dispose();
	}

	[Fact]
	public async Task Host_cancellation_stops_the_batch_and_restores_tenant_context()
	{
		using var cancellation = new CancellationTokenSource();
		var unit = Substitute.For<IUnitOfWork>();
		_units.Begin(Arg.Any<AbpUnitOfWorkOptions>(), true).Returns(unit);
		var calls = 0;

		await Should.ThrowAsync<OperationCanceledException>(() => Batch().RunAsync(
			[Guid.NewGuid(), Guid.NewGuid()], () =>
			{
				calls++;
				cancellation.Cancel();
				return Task.FromCanceled(cancellation.Token);
			}, cancellation.Token));

		calls.ShouldBe(1);
		_tenant.Id.ShouldBeNull();
		unit.Received(1).Dispose();
		await unit.DidNotReceive().CompleteAsync(Arg.Any<CancellationToken>());
	}
}
