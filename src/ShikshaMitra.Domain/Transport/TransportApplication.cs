using System;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportApplication : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string GooglePlaceIdProperty = "RequestedGooglePlaceId";

	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public TransportApplicationType ApplicationType { get; private set; }
	public TransportApplicationStatus Status { get; private set; }
	public TransportMemberType MemberType { get; private set; }
	public Guid? MemberId { get; private set; }
	public Guid? StudentId { get; private set; }
	public Guid? EmployeeId { get; private set; }
	public Guid? RequestedStopId { get; private set; }
	public Guid? PreferredRouteId { get; private set; }
	public Guid? RequestedPickupStopId { get; private set; }
	public Guid? RequestedDropStopId { get; private set; }
	public DateOnly? RequestedStartDate { get; private set; }
	public decimal? RequestedLatitude { get; private set; }
	public decimal? RequestedLongitude { get; private set; }
	public DateOnly? EffectiveStartDate { get; private set; }
	public Guid? ApprovedAssignmentId { get; private set; }
	public Guid? AssignedRouteId { get; private set; }
	public Guid? AssignedStopId { get; private set; }
	public Guid? AssignedPickupStopId { get; private set; }
	public Guid? AssignedDropStopId { get; private set; }
	public string? PickupType { get; private set; }
	public string? Landmark { get; private set; }
	public string? AreaLocality { get; private set; }
	public string? AddressLine1 { get; private set; }
	public string? Description { get; private set; }
	public decimal? EstimatedFeeAmount { get; private set; }
	public string ApplicantName { get; private set; } = string.Empty;
	public string? ApplicantCode { get; private set; }
	public string? ApplicantRole { get; private set; }
	public string? ApplicantClassName { get; private set; }
	public string? ApplicantDivisionName { get; private set; }
	public string? ApplicantPhoneNo { get; private set; }
	public string? ApplicantPhotoUrl { get; private set; }
	public string? StatusRemarks { get; private set; }
	public DateTime? ReviewedAt { get; private set; }
	public Guid? ReviewedById { get; private set; }

	private TransportApplication()
	{
	}

	public TransportApplication(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		TransportApplicationType applicationType,
		TransportMemberType memberType,
		Guid? memberId,
		Guid? studentId,
		Guid? employeeId,
		Guid? requestedStopId,
		string? pickupType,
		string? landmark,
		string? areaLocality,
		string? addressLine1,
		string? description,
		string applicantName,
		string? applicantCode,
		string? applicantRole,
		string? applicantClassName,
		string? applicantDivisionName,
		string? applicantPhoneNo,
		string? applicantPhotoUrl) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		ApplicationType = applicationType;
		MemberType = memberType;
		MemberId = memberId;
		StudentId = studentId;
		EmployeeId = employeeId;
		Status = TransportApplicationStatus.Pending;
		ValidateSource();
		UpdateRequest(requestedStopId, pickupType, landmark, areaLocality, addressLine1, description);
		UpdateApplicantSnapshot(
			applicantName,
			applicantCode,
			applicantRole,
			applicantClassName,
			applicantDivisionName,
			applicantPhoneNo,
			applicantPhotoUrl);
	}

	public Guid SourceId => MemberType == TransportMemberType.Student
		? StudentId!.Value
		: EmployeeId!.Value;

	public void UpdateRequest(
		Guid? requestedStopId,
		string? pickupType,
		string? landmark,
		string? areaLocality,
		string? addressLine1,
		string? description)
	{
		RequestedStopId = requestedStopId;
		PickupType = NormalizeNullable(pickupType);
		Landmark = NormalizeNullable(landmark);
		AreaLocality = NormalizeNullable(areaLocality);
		AddressLine1 = NormalizeNullable(addressLine1);
		Description = NormalizeNullable(description);
	}

	public string? GetRequestedGooglePlaceId() => this.GetProperty<string>(GooglePlaceIdProperty);

	public Guid? GetTransferSourceAssignmentId() =>
		Guid.TryParse(this.GetProperty<string>("TransferSourceAssignmentId"), out var id) ? id : null;

	public string? GetParentConfirmationMethod() => this.GetProperty<string>("ParentConfirmationMethod");

	public string? GetTransferConfirmedFeePeriod() => this.GetProperty<string>("TransferConfirmedFeePeriod");

	public void RecordTransferConfirmation(Guid sourceAssignmentId, string? method, string? feePeriod)
	{
		this.SetProperty("TransferSourceAssignmentId", sourceAssignmentId.ToString());
		this.SetProperty("ParentConfirmationMethod", method);
		this.SetProperty("TransferConfirmedFeePeriod", feePeriod);
	}

	public void SetRequestPreferences(Guid? routeId, Guid? pickupStopId, Guid? dropStopId, DateOnly? startDate,
		decimal? latitude, decimal? longitude, string? googlePlaceId, decimal? feeAmount)
	{
		PreferredRouteId = routeId;
		RequestedPickupStopId = pickupStopId;
		RequestedDropStopId = dropStopId;
		RequestedStartDate = startDate;
		if (googlePlaceId != null)
		{
			TransportStop.ValidateGooglePlaceId(googlePlaceId);
			this.SetProperty(GooglePlaceIdProperty, googlePlaceId);
			// Keep Google coordinates transient. Only the place identifier is retained.
			RequestedLatitude = null;
			RequestedLongitude = null;
		}
		else
		{
			this.RemoveProperty(GooglePlaceIdProperty);
			RequestedLatitude = latitude;
			RequestedLongitude = longitude;
		}
		if (pickupStopId.HasValue || dropStopId.HasValue)
			RequestedStopId = pickupStopId ?? dropStopId;
		EstimatedFeeAmount = feeAmount;
	}

	public void UpdateApplicantSnapshot(
		string applicantName,
		string? applicantCode,
		string? applicantRole,
		string? applicantClassName,
		string? applicantDivisionName,
		string? applicantPhoneNo,
		string? applicantPhotoUrl)
	{
		ApplicantName = Check.NotNullOrWhiteSpace(applicantName, nameof(applicantName)).Trim();
		ApplicantCode = NormalizeNullable(applicantCode);
		ApplicantRole = NormalizeNullable(applicantRole);
		ApplicantClassName = NormalizeNullable(applicantClassName);
		ApplicantDivisionName = NormalizeNullable(applicantDivisionName);
		ApplicantPhoneNo = NormalizeNullable(applicantPhoneNo);
		ApplicantPhotoUrl = NormalizeNullable(applicantPhotoUrl);
	}

	public void AssignRouteStop(Guid routeId, Guid stopId, decimal? feeAmount)
	{
		AssignedRouteId = routeId;
		AssignedStopId = stopId;
		AssignedPickupStopId = null;
		AssignedDropStopId = null;
		EstimatedFeeAmount = feeAmount;
	}

	public void RecordFeeEstimate(decimal amount) => EstimatedFeeAmount = amount;

	public void RecordApproval(Guid routeId, Guid? pickupStopId, Guid? dropStopId, decimal? feeAmount,
		DateOnly effectiveDate, Guid assignmentId, Guid? reviewerId, string? remarks)
	{
		AssignRouteStop(routeId, pickupStopId ?? dropStopId ??
			throw new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid), feeAmount);
		AssignedPickupStopId = pickupStopId;
		AssignedDropStopId = dropStopId;
		EffectiveStartDate = effectiveDate;
		ApprovedAssignmentId = assignmentId;
		ChangeStatus(TransportApplicationStatus.Approved, reviewerId, remarks);
	}

	public void ChangeStatus(TransportApplicationStatus status, Guid? reviewerId, string? remarks)
	{
		Status = status;
		StatusRemarks = NormalizeNullable(remarks);
		if (status != TransportApplicationStatus.Pending)
		{
			ReviewedAt = DateTime.UtcNow;
			ReviewedById = reviewerId;
		}
	}

	public void LinkMember(Guid memberId)
	{
		MemberId = memberId;
	}

	private void ValidateSource()
	{
		if (MemberType == TransportMemberType.Student)
		{
			if (!StudentId.HasValue || EmployeeId.HasValue)
			{
				throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
			}

			return;
		}

		if (!EmployeeId.HasValue || StudentId.HasValue)
		{
			throw new BusinessException(TransportErrorCodes.MemberSourceInvalid);
		}
	}

	private static string? NormalizeNullable(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
