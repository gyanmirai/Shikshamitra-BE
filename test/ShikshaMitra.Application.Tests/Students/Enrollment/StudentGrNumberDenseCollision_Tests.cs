using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Dense_GR_collisions_are_read_in_batches_and_stop_at_first_free_number(bool numeric) => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var cycle = await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(offering.AdmissionCycleId));
		var prefix = numeric ? "" : "DENSE-";
		await WithUnitOfWorkAsync(async () =>
		{
			var students = Enumerable.Range(1, 130).Select(number =>
			{
				var student = new Student(Guid.NewGuid(), TestTenantId, "Collision", null, $"Student {number}", cycle.AcademicYearId,
					offering.BoardId, offering.MediumId, offering.StageId, offering.StandardId, null);
				student.AssignGrNumber(numeric ? number.ToString() : $"{prefix}{number:D4}");
				return student;
			}).ToArray();
			await _studentRepository.InsertManyAsync(students, true);
		});
		await WithUnitOfWorkAsync(async () =>
		{
			var allocator = GetRequiredService<StudentGrNumberAllocator>();
			var series = new StudentIdentifierSeries(Guid.NewGuid(), TestTenantId, cycle.AcademicYearId, null, StudentIdentifierType.GrNumber,
				"DENSE", "Dense test", prefix, "", 4, 1, 131, DateTime.UnixEpoch, null);
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.ChangeTracker.Clear();
			using var capture = new AcademicQueryCounter(db.Database.GetDbConnection());
			var result = await allocator.NextAvailableAsync(series, Guid.Empty, null, new GrCollisionReadContext(), DateTime.UtcNow);
			result.Sequence.ShouldBe(131); result.Value.ShouldBe($"{prefix}0131");
			series.NextSequence.ShouldBe(132);
			capture.ReadCommands.Count(sql => sql.Contains("AppStudents", StringComparison.Ordinal) || sql.Contains("StudentIdentifierAllocations", StringComparison.Ordinal)).ShouldBeLessThan(16);
			(await Should.ThrowAsync<BusinessException>(() => allocator.NextAvailableAsync(series, Guid.Empty, null, new GrCollisionReadContext(), DateTime.UtcNow)))
				.Code.ShouldBe(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable);
		});
	});
}
