using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionFeeStructureReader_Tests
{
	[Theory]
	[InlineData(true, 1, DateTimeKind.Utc)]
	[InlineData(true, 1, DateTimeKind.Local)]
	[InlineData(true, 1, DateTimeKind.Unspecified)]
	[InlineData(false, 0, DateTimeKind.Utc)]
	public async Task Published_scoped_candidates_and_snapshot_preserve_the_clock_instant(bool headActive, int count, DateTimeKind clockKind)
	{
		var year = Guid.NewGuid(); var board = Guid.NewGuid(); var medium = Guid.NewGuid(); var standard = Guid.NewGuid();
		var cycle = new AdmissionCycle(Guid.NewGuid(), null, "QA", "QA", year, DateTime.Today, DateTime.Today.AddDays(30));
		var offering = new AdmissionOffering(Guid.NewGuid(), null, cycle.Id, null, board, medium, Guid.NewGuid(), standard, "QA", true, null, null);
		var application = new AdmissionApplication(Guid.NewGuid(), null, "QA", Guid.NewGuid(), null, cycle.Id, offering.Id, Guid.NewGuid(), Guid.NewGuid());
		var metadata = new FeeStructureMetadata(Guid.NewGuid(), null, year, board, medium, null, "QA");
		var wrongYear = new FeeStructureMetadata(Guid.NewGuid(), null, Guid.NewGuid(), board, medium, null, "Wrong year");
		var wrongBoard = new FeeStructureMetadata(Guid.NewGuid(), null, year, Guid.NewGuid(), medium, null, "Wrong board");
		var wrongMedium = new FeeStructureMetadata(Guid.NewGuid(), null, year, board, Guid.NewGuid(), null, "Wrong medium");
		var wrongTenant = new FeeStructureMetadata(Guid.NewGuid(), Guid.NewGuid(), year, board, medium, null, "Other tenant");
		FeeStructure Structure(Guid metadataId, Guid classId, bool published) {
			var row = new FeeStructure(Guid.NewGuid(), null, metadataId, classId, "QA"); if (published) row.Lock(); return row; }
		var matching = Structure(metadata.Id, standard, true);
		var alternative = Structure(metadata.Id, standard, true);
		alternative.CreationTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		matching.CreationTime = alternative.CreationTime.AddDays(1);
		var rows = new[] { matching, Structure(metadata.Id, standard, false), Structure(metadata.Id, Guid.NewGuid(), true),
			alternative, Structure(wrongYear.Id, standard, true), Structure(wrongBoard.Id, standard, true),
			Structure(wrongMedium.Id, standard, true), Structure(wrongTenant.Id, standard, true) };
		var head = new FeeHead(Guid.NewGuid(), null, year, Guid.NewGuid(), "Form", null, false, null, Guid.NewGuid(), headActive);
		var details = rows.Select(row => new FeeStructureDetail(Guid.NewGuid(), null, row.Id, head.Id, 200m, true, false, null, null));
		var offerings = Substitute.For<IRepository<AdmissionOffering, Guid>>(); offerings.GetAsync(offering.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(offering);
		var cycles = Substitute.For<IRepository<AdmissionCycle, Guid>>(); cycles.GetAsync(cycle.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(cycle);
		var reader = new AdmissionFeeStructureReader(offerings, cycles, Repository([metadata, wrongYear, wrongBoard, wrongMedium, wrongTenant]), Repository(rows), Repository(details), Repository([head]));
		var instant = new DateTime(2026, 10, 8, 17, 38, 25, DateTimeKind.Utc);
		var clockValue = clockKind == DateTimeKind.Utc ? instant : DateTime.SpecifyKind(instant.ToLocalTime(), clockKind);
		var clock = Substitute.For<IClock>(); clock.Now.Returns(clockValue);
		var services = Substitute.For<IAbpLazyServiceProvider>(); services.LazyGetRequiredService<IClock>().Returns(clock);
		var configuredDefault = new FeeStructureClassDefault(standard, null);
		configuredDefault.Select(matching);
		var defaults = Repository([configuredDefault]);
		services.LazyGetRequiredService<IRepository<FeeStructureClassDefault, Guid>>().Returns(defaults);
		reader.LazyServiceProvider = services;
		var result = await reader.GetCandidatesAsync(application);
		result.Count.ShouldBe(count * 2);
		if (headActive) {
			var classDefault = result.Single(candidate => candidate.IsClassDefault);
			classDefault.StructureId.ShouldBe(matching.Id);
			classDefault.Heads.Single().ConfiguredAmount.ShouldBe(200m);
			classDefault.Heads.Single().IsOptional.ShouldBeFalse();
			var snapshot = await reader.CreateSnapshotAsync(application, Guid.NewGuid(), "INR", new() { StructureId = matching.Id }, Guid.NewGuid());
			snapshot.SavedAt.UtcDateTime.ShouldBe(instant); snapshot.SavedAt.Offset.ShouldBe(TimeSpan.Zero);
		}
	}

	[Fact]
	public async Task New_Admission_Selections_Use_The_Replacement_And_Existing_Selections_Keep_Their_Pin()
	{
		var year = Guid.NewGuid();
		var board = Guid.NewGuid();
		var medium = Guid.NewGuid();
		var standard = Guid.NewGuid();
		var cycle = new AdmissionCycle(Guid.NewGuid(), null, "QA", "QA", year, DateTime.Today, DateTime.Today.AddDays(30));
		var offering = new AdmissionOffering(Guid.NewGuid(), null, cycle.Id, null, board, medium, Guid.NewGuid(),
			standard, "QA", true, null, null);
		var application = new AdmissionApplication(Guid.NewGuid(), null, "QA", Guid.NewGuid(), null, cycle.Id,
			offering.Id, Guid.NewGuid(), Guid.NewGuid());
		var metadata = new FeeStructureMetadata(Guid.NewGuid(), null, year, board, medium, null, "QA");
		var source = new FeeStructure(Guid.NewGuid(), null, metadata.Id, standard, "School fees");
		source.Lock();
		var replacement = new FeeStructure(Guid.NewGuid(), null, metadata.Id, standard, "School fees Revision 2");
		replacement.SetRevision(source, 2);
		replacement.SetProperty(PublishedFeeStructureSelection.ReplacementReason, "Updated policy");
		replacement.Lock();
		var rows = new List<FeeStructure> { source };
		var head = new FeeHead(Guid.NewGuid(), null, year, Guid.NewGuid(), "Tuition", null, false, null, Guid.NewGuid(), true);
		var details = new[] { source, replacement }.Select(row =>
			new FeeStructureDetail(Guid.NewGuid(), null, row.Id, head.Id, 200m, true, false, null, null));
		var offerings = Substitute.For<IRepository<AdmissionOffering, Guid>>();
		offerings.GetAsync(offering.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(offering);
		var cycles = Substitute.For<IRepository<AdmissionCycle, Guid>>();
		cycles.GetAsync(cycle.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(cycle);
		var reader = new AdmissionFeeStructureReader(offerings, cycles, Repository([metadata]), Repository(rows),
			Repository(details.ToList()), Repository([head]));
		var clock = Substitute.For<IClock>();
		clock.Now.Returns(DateTime.UtcNow);
		var services = Substitute.For<IAbpLazyServiceProvider>();
		services.LazyGetRequiredService<IClock>().Returns(clock);
		var configuredDefault = new FeeStructureClassDefault(standard, null);
		configuredDefault.Select(source);
		var defaults = Repository([configuredDefault]);
		services.LazyGetRequiredService<IRepository<FeeStructureClassDefault, Guid>>().Returns(defaults);
		reader.LazyServiceProvider = services;

		var saved = await reader.CreateSnapshotAsync(application, Guid.NewGuid(), "INR",
			new() { StructureId = source.Id }, Guid.NewGuid());
		rows.Add(replacement);
		(await reader.GetCandidatesAsync(application)).Single().StructureId.ShouldBe(replacement.Id);
		await Should.ThrowAsync<BusinessException>(() => reader.CreateSnapshotAsync(application, Guid.NewGuid(), "INR",
			new() { StructureId = source.Id }, Guid.NewGuid()));
		application.SaveFeeSelection(saved, hasPaymentEvidence: false);
		var candidates = await reader.GetCandidatesAsync(application);
		candidates.Select(row => row.StructureId).ShouldContain(source.Id);
		candidates.Single(row => row.IsClassDefault).StructureId.ShouldBe(replacement.Id);
		application.GetFeeSelection()!.RevisionNumber.ShouldBe(source.RevisionNumber);
	}

	private static IRepository<T, Guid> Repository<T>(IEnumerable<T> rows) where T : class, Volo.Abp.Domain.Entities.IEntity<Guid>
	{
		var repository = Substitute.For<IRepository<T, Guid>>();
		repository.GetQueryableAsync().Returns(_ => rows.AsQueryable());
		repository.AsyncExecuter.Returns(new AsyncQueryableExecuter([]));
		repository.GetListAsync(Arg.Any<Expression<Func<T, bool>>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
			.Returns(call => rows.Where(call.Arg<Expression<Func<T, bool>>>().Compile()).ToList());
		repository.FindAsync(Arg.Any<Expression<Func<T, bool>>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
			.Returns(call => rows.FirstOrDefault(call.Arg<Expression<Func<T, bool>>>().Compile()));
		return repository;
	}
}
