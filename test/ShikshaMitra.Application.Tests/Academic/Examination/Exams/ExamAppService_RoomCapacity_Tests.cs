using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService_ScheduleStatus_Tests
{
	[Fact]
	public async Task Room_assignment_rejects_one_usable_seat_for_five_students_and_accepts_split_rooms()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using var tenant = _currentTenant.Change(TestTenantId);
			var (exam, mediumId) = await CreateScheduledExamAsync(ExamStatus.Pending);
			var divisionId = exam.ExamDivisions.Single().DivisionId;
			await AddCapacityTestStudentsAsync(exam, mediumId, divisionId, 1, 5);

			var smallRoom = await CreateCapacityTestRoomAsync(3, disabled: "2", reserved: "2,3,99");
			var extraRoom = await CreateCapacityTestRoomAsync(4);
			var input = new ExamRoomAssignmentRequestDto
			{
				IsRoomAssigned = true,
				Subjects = exam.ExamSubjects.Select(subject => new ExamRoomSubjectDto
				{
					SubjectId = subject.SubjectId,
					Divisions = [new() { DivisionId = divisionId, RoomIds = [smallRoom.Id, smallRoom.Id], Capacity = 100 }]
				}).ToList()
			};

			var rejected = await Should.ThrowAsync<AbpValidationException>(() => _examAppService.AssignRoomsAsync(exam.Id, input));
			rejected.ValidationErrors.Single().ErrorMessage!.ShouldContain("1 usable seat");
			(await _examAppService.GetRoomAssignmentsAsync(exam.Id)).IsRoomAssigned.ShouldBeFalse();

			foreach (var subject in input.Subjects) subject.Divisions[0].RoomIds.Add(extraRoom.Id);
			await _examAppService.AssignRoomsAsync(exam.Id, input);
			var saved = await _examAppService.GetRoomAssignmentsAsync(exam.Id);
			saved.Subjects.Select(subject => subject.Divisions.Single().Capacity).ShouldAllBe(capacity => capacity == 5);
			saved.Subjects.Select(subject => subject.Divisions.Single().RoomIds.Count).ShouldAllBe(count => count == 2);
		});
	}

	[Fact]
	public async Task Publish_rechecks_rooms_after_the_roster_grows()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using var tenant = _currentTenant.Change(TestTenantId);
			var (exam, mediumId) = await CreateScheduledExamAsync(ExamStatus.Pending);
			var divisionId = exam.ExamDivisions.Single().DivisionId;
			await AddCapacityTestStudentsAsync(exam, mediumId, divisionId, 1, 1);
			var gradingScale = await _gradingScaleRepository.InsertAsync(
				new GradingScale(Guid.NewGuid(), TestTenantId, "Capacity grading scale", "100", mediumId), autoSave: true);
			foreach (var subject in exam.ExamSubjects)
				subject.UpdateSchedule(subject.ExamDate, subject.StartTime, subject.EndTime, 100, 33, null, gradingScale.Id);
			await _examRepository.UpdateAsync(exam, autoSave: true);
			var room = await CreateCapacityTestRoomAsync(1);
			await _examAppService.AssignRoomsAsync(exam.Id, AssignCapacityTestRoom(exam, room.Id));
			await AddCapacityTestStudentsAsync(exam, mediumId, divisionId, 2, 1);

			var rejected = await Should.ThrowAsync<AbpValidationException>(() => _examAppService.ChangeStatusAsync(exam.Id, ExamStatus.Published));
			rejected.ValidationErrors.Single().ErrorMessage!.ShouldContain("1 usable seat for 2 students");
			(await _examRepository.GetAsync(exam.Id)).Status.ShouldBe(ExamStatus.Pending);
		});
	}

	[Fact]
	public async Task Shared_room_capacity_cannot_be_counted_twice_for_the_same_sitting()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using var tenant = _currentTenant.Change(TestTenantId);
			var (exam, mediumId) = await CreateScheduledExamAsync(ExamStatus.Pending);
			var first = exam.ExamDivisions.Single().DivisionId;
			var second = await _divisionManager.CreateAsync(exam.StandardId, "Capacity B", 10);
			await _divisionRepository.InsertAsync(second, autoSave: true);
			exam.AddDivision(Guid.NewGuid(), second.Id);
			await _examRepository.UpdateAsync(exam, autoSave: true);
			await AddCapacityTestStudentsAsync(exam, mediumId, first, 1, 3);
			await AddCapacityTestStudentsAsync(exam, mediumId, second.Id, 4, 3);
			var shared = await CreateCapacityTestRoomAsync(5);
			var extra = await CreateCapacityTestRoomAsync(1);
			var input = AssignCapacityTestRoom(exam, shared.Id);

			var rejected = await Should.ThrowAsync<AbpValidationException>(() => _examAppService.AssignRoomsAsync(exam.Id, input));
			rejected.ValidationErrors.Single().ErrorMessage!.ShouldContain("Shared rooms cannot seat all 6 students");

			foreach (var subject in input.Subjects)
				subject.Divisions.Single(division => division.DivisionId == second.Id).RoomIds.Add(extra.Id);
			await _examAppService.AssignRoomsAsync(exam.Id, input);
			var saved = await _examAppService.GetRoomAssignmentsAsync(exam.Id);
			saved.Subjects.ShouldAllBe(subject => subject.Divisions.Count == 2);
			saved.RoomNames.Count.ShouldBe(2);
			saved.RoomNames[shared.Id].ShouldBe(shared.RoomName);
			saved.RoomNames[extra.Id].ShouldBe(extra.RoomName);
		});
	}

	private static ExamRoomAssignmentRequestDto AssignCapacityTestRoom(Exam exam, Guid roomId) => new()
	{
		IsRoomAssigned = true,
		Subjects = exam.ExamSubjects.Select(subject => new ExamRoomSubjectDto
		{
			SubjectId = subject.SubjectId,
			Divisions = exam.ExamDivisions.Select(division => new ExamRoomDivisionDto
			{
				DivisionId = division.DivisionId,
				RoomIds = [roomId],
			}).ToList()
		}).ToList()
	};

	private async Task AddCapacityTestStudentsAsync(Exam exam, Guid mediumId, Guid divisionId, int first, int count)
	{
		var medium = await _mediumRepository.GetAsync(mediumId);
		var board = await _boardRepository.GetAsync(medium.EducationBoardId);
		var standard = await _standardRepository.GetAsync(exam.StandardId);
		foreach (var number in Enumerable.Range(first, count))
		{
			var student = CreateApprovedStudent("Capacity", number, board.AcademicYearId, board.Id, mediumId,
				standard.EducationMediumStageId, exam.StandardId, divisionId, Guid.NewGuid().ToString("N"));
			await _studentRepository.InsertAsync(student, autoSave: true);
		}
	}

	private async Task<Room> CreateCapacityTestRoomAsync(int capacity, string? disabled = null, string? reserved = null)
	{
		var building = await InsertCapacityTestEntityAsync(new Building { TenantId = TestTenantId, BuildingName = "Capacity building" });
		var floor = await InsertCapacityTestEntityAsync(new Floor { BuildingId = building.Id, FloorName = "First" });
		var type = await InsertCapacityTestEntityAsync(new RoomType { TenantId = TestTenantId, RoomTypeName = "Capacity room", ShortName = "Cap" });
		return await InsertCapacityTestEntityAsync(new Room
		{
			TenantId = TestTenantId,
			RoomName = "Capacity room",
			BuildingId = building.Id,
			FloorId = floor.Id,
			RoomTypeId = type.Id,
			Capacity = capacity,
			DisabledSeatNumbersCsv = disabled,
			ReservedSeatNumbersCsv = reserved
		});
	}

	private Task<TEntity> InsertCapacityTestEntityAsync<TEntity>(TEntity entity) where TEntity : class, IEntity<Guid>
	{
		typeof(Entity<Guid>).GetProperty(nameof(Entity<Guid>.Id))!.SetValue(entity, Guid.NewGuid());
		return GetRequiredService<IRepository<TEntity, Guid>>().InsertAsync(entity, autoSave: true);
	}
}
