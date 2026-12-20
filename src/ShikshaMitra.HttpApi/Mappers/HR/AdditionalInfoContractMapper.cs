using ShikshaMitra.HR.Employees.AdditionalDetails;

namespace ShikshaMitra.HR.Employees.AdditionalInfo;

public static class AdditionalInfoContractMapper
{
	public static UpdateEmployeeAdditionalDetailsDto ToUpdateDto(AdditionalInfoContract request)
	{
		return new UpdateEmployeeAdditionalDetailsDto
		{
			BplCardNo = request.BplCardNo,
			PersonWithDisability = request.PersonWithDisability,
			SecondLanguage = request.SecondLanguage,
			LibraryMember = request.IsLibraryMember,
			TransportMember = request.IsTransportMember
		};
	}

	public static AdditionalInfoContract ToResponse(EmployeeAdditionalDetailsDto dto)
	{
		return new AdditionalInfoContract
		{
			BplCardNo = dto.BplCardNo,
			PersonWithDisability = dto.PersonWithDisability,
			SecondLanguage = dto.SecondLanguage,
			IsLibraryMember = dto.LibraryMember,
			IsTransportMember = dto.TransportMember
		};
	}
}
