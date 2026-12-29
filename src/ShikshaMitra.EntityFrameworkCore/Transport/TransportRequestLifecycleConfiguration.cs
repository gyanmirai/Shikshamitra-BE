using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportCancellationRequestConfiguration : IEntityTypeConfiguration<TransportCancellationRequest>
{
	public void Configure(EntityTypeBuilder<TransportCancellationRequest> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportCancellationRequests", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.StudentName).IsRequired().HasMaxLength(150);
		builder.Property(row => row.Reason).IsRequired().HasMaxLength(500);
		builder.Property(row => row.Remarks).HasMaxLength(500);
		builder.Property(row => row.FinanceStatus).IsRequired().HasMaxLength(40);
		builder.Property(row => row.FinanceOutstanding).HasPrecision(18, 2);
		builder.Property(row => row.FinanceCancelledAmount).HasPrecision(18, 2);
		builder.Property(row => row.FinancePrepaidCredit).HasPrecision(18, 2);
		builder.Ignore(row => row.IsOpen);
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId, row.Status }).HasDatabaseName("IX_TransportCancellation_YearStatus");
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId, row.StudentId }).HasDatabaseName("IX_TransportCancellation_YearStudent");
		builder.HasIndex(row => new { row.TenantId, row.MemberId }).IsUnique()
			.HasFilter("\"IsDeleted\" = FALSE AND \"Status\" IN (0, 3)").HasDatabaseName("IX_TransportCancellation_OpenMember");
	}
}

public class TransportRequestMessageConfiguration : IEntityTypeConfiguration<TransportRequestMessage>
{
	public void Configure(EntityTypeBuilder<TransportRequestMessage> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportRequestMessages", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.SenderName).IsRequired().HasMaxLength(256);
		builder.Property(row => row.SenderRole).IsRequired().HasMaxLength(20);
		builder.Property(row => row.Text).IsRequired().HasMaxLength(2000);
		builder.HasIndex(row => new { row.TenantId, row.RequestId, row.CreationTime }).HasDatabaseName("IX_TransportRequestMessage_Thread");
		builder.HasIndex(row => new { row.TenantId, row.RequestId, row.SenderId, row.ClientMessageId }).IsUnique()
			.HasDatabaseName("IX_TransportRequestMessage_ClientKey");
	}
}
