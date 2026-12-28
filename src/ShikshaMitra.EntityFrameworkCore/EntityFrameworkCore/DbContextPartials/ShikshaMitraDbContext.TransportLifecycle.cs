using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Transport;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<TransportCancellationRequest> TransportCancellationRequests => Set<TransportCancellationRequest>();
	public DbSet<TransportRequestMessage> TransportRequestMessages => Set<TransportRequestMessage>();
}
