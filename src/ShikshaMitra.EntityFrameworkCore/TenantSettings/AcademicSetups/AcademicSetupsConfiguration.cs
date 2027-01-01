using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Configurations;

public class AcademicSetupsConfiguration
	: IEntityTypeConfiguration<EducationBoard>,
		IEntityTypeConfiguration<EducationBoardPermission>,
		IEntityTypeConfiguration<EducationMediumStage>,
		IEntityTypeConfiguration<EducationMediumStagePermission>,
		IEntityTypeConfiguration<EducationMedium>,
		IEntityTypeConfiguration<EducationMediumPermission>,
		IEntityTypeConfiguration<AcademicYear>,
		IEntityTypeConfiguration<AcademicYearPermission>,
		IEntityTypeConfiguration<Standard>,
		IEntityTypeConfiguration<StandardPermission>,
		IEntityTypeConfiguration<Division>,
		IEntityTypeConfiguration<DivisionPermission>
{
	// Configure the AcademicYear entity
	public void Configure(EntityTypeBuilder<AcademicYear> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "Years",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();

		// Make the Name property required with a max length
		builder.Property(x => x.Name).IsRequired().HasMaxLength(AcademicYearConsts.MaxNameLength);

		// Create an index on the Name, TenantId, StartDate, and EndDate properties
		builder
			.HasIndex(x => new
			{
				x.Name,
				x.TenantId,
				x.StartDate,
				x.EndDate,
			})
			.IsUnique(); // Ensuring uniqueness
	}

	internal static void ConfigureBoardColumns(EntityTypeBuilder<EducationBoard> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "EducationBoards",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();

		builder.Property(x => x.StartDate).IsRequired();
		builder.Property(x => x.EndDate).IsRequired();
	}

	public void Configure(EntityTypeBuilder<EducationBoard> builder)
	{
		ConfigureBoardColumns(builder);
		builder.Navigation(x => x.EducationMediums).AutoInclude();

		// Define many-to-one relationship:
		// Many Education can belong to one AcademicYear
		builder.HasOne(x => x.AcademicYear).WithMany().HasForeignKey(x => x.AcademicYearId);

		// add navigation property to get Academic Year details when fetching Education Board
		builder.Navigation(x => x.AcademicYear).AutoInclude();
	}

	// Configure the EducationMedium entity
	internal static void ConfigureMediumColumns(EntityTypeBuilder<EducationMedium> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "EducationMediums",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();

		// Make the Name property required with a max length
		builder
			.Property(x => x.Name)
			.IsRequired()
			.HasMaxLength(EducationMediumConsts.MaxNameLength);
	}

	public void Configure(EntityTypeBuilder<EducationMedium> builder)
	{
		ConfigureMediumColumns(builder);
		builder.Navigation(x => x.EducationMediumStages).AutoInclude();

		// add navigation property to get Education Board details when fetching EducationMedium
		builder
			.HasOne(x => x.EducationBoard)
			.WithMany(x => x.EducationMediums)
			.HasForeignKey(x => x.EducationBoardId);

		builder.Navigation(x => x.EducationBoard).AutoInclude();

	}

	// Configure the EducationBoardStage entity
	public void Configure(EntityTypeBuilder<EducationMediumStage> builder)
	{
		ConfigureStageColumns(builder);
		builder.HasOne(x => x.EducationMedium)
			.WithMany(x => x.EducationMediumStages)
			.HasForeignKey(x => x.EducationMediumId);
		builder.Navigation(x => x.Standards).AutoInclude();
		builder.Navigation(x => x.EducationMedium).AutoInclude();
	}

	internal static void ConfigureStageColumns(EntityTypeBuilder<EducationMediumStage> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "EducationMediumStages",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();

		// Make the Name property required with a max length
		builder
			.Property(x => x.Name)
			.IsRequired()
			.HasMaxLength(EducationMediumStageConsts.MaxNameLength);
		builder.Property(x => x.SortOrder).HasDefaultValue(0);
		builder.HasIndex(x => new { x.TenantId, x.EducationMediumId, x.SortOrder });
	}

	// Configure the Standard entity
	internal static void ConfigureStandardColumns(EntityTypeBuilder<Standard> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "Standards",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();

		// Make the Name property required with a max length
		builder.Property(x => x.Name).IsRequired().HasMaxLength(StandardConsts.MaxNameLength);
		builder.Property(x => x.SortOrder).HasDefaultValue(0);
		builder.HasIndex(x => new { x.TenantId, x.EducationMediumStageId, x.SortOrder });
	}

	public void Configure(EntityTypeBuilder<Standard> builder)
	{
		ConfigureStandardColumns(builder);
		// Define many-to-one relationship:
		// Many Standards can belong to one EducationBoardStage
		builder
			.HasOne(x => x.EducationMediumStage)
			.WithMany(x => x.Standards)
			.HasForeignKey(x => x.EducationMediumStageId);

		builder.Navigation(x => x.EducationMediumStage).AutoInclude();

		builder.Navigation(x => x.Divisions).AutoInclude();

		builder.HasOne(x => x.Shift).WithMany().HasForeignKey(x => x.ShiftId);

		builder.Navigation(x => x.Shift).AutoInclude();
	}

	// Configure the Division entity
	public void Configure(EntityTypeBuilder<Division> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "Divisions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();

		// Make the Name property required with a max length
		builder.Property(x => x.Name).IsRequired().HasMaxLength(DivisionConsts.MaxNameLength);
		builder.Property(x => x.SortOrder).HasDefaultValue(0);
		builder.HasIndex(x => new { x.TenantId, x.StandardId, x.SortOrder });

		// Make the Strength property required with a range
		builder.Property(x => x.Strength).IsRequired();
		builder.HasOne<ShikshaMitra.TenantSettings.RoomsManagement.Rooms.Room>().WithMany()
			.HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.RoomId });

		// Define many-to-one relationship:
		// Many Divisions can belong to one Standard
		builder
			.HasOne(x => x.Standard)
			.WithMany(x => x.Divisions)
			.HasForeignKey(x => x.StandardId);
	}

	public void Configure(EntityTypeBuilder<EducationBoardPermission> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "EducationBoardPermissions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();
	}

	public void Configure(EntityTypeBuilder<EducationMediumStagePermission> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "EducationMediumStagePermissions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();
	}

	public void Configure(EntityTypeBuilder<EducationMediumPermission> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "EducationMediumPermissions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();
	}

	public void Configure(EntityTypeBuilder<AcademicYearPermission> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "YearPermissions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();
	}

	public void Configure(EntityTypeBuilder<StandardPermission> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "StandardPermissions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();
	}

	public void Configure(EntityTypeBuilder<DivisionPermission> builder)
	{
		builder.ToTable(
			ShikshaMitraConsts.AcademicDbTablePrefix + "DivisionPermissions",
			ShikshaMitraConsts.DbSchema
		);
		builder.ConfigureByConvention();
	}
}
