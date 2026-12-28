using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionInquiryEmailQueue_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Due_batch_excludes_history_and_future_work_and_does_not_skip_after_dispatch()
	{
		var repository = GetRequiredService<IAdmissionInquiryRepository>();
		var tenant = GetRequiredService<ICurrentTenant>();
		var filters = GetRequiredService<IDataFilter>();
		var schoolA = Guid.NewGuid();
		var schoolB = Guid.NewGuid();
		var cutoff = DateTime.UtcNow;
		var dueAt = cutoff.AddMinutes(-1);
		AdmissionInquiry Create(Guid? school) => new(Guid.NewGuid(), school, Guid.NewGuid().ToString(), Guid.NewGuid(), null,
			"Queue test", "9876543210", "queue@example.invalid", AdmissionInquirySource.WalkIn, null);
		AdmissionInquiry Request(Guid? school, DateTime date)
		{
			var inquiry = Create(school);
			AdmissionInquiryAcknowledgementEmailDispatcher.Request(inquiry);
			inquiry.SetAcknowledgementEmailState("Pending", date);
			return inquiry;
		}

		var firstSchool = Enumerable.Range(0, 204).Select(_ => Request(schoolA, dueAt)).ToArray();
		var secondSchool = Request(schoolB, dueAt);
		var history = Enumerable.Range(0, 1000).Select(_ => Create(schoolA)).ToArray();
		var future = Request(schoolA, cutoff.AddMinutes(5));
		var terminal = Request(schoolA, dueAt);
		terminal.SetAcknowledgementEmailState("Queued");
		var deleted = Request(schoolA, dueAt);
		using (tenant.Change(schoolA))
		{
			await WithUnitOfWorkAsync(async () =>
			{
				await repository.InsertManyAsync(firstSchool.Concat(history).Concat([future, terminal, deleted]), true);
				await repository.DeleteAsync(deleted, true);
			});
			var scoped = await WithUnitOfWorkAsync(() => repository.GetDueEmailBatchAsync(cutoff, null, Guid.Empty, 300));
			scoped.Select(item => item.Id).ToHashSet().SetEquals(firstSchool.Select(item => item.Id)).ShouldBeTrue();
		}
		using (tenant.Change(schoolB))
			await WithUnitOfWorkAsync(() => repository.InsertAsync(secondSchool, true));
		using (tenant.Change(null))
			await WithUnitOfWorkAsync(() => repository.InsertAsync(Request(null, dueAt), true));

		using (filters.Disable<IMultiTenant>())
		{
			var first = await WithUnitOfWorkAsync(() => repository.GetDueEmailBatchAsync(cutoff, null, Guid.Empty, 200));
			first.Count.ShouldBe(200);
			var cursor = first[^1];
			using (tenant.Change(first[0].TenantId))
			using (filters.Enable<IMultiTenant>())
			{
				await WithUnitOfWorkAsync(async () =>
				{
					var item = await repository.GetAsync(first[0].Id);
					item.SetAcknowledgementEmailState("Queued");
					await repository.UpdateAsync(item, true);
				});
			}
			var next = await WithUnitOfWorkAsync(() => repository.GetDueEmailBatchAsync(cutoff, cursor.NextEmailDueAt, cursor.Id, 200));
			next.Count.ShouldBe(5);
			var all = first.Concat(next).Select(item => item.Id).ToArray();
			all.Length.ShouldBe(205);
			all.ToHashSet().SetEquals(firstSchool.Select(item => item.Id).Append(secondSchool.Id)).ShouldBeTrue();
			var remaining = await WithUnitOfWorkAsync(() => repository.GetDueEmailBatchAsync(cutoff, null, Guid.Empty, 300));
			remaining.Count.ShouldBe(204);
			remaining.ShouldNotContain(item => item.Id == first[0].Id);
		}
	}
}
