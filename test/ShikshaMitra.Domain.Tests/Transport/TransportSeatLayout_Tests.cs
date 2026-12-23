using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportSeatLayout_Tests
{
	private static TransportSeatLayoutDefinition Layout() =>
		new(6, 2, 2, "RowLetter", "Right", "Left", 5, []);

	[Fact]
	public void Full_width_last_row_replaces_the_regular_row()
	{
		var definition = Layout();
		definition.Validate();
		definition.PhysicalCapacity.ShouldBe(25);
		definition.UsableCapacity.ShouldBe(25);
	}

	[Fact]
	public void Unavailable_cells_reduce_usable_capacity_and_duplicate_positions_are_invalid()
	{
		var definition = Layout() with { Overrides = [new(6, 5, "Unavailable")] };
		definition.Validate();
		definition.UsableCapacity.ShouldBe(24);
		Should.Throw<BusinessException>(() => (Layout() with { Overrides = [new(1, 1, "Staff"), new(1, 1, "Unavailable")] }).Validate());
		Should.Throw<BusinessException>(() => (Layout() with { Overrides = [new(1, 5, "Staff")] }).Validate());
		Should.Throw<BusinessException>(() => (Layout() with { Rows = 30 }).Validate());
	}

	[Fact]
	public void Template_edits_do_not_change_a_vehicle_layout_version()
	{
		var tenantId = Guid.NewGuid();
		var yearId = Guid.NewGuid();
		var typeId = Guid.NewGuid();
		var template = new TransportSeatLayout(Guid.NewGuid(), tenantId, yearId, typeId, "Mini Bus 25", Layout(), true);
		var snapshot = new TransportVehicleSeatLayout(Guid.NewGuid(), tenantId, yearId, Guid.NewGuid(), template.Id, typeId, template.Name, 1, template.GetDefinition());
		template.Update(typeId, "Mini Bus 24", Layout() with { LastRowSeats = null }, true);
		snapshot.GetDefinition().PhysicalCapacity.ShouldBe(25);
		template.GetDefinition().PhysicalCapacity.ShouldBe(24);
	}
}
