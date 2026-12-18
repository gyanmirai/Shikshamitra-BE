using System;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportStop : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const string GooglePlaceIdProperty = "GooglePlaceId";

	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public string StopName { get; private set; } = string.Empty;
	public string Landmark { get; private set; } = string.Empty;
	public string? ZoneId { get; private set; }
	public string? AddressLine1 { get; private set; }
	public string? AddressLine2 { get; private set; }
	public string? PinCode { get; private set; }
	public decimal? Amount { get; private set; }
	public decimal ApproxKmFromSchool { get; private set; }
	public decimal? Latitude { get; private set; }
	public decimal? Longitude { get; private set; }
	public string? Description { get; private set; }
	public TransportRecordStatus Status { get; private set; }

	private TransportStop()
	{
	}

	public TransportStop(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		string stopName,
		string landmark,
		string? zoneId,
		decimal? amount,
		decimal approxKmFromSchool,
		string? pinCode,
		string? addressLine1,
		string? addressLine2,
		string? description) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		Status = TransportRecordStatus.Active;
		UpdateDetails(stopName, landmark, zoneId, amount, approxKmFromSchool, pinCode, addressLine1, addressLine2, description);
	}

	public void UpdateDetails(
		string stopName,
		string landmark,
		string? zoneId,
		decimal? amount,
		decimal approxKmFromSchool,
		string? pinCode,
		string? addressLine1,
		string? addressLine2,
		string? description)
	{
		StopName = stopName.Trim();
		Landmark = landmark.Trim();
		ZoneId = NormalizeNullable(zoneId);
		Amount = amount;
		ApproxKmFromSchool = approxKmFromSchool;
		PinCode = NormalizeNullable(pinCode);
		AddressLine1 = NormalizeNullable(addressLine1);
		AddressLine2 = NormalizeNullable(addressLine2);
		Description = NormalizeNullable(description);
	}

	public void ChangeStatus(TransportRecordStatus status)
	{
		Status = status;
	}

	public void SetManualLocation(decimal? latitude, decimal? longitude)
	{
		if (latitude.HasValue != longitude.HasValue || latitude is < -90 or > 90 || longitude is < -180 or > 180)
		{
			throw new BusinessException(TransportErrorCodes.StopCoordinatesInvalid);
		}

		Latitude = latitude;
		Longitude = longitude;
	}

	public string? GetGooglePlaceId() => this.GetProperty<string>(GooglePlaceIdProperty);

	public void SetGooglePlaceId(string? placeId)
	{
		if (placeId is null)
		{
			this.RemoveProperty(GooglePlaceIdProperty);
			return;
		}

		ValidateGooglePlaceId(placeId);
		this.SetProperty(GooglePlaceIdProperty, placeId);
	}

	internal static void ValidateGooglePlaceId(string placeId)
	{
		if (placeId.Length == 0 || placeId.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
			throw new BusinessException(TransportErrorCodes.StopGooglePlaceIdInvalid);
	}

	private static string? NormalizeNullable(string? value)
	{
		return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}
}
