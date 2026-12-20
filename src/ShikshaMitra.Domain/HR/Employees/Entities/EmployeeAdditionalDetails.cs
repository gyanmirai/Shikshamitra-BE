using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public class EmployeeAdditionalDetails : FullAuditedEntity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }

	public Guid EmployeeId { get; private set; }

	public string? BplCardNo { get; private set; }

	public bool PersonWithDisability { get; private set; }

	public string? SecondLanguage { get; private set; }

	public bool LibraryMember { get; private set; }

	public bool TransportMember { get; private set; }

	public virtual Employee? Employee { get; private set; }

	private EmployeeAdditionalDetails()
	{
	}

	public EmployeeAdditionalDetails(
		Guid id,
		Guid? tenantId,
		Guid employeeId,
		string? bplCardNo,
		bool personWithDisability,
		string? secondLanguage,
		bool libraryMember,
		bool transportMember)
		: base(id)
	{
		TenantId = tenantId;
		EmployeeId = employeeId;
		BplCardNo = bplCardNo?.Trim();
		PersonWithDisability = personWithDisability;
		SecondLanguage = secondLanguage?.Trim();
		LibraryMember = libraryMember;
		TransportMember = transportMember;
	}

	public void Update(
		string? bplCardNo,
		bool personWithDisability,
		string? secondLanguage,
		bool libraryMember,
		bool transportMember)
	{
		BplCardNo = bplCardNo?.Trim();
		PersonWithDisability = personWithDisability;
		SecondLanguage = secondLanguage?.Trim();
		LibraryMember = libraryMember;
		TransportMember = transportMember;
	}

	public void Patch(
		string? bplCardNo,
		bool? personWithDisability,
		string? secondLanguage,
		bool? libraryMember,
		bool? transportMember,
		bool bplCardNoProvided = false)
	{
		// For nullable string fields, we need an explicit flag to know if null was intentionally passed
		if (bplCardNoProvided)
		{
			BplCardNo = bplCardNo?.Trim();
		}

		if (personWithDisability.HasValue)
		{
			PersonWithDisability = personWithDisability.Value;
		}

		if (secondLanguage != null)
		{
			SecondLanguage = secondLanguage.Trim();
		}

		if (libraryMember.HasValue)
		{
			LibraryMember = libraryMember.Value;
		}

		if (transportMember.HasValue)
		{
			TransportMember = transportMember.Value;
		}
	}
}
