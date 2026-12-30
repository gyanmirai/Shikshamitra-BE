using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Charges;

public sealed partial class ChargeWorkflowPerformanceApi_Tests
{
	private sealed record Fixture(Guid[] Students, Guid[] History, Guid[] Update, Guid[] Approve, Guid[] Reject, Guid[] Cancel, Guid[] Delete);

	private async Task<Fixture> SeedAsync(Guid categoryId, Guid reviewerId)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var makerId = Guid.Parse(TestAuthHandler.TestUserId);
		var year = Factory.SeededAcademicYearId;
		var board = Factory.SeededBoardId;
		var medium = Factory.SeededMediumId;
		var standard = Factory.SeededStandardId;
		var division = Factory.SeededDivisionId;
		var due = DateTimeOffset.UtcNow.AddDays(30);
		using var scope = Factory.Services.CreateScope();
		var provider = scope.ServiceProvider;
		using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = provider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var db = await provider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var category = await provider.GetRequiredService<IRepository<ChargeCategory, Guid>>().GetAsync(categoryId);
		var incomeId = category.IncomeCategoryId!.Value;
		var incomeName = (await provider.GetRequiredService<IRepository<TransactionCategory, Guid>>().GetAsync(incomeId)).Name;
		var metadata = new FeeStructureMetadata(Guid.NewGuid(), tenantId, year, board, medium, null, "ChargePerf fee structure");
		var structure = new FeeStructure(Guid.NewGuid(), tenantId, metadata.Id, standard, "ChargePerf structure");
		db.Set<FeeStructureMetadata>().Add(metadata);
		db.Set<FeeStructure>().Add(structure);
		var students = Enumerable.Range(0, RosterSize).Select(i => new Student(Guid.NewGuid(), tenantId,
			$"ChargePerf{i:D4}", null, "Student", year, board, medium, Factory.SeededMediumStageId,
			standard, division, rollNo: i + 1, status: StudentLifeCycleStatusEnum.Enrolled)).ToArray();
		db.Set<Student>().AddRange(students);
		db.Set<StudentFeeStructure>().AddRange(students.Select(student =>
			new StudentFeeStructure(Guid.NewGuid(), tenantId, student.Id, structure.Id, year)));
		var studentIds = students.Select(student => student.Id).ToArray();
		var requests = new List<ChargeRequest>();
		var lines = new List<Charge>();
		var payments = new List<FeeRecordMetadata>();
		var allocations = new List<ChargeCollectionRecord>();

		Guid AddBatch(string name, Guid[] members, ChargeStatus status, decimal paymentAmount = 0m)
		{
			var request = new ChargeRequest(Guid.NewGuid(), tenantId, year, name, categoryId,
				"Synthetic charge benchmark", 500m, due, ChargePriority.Medium, board, medium, makerId,
				JsonSerializer.Serialize(Audience(members), JsonOptions));
			request.SetIncomeCategory(incomeId, incomeName);
			request.SetProperty("IsApprovalRequiredAtCreation", true);
			requests.Add(request);
			foreach (var studentId in members)
			{
				var line = new Charge(Guid.NewGuid(), tenantId, year, request.Id, name, categoryId, studentId,
					board, medium, standard, division, request.PurposeDescription, request.Amount, due,
					request.Priority, ChargeStatus.Pending, makerId);
				line.SetIncomeCategory(incomeId, incomeName);
				if (status == ChargeStatus.Approved) line.Approve(reviewerId, "Synthetic approval");
				if (status == ChargeStatus.Rejected) line.Reject(reviewerId, "Synthetic rejection");
				lines.Add(line);
				if (paymentAmount > 0m)
				{
					var payment = new FeeRecordMetadata(Guid.NewGuid(), tenantId, studentId, year,
						(double)paymentAmount, $"CP-{payments.Count:D8}", FeeCollectionStatus.Paid);
					payments.Add(payment);
					allocations.Add(new ChargeCollectionRecord(Guid.NewGuid())
					{
						TenantId = tenantId, StudentId = studentId, ChargeId = line.Id, Amount = paymentAmount,
						FeeRecordMetadataId = payment.Id, PaymentDate = DateTimeOffset.UtcNow
					});
				}
			}
			return request.Id;
		}

		var history = Enumerable.Range(0, HistoricalBatches).Select(i => AddBatch($"ChargePerf history {i:D3}",
			studentIds.Skip(i * HistoricalBatchSize % RosterSize).Take(HistoricalBatchSize).ToArray(),
			(i % 4) switch { 0 => ChargeStatus.Pending, 3 => ChargeStatus.Rejected, _ => ChargeStatus.Approved },
			(i % 4) switch { 1 => 200m, 2 => 500m, _ => 0m })).ToArray();
		Guid[] Commands(string operation, ChargeStatus status) => Enumerable.Range(0, Samples + 1)
			.Select(i => AddBatch($"ChargePerf {operation} {i:D3}", studentIds.Skip(i).Take(WriteBatchSize).ToArray(), status)).ToArray();
		var fixture = new Fixture(studentIds, history, Commands("update", ChargeStatus.Pending),
			Commands("approve", ChargeStatus.Pending), Commands("reject", ChargeStatus.Pending),
			Commands("cancel", ChargeStatus.Approved), Commands("delete", ChargeStatus.Pending));
		db.Set<ChargeRequest>().AddRange(requests);
		db.Set<Charge>().AddRange(lines);
		db.Set<FeeRecordMetadata>().AddRange(payments);
		db.Set<ChargeCollectionRecord>().AddRange(allocations);
		await uow.CompleteAsync();
		return fixture;
	}
}
