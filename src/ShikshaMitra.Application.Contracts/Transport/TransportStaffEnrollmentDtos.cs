using System;
using System.Collections.Generic;

namespace ShikshaMitra.Transport;

public class TransportStaffEmployeeSearchDto : TransportPagedRequestDto<TransportStaffStatus>
{
	public TransportStaffRole Role { get; set; }
	public Guid? StaffId { get; set; }
}

public class TransportStaffDocumentRequestDto
{
	public Guid AcademicMediumId { get; set; }
	public Guid AcademicYearId { get; set; }
	public Guid? StaffId { get; set; }
	public Guid? EmployeeId { get; set; }
	public TransportStaffRole? Role { get; set; }
}

public record TransportStaffDocumentChecklistDto(
	bool CanUpload,
	bool CanPreview,
	string LicenceStatus,
	IReadOnlyList<TransportStaffDocumentRequirementDto> Documents,
	DateOnly SchoolDate);

public record TransportStaffDocumentRequirementDto(
	Guid DocumentTypeId,
	string Name,
	string Status,
	bool IsRequired,
	IReadOnlyList<string> AllowedExtensions,
	long MaxFileSizeBytes,
	string? FileName,
	Guid? DocumentId);
