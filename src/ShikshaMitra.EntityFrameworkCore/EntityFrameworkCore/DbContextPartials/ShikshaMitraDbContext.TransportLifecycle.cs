using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Transport;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<TransportCancellationRequest> TransportCancellationRequests { get; set; }
	public DbSet<TransportRequestMessage> TransportRequestMessages { get; set; }
}
