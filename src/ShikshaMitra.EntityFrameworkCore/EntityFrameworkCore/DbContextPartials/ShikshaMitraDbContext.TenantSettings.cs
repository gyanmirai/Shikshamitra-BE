using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
    // ───────────────────────────────────────────────
    // Tenant Settings — Academic Setups
    // ───────────────────────────────────────────────
    public DbSet<AcademicYear> AcademicYears => Set<AcademicYear>();
    public DbSet<AcademicYearPermission> AcademicYearPermissions => Set<AcademicYearPermission>();
    public DbSet<EducationBoard> EducationBoards => Set<EducationBoard>();
    public DbSet<EducationBoardPermission> EducationBoardPermissions => Set<EducationBoardPermission>();
    public DbSet<EducationMediumStage> EducationBoardStages => Set<EducationMediumStage>();
    public DbSet<EducationMediumStagePermission> EducationBoardStagePermissions => Set<EducationMediumStagePermission>();
    public DbSet<EducationMedium> EducationMediums => Set<EducationMedium>();
    public DbSet<EducationMediumPermission> EducationMediumPermissions => Set<EducationMediumPermission>();
    public DbSet<Standard> Standards => Set<Standard>();
    public DbSet<StandardPermission> StandardPermissions => Set<StandardPermission>();
    public DbSet<Division> Divisions => Set<Division>();
    public DbSet<DivisionPermission> DivisionPermissions => Set<DivisionPermission>();

    // ───────────────────────────────────────────────
    // Tenant Settings — General
    // ───────────────────────────────────────────────
    public DbSet<ShiftManagement> ShiftManagements => Set<ShiftManagement>();
    public DbSet<InstituteSetupExtraProperties> InstituteSetupExtraProperties => Set<InstituteSetupExtraProperties>();
    public DbSet<ShikshaMitra.TenantSettings.InitialSetup.InstituteSetupProgress> InstituteSetupProgress => Set<ShikshaMitra.TenantSettings.InitialSetup.InstituteSetupProgress>();

    // ───────────────────────────────────────────────
    // Tenant Settings — Rooms Management
    // ───────────────────────────────────────────────
    public DbSet<Building> Buildings => Set<Building>();
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<RoomType> RoomTypes => Set<RoomType>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<RoomFeature> RoomFeatures => Set<RoomFeature>();
}
