using System;

namespace ShikshaMitra.Transport;

public class TransportProviderListRequestDto : TransportAcademicMediumRequestDto
{
	public string? Search { get; set; }
	public int PageNumber { get; set; } = 1;
	public int PageSize { get; set; } = 10;

	public int NormalizedPageSize => Math.Clamp(PageSize <= 0 ? 10 : PageSize, 1, 100);
	public int SkipCount => (int)Math.Min((long)(Math.Max(PageNumber, 1) - 1) * NormalizedPageSize, int.MaxValue);
}

public record TransportProviderDto(Guid Id, string Name);
