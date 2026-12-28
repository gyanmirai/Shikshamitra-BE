using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Reservations;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<LibraryHold> LibraryHolds => Set<LibraryHold>();
	public DbSet<LibraryReservationEvent> LibraryReservationEvents => Set<LibraryReservationEvent>();
}
