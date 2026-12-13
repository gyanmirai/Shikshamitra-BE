using System;
using System.Collections.Generic;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Shouldly;
using Volo.Abp.ObjectMapping;
using Xunit;

namespace ShikshaMitra;

public class ObjectMappingCompatibility_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public void Existing_payroll_rule_mapping_updates_configured_values_and_clears_optional_values()
	{
		var mapper = GetRequiredService<IObjectMapper>();
		var input = new CreateUpdateProvidentFundDto
		{
			Name = "Synthetic PF",
			Code = "SYNTHETIC_PF",
			EmployeePercentage = 12,
			EmployerPercentage = 10,
			WageCeiling = 15000,
		};
		var rule = mapper.Map<CreateUpdateProvidentFundDto, ProvidentFund>(input);
		rule.Name.ShouldBe(input.Name);
		rule.IsActive.ShouldBeTrue();
		rule.WageCeiling.ShouldBe(input.WageCeiling);

		input.EmployerPercentage = 11;
		input.WageCeiling = null;
		mapper.Map(input, rule).ShouldBeSameAs(rule);

		var item = mapper.Map<List<ProvidentFund>, List<ProvidentFundDto>>([rule]).ShouldHaveSingleItem();
		item.EmployeePercentage.ShouldBe(12);
		item.EmployerPercentage.ShouldBe(11);
		item.WageCeiling.ShouldBeNull();
	}

	[Fact]
	public void Student_mapping_handles_unloaded_lookups_and_an_empty_note_history()
	{
		var mapper = GetRequiredService<IObjectMapper>();
		var student = new Student(Guid.NewGuid(), Guid.NewGuid(), "Synthetic", null, "Student",
			Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

		var item = mapper.Map<Student, StudentDto>(student);

		item.StudentId.ShouldBe(student.Id);
		item.StandardId.ShouldBe(Guid.Empty);
		item.Standard.ShouldBeNull();
		item.NextReminderDate.ShouldBeNull();
		item.Age.ShouldBeNull();
	}

	[Fact]
	public void Room_preserves_the_difference_between_missing_and_empty_column_rows()
	{
		var mapper = GetRequiredService<IObjectMapper>();
		var room = mapper.Map<CreateUpdateRoomDto, Room>(new() { ColumnRows = null, Features = null });
		var item = mapper.Map<Room, RoomDto>(room);

		room.ColumnRows.ShouldBeNull();
		item.ColumnRows.ShouldBeNull();
		item.Features.ShouldNotBeNull();
		item.Features.ShouldBeEmpty();

		mapper.Map(new CreateUpdateRoomDto { ColumnRows = [] }, room).ShouldBeSameAs(room);
		room.ColumnRows.ShouldNotBeNull();
		room.ColumnRows.ShouldBeEmpty();
		var emptyLayout = mapper.Map<Room, RoomDto>(room);
		emptyLayout.ColumnRows.ShouldNotBeNull();
		emptyLayout.ColumnRows.ShouldBeEmpty();
	}

	[Fact]
	public void Floor_mapping_retains_the_inherited_identifier()
	{
		var mapper = GetRequiredService<IObjectMapper>();
		var input = new UpdateFloorDto { Id = Guid.NewGuid(), FloorName = "Synthetic floor", FloorNo = 2 };

		var floor = mapper.Map<UpdateFloorDto, Floor>(input);

		floor.Id.ShouldBe(input.Id);
		floor.FloorName.ShouldBe(input.FloorName);
		floor.FloorNo.ShouldBe(input.FloorNo);
	}
}
