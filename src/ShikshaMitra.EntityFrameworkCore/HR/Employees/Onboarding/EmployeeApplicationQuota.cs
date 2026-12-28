using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ShikshaMitra.HR.Employees.Onboarding;

// Public invitations are resolved across schools. A tenant header must not select a new budget.
internal sealed class EmployeeApplicationQuota
{
	public string AddressKey { get; set; } = null!;
	public long ExpiresAt { get; set; }
	public int Attempts { get; set; }
}

internal sealed class EmployeeApplicationQuotaConfiguration : IEntityTypeConfiguration<EmployeeApplicationQuota>
{
	public void Configure(EntityTypeBuilder<EmployeeApplicationQuota> builder)
	{
		builder.ToTable("HR_EmployeeApplicationQuotas");
		builder.HasKey(x => x.AddressKey);
		builder.Property(x => x.AddressKey).HasMaxLength(64);
		builder.HasIndex(x => x.ExpiresAt);
	}
}
