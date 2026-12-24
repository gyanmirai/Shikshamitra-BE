using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportMemberRouteAssignment : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public Guid MemberId { get; private set; }
	public Guid RouteId { get; private set; }
	public Guid StopId { get; private set; }
	public Guid? PickupStopId { get; private set; }
	public Guid? DropStopId { get; private set; }
	public Guid? PriorAssignmentId { get; private set; }
	public Guid? ApplicationId { get; private set; }
	public DateTime EffectiveFrom { get; private set; }
	public DateTime? EffectiveTo { get; private set; }
	public decimal? FeeAmountSnapshot { get; private set; }
	public DateTime? FareEffectiveFrom { get; private set; }
	public string? Remarks { get; private set; }

	private TransportMemberRouteAssignment()
	{
	}

	public TransportMemberRouteAssignment(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		Guid memberId,
		Guid routeId,
		Guid stopId,
		Guid? applicationId,
		DateTime effectiveFrom,
		decimal? feeAmountSnapshot,
		string? remarks) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		MemberId = memberId;
		RouteId = routeId;
		StopId = stopId;
		ApplicationId = applicationId;
		EffectiveFrom = effectiveFrom;
		FeeAmountSnapshot = feeAmountSnapshot;
		Remarks = NormalizeNullable(remarks);
	}

	public void RecordServiceStops(Guid? pickupStopId, Guid? dropStopId, Guid? priorAssignmentId)
	{
		PickupStopId = pickupStopId;
		DropStopId = dropStopId;
		PriorAssignmentId = priorAssignmentId;
	}

	public bool IsCurrent => EffectiveTo == null;

	public TransportAssignmentDiscontinuation? GetDiscontinuation() => this.GetProperty<string>("TransportDiscontinuation") is { } json
		? JsonSerializer.Deserialize<TransportAssignmentDiscontinuation>(json) : null;

	public void Discontinue(TransportAssignmentDiscontinuation evidence)
	{
		if (!IsCurrent || GetDiscontinuation() != null || evidence.RequestId == Guid.Empty || evidence.ActorId == Guid.Empty ||
			evidence.LastServiceDate < DateOnly.FromDateTime(EffectiveFrom) || string.IsNullOrWhiteSpace(evidence.Reason) ||
			evidence.Reason.Length > 500 || evidence.Finance.Status is not ("Ready" or "NoFee" or "ReviewRequired"))
			throw new BusinessException(TransportErrorCodes.DiscontinuationChanged);
		EffectiveTo = evidence.LastServiceDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		this.SetProperty("TransportDiscontinuation", JsonSerializer.Serialize(evidence));
	}

	public void ResolvePendingFare(decimal amount, DateTime effectiveFrom, Guid approvalApplicationId)
	{
		if (FeeAmountSnapshot.HasValue || !IsCurrent)
		{
			throw new InvalidOperationException("Only a current assignment with a pending fare can be resolved.");
		}

		FeeAmountSnapshot = amount;
		FareEffectiveFrom = effectiveFrom;
		this.SetProperty("FareResolutionApplicationId", approvalApplicationId);
	}

	public void RecordPricingVersion(Guid pricingVersionId, string feePeriod, Guid? stopPriceVersionId, Guid? secondStopPriceVersionId = null)
	{
		this.SetProperty("PricingModelVersionId", pricingVersionId);
		this.SetProperty("PricingFeePeriod", feePeriod);
		if (stopPriceVersionId.HasValue)
			this.SetProperty("RouteStopPriceVersionId", stopPriceVersionId.Value);
		if (secondStopPriceVersionId.HasValue)
			this.SetProperty("SecondRouteStopPriceVersionId", secondStopPriceVersionId.Value);
	}

	public void Close(DateTime effectiveTo, string? remarks)
	{
		EffectiveTo = effectiveTo;
		Remarks = NormalizeNullable(remarks) ?? Remarks;
	}

	private static string? NormalizeNullable(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
