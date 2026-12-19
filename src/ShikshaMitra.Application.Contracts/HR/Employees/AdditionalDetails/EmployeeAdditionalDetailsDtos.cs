using System;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.Employees.AdditionalDetails;

public class EmployeeAdditionalDetailsDto : EntityDto<Guid>
{
	public Guid EmployeeId { get; set; }
	public string? BplCardNo { get; set; }
	public bool PersonWithDisability { get; set; }
	public string? SecondLanguage { get; set; }
	public bool LibraryMember { get; set; }
	public bool TransportMember { get; set; }
	public DateTime CreatedAt { get; set; }
	public DateTime LastModifiedAt { get; set; }
}

public class EmployeeAdditionalDetailsPatchDto
{
	public string? BplCardNo { get; set; }
	public bool BplCardNoProvided { get; set; }
	public bool? PersonWithDisability { get; set; }
	public string? SecondLanguage { get; set; }
	public bool? LibraryMember { get; set; }
	public bool? TransportMember { get; set; }
}

public class EmployeeAdditionalDetailsUpsertDto
{
	public string? BplCardNo { get; set; }
	public bool PersonWithDisability { get; set; }
	public string? SecondLanguage { get; set; }
	public bool LibraryMember { get; set; }
	public bool TransportMember { get; set; }
}
