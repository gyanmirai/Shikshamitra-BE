using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Employees;
using Volo.Abp.EntityFrameworkCore.Modeling;
using Volo.Abp.Identity;

namespace ShikshaMitra.Employees;

public class EmployeeConfiguration : IEntityTypeConfiguration<Employee>
{
	public void Configure(EntityTypeBuilder<Employee> builder)
	{
		ConfigureColumns(builder);
		builder.HasOne<Employee>().WithMany().HasForeignKey(x => x.PreviousEmploymentId).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => x.PreviousEmploymentId).IsUnique();

		var bank = builder.ComplexProperty(e => e.BankDetails);
		bank.Property(x => x.BankName).HasConversion(EmployeeFieldProtection.Text("Employee.BankName"));
		bank.Property(x => x.BranchName).HasConversion(EmployeeFieldProtection.Text("Employee.BranchName"));
		bank.Property(x => x.AccountHolderName).HasConversion(EmployeeFieldProtection.Text("Employee.AccountHolderName"));
		bank.Property(x => x.AccountNumber).HasConversion(EmployeeFieldProtection.Text("Employee.AccountNumber"));
		bank.Property(x => x.IfscCode).HasConversion(EmployeeFieldProtection.Text("Employee.IfscCode"));

		builder.OwnsMany(e => e.WorkExperiences, ew => ew.ToJson());
		builder.OwnsMany(e => e.Documents, doc =>
		{
			doc.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeeDocuments", ShikshaMitraConsts.DbSchema);
			doc.WithOwner().HasForeignKey("EmployeeId");
			doc.Property<Guid>("Id").ValueGeneratedNever();
			doc.HasKey("Id");
			doc.Property(d => d.DocumentNameId);
			doc.Property(d => d.CurrentVersionId).IsConcurrencyToken();
			doc.HasIndex("EmployeeId", "DocumentNameId")
				.HasDatabaseName("IX_EmployeeDocuments_EmployeeId_DocumentNameId");
		});

		builder.OwnsOne(e => e.Country, cb =>
		{
			cb.Property(c => c.Name).HasColumnName("CountryName").HasMaxLength(128);
			cb.Property(c => c.IsoCode).HasColumnName("CountryIsoCode").HasMaxLength(3);
		});

		builder.OwnsOne(e => e.State, sb =>
		{
			sb.Property(s => s.Name).HasColumnName("StateName").HasMaxLength(128);
			sb.Property(s => s.IsoCode).HasColumnName("StateIsoCode").HasMaxLength(3);
		});

		builder.HasOne<IdentityUser>()
			.WithMany()
			.HasForeignKey(e => e.UserId)
			.OnDelete(DeleteBehavior.Restrict)
			.IsRequired(false);

		builder.HasOne(e => e.Role)
			.WithMany()
			.HasForeignKey(e => e.RoleId)
			.OnDelete(DeleteBehavior.Restrict)
			.IsRequired();

		builder.HasOne(e => e.Shift)
			.WithMany()
			.HasForeignKey(e => e.ShiftId)
			.OnDelete(DeleteBehavior.Restrict)
			.IsRequired(false);

		builder.HasOne(e => e.ReportingManagerUser)
			.WithMany()
			.HasForeignKey(e => e.ReportingManagerUserId)
			.OnDelete(DeleteBehavior.Restrict);
		builder.ToTable(table => table.HasCheckConstraint("CK_Employees_ReportingManagerIdentity",
			"\"ReportingManagerId\" IS NULL OR \"ReportingManagerUserId\" IS NULL"));
		builder.HasOne(e => e.ReportingManager)
			.WithMany()
			.HasForeignKey(e => e.ReportingManagerId)
			.OnDelete(DeleteBehavior.Restrict)
			.IsRequired(false);

		builder.HasIndex(e => e.UserId)
			.HasDatabaseName("IX_Employees_UserId");

		builder.HasIndex(e => new { e.TenantId, e.EmployeeCode })
			.IsUnique()
			.HasDatabaseName("IX_Employees_TenantId_EmployeeCode_Unique");

		builder.HasIndex(nameof(Employee.TenantId), "PanLookup")
			.IsUnique()
			.HasDatabaseName("IX_Employees_TenantId_PanLookup_Unique")
			.HasFilter("\"IsDeleted\" = false AND \"HasSubsequentEmployment\" = false");

		builder.HasIndex(nameof(Employee.TenantId), "AdharLookup")
			.IsUnique()
			.HasDatabaseName("IX_Employees_TenantId_AdharLookup_Unique")
			.HasFilter("\"IsDeleted\" = false AND \"HasSubsequentEmployment\" = false");

		builder.HasIndex(e => e.Email)
			.HasDatabaseName("IX_Employees_Email");

		builder.HasIndex(e => e.RoleId)
			.HasDatabaseName("IX_Employees_RoleId");

		builder.HasIndex(e => new { e.TenantId, e.EmployeeStatusType })
			.HasDatabaseName("IX_Employees_TenantId_Status");

		builder.HasIndex(e => new { e.TenantId, e.EmployeeStatusType, e.StatusEffectiveDate })
			.HasDatabaseName("IX_Employees_TenantId_Status_EffectiveDate");

		builder.HasIndex(e => e.ReportingManagerId)
			.HasDatabaseName("IX_Employees_ReportingManagerId");

		// Configure eager loading strategy for navigation properties
		// AutoInclude ensures these are always loaded to prevent N+1 queries
		builder.Navigation(e => e.Role).AutoInclude();
		builder.Navigation(e => e.Shift).AutoInclude();
		// Note: PayrollStructure is optional and might be large, so we don't auto-include it
		// It can be included explicitly when needed using .Include() in queries
		// Note: ReportingManager is not auto-included to avoid deep loading chains
	}

	internal static void ConfigureColumns(EntityTypeBuilder<Employee> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "Employees", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(e => e.EmployeeCode).IsRequired().HasMaxLength(50);
		builder.Property(e => e.FirstName).HasMaxLength(256);
		builder.Property(e => e.LastName).HasMaxLength(256);
		builder.Property(e => e.Email).HasMaxLength(256);
		builder.Property(e => e.MobileNo).HasMaxLength(20);
		builder.Property(e => e.PanNo).IsRequired().HasConversion(EmployeeFieldProtection.Text("Employee.PanNo"));
		builder.Property(e => e.AdharNo).IsRequired().HasConversion(EmployeeFieldProtection.Text("Employee.AdharNo"));
		builder.Property<string>("PanLookup").HasMaxLength(64).IsRequired();
		builder.Property<string>("AdharLookup").HasMaxLength(64).IsRequired();
		builder.Property(e => e.ProfilePictureBlobName).HasMaxLength(512);
	}
}
