using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Transport;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<TransportStop> TransportStops => Set<TransportStop>();
	public DbSet<TransportRoute> TransportRoutes => Set<TransportRoute>();
	public DbSet<TransportRouteStop> TransportRouteStops => Set<TransportRouteStop>();
	public DbSet<TransportRouteStopPrice> TransportRouteStopPrices => Set<TransportRouteStopPrice>();
	public DbSet<TransportScheduledTrip> TransportScheduledTrips => Set<TransportScheduledTrip>();
	public DbSet<TransportAttendanceRun> TransportAttendanceRuns => Set<TransportAttendanceRun>();
	public DbSet<TransportScheduledTripStop> TransportScheduledTripStops => Set<TransportScheduledTripStop>();
	public DbSet<TransportLegacyTripLink> TransportLegacyTripLinks => Set<TransportLegacyTripLink>();
	public DbSet<TransportVehicleType> TransportVehicleTypes => Set<TransportVehicleType>();
	public DbSet<TransportSeatLayout> TransportSeatLayouts => Set<TransportSeatLayout>();
	public DbSet<TransportVehicleSeatLayout> TransportVehicleSeatLayouts => Set<TransportVehicleSeatLayout>();
	public DbSet<TransportSeatAllocation> TransportSeatAllocations => Set<TransportSeatAllocation>();
	public DbSet<TransportRequiredVehicleDocument> TransportRequiredVehicleDocuments => Set<TransportRequiredVehicleDocument>();
	public DbSet<TransportServiceType> TransportServiceTypes => Set<TransportServiceType>();
	public DbSet<TransportFuelType> TransportFuelTypes => Set<TransportFuelType>();
	public DbSet<TransportVehicle> TransportVehicles => Set<TransportVehicle>();
	public DbSet<TransportProvider> TransportProviders => Set<TransportProvider>();
	public DbSet<TransportVehicleDocument> TransportVehicleDocuments => Set<TransportVehicleDocument>();
	public DbSet<TransportVehicleCompliance> TransportVehicleCompliances => Set<TransportVehicleCompliance>();
	public DbSet<TransportVehicleMaintenanceRecord> TransportVehicleMaintenanceRecords => Set<TransportVehicleMaintenanceRecord>();
	public DbSet<TransportStaff> TransportStaff => Set<TransportStaff>();
	public DbSet<TransportRouteAssignment> TransportRouteAssignments => Set<TransportRouteAssignment>();
	public DbSet<TransportMember> TransportMembers => Set<TransportMember>();
	public DbSet<TransportApplication> TransportApplications => Set<TransportApplication>();
	public DbSet<TransportMemberRouteAssignment> TransportMemberRouteAssignments => Set<TransportMemberRouteAssignment>();
	public DbSet<TransportZoneArea> TransportZoneAreas => Set<TransportZoneArea>();
	public DbSet<TransportPricingModel> TransportPricingModels => Set<TransportPricingModel>();
	public DbSet<TransportFeeConfiguration> TransportFeeConfigurations => Set<TransportFeeConfiguration>();
	public DbSet<TransportFareSession> TransportFareSessions => Set<TransportFareSession>();
	public DbSet<TransportFareRoutePeriod> TransportFareRoutePeriods => Set<TransportFareRoutePeriod>();
	public DbSet<TransportFareRule> TransportFareRules => Set<TransportFareRule>();
	public DbSet<TransportFareStopDistance> TransportFareStopDistances => Set<TransportFareStopDistance>();
	public DbSet<TransportFeeRun> TransportFeeRuns => Set<TransportFeeRun>();
	public DbSet<TransportFeeDue> TransportFeeDues => Set<TransportFeeDue>();
}
