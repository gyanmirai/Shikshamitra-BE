using ShikshaMitra.HR.Employees.ReportingManager;
using System;
using System.Linq;

namespace ShikshaMitra.HR.Employees.ReportingManagerInfo;

public static class ReportingManagerContractMapper
{
	public static AssignReportingManagerDto ToAssignDto(ReportingManagerRequest request)
	{
		return new AssignReportingManagerDto
		{
			ReportingManagerId = Guid.Parse(request.ReportingManagerId!),
			ReportingManagerKind = request.ReportingManagerKind
		};
	}

	public static ReportingManagerResponse ToResponse(EmployeeReportingResponseDto dto)
	{
		return new ReportingManagerResponse
		{
			EmployeeId = dto.EmployeeId,
			ReportingManager = dto.ReportingManager != null
				? ToManagerInfo(dto.ReportingManager)
				: null
		};
	}

	public static EmployeesUnderManagerResponse ToEmployeesUnderManagerResponse(EmployeesByManagerResponseDto dto)
	{
		return new EmployeesUnderManagerResponse
		{
			Manager = ToManagerInfo(dto.Manager),
			Employees = dto.Employees.Select(ToManagerEmployeeInfo).ToList()
		};
	}

	private static ManagerInfo ToManagerInfo(EmployeeBasicDto dto)
	{
		return new ManagerInfo
		{
			Kind = dto.Kind,
			Email = dto.Email,
			Status = dto.Status,
			Id = dto.Id,
			EmployeeIdentifier = dto.EmployeeCode ?? string.Empty,
			FullName = dto.FullName ?? string.Empty,
			Designation = dto.Designation ?? string.Empty
		};
	}

	private static ManagerEmployeeInfo ToManagerEmployeeInfo(EmployeeBasicDto dto)
	{
		return new ManagerEmployeeInfo
		{
			Id = dto.Id,
			EmployeeIdentifier = dto.EmployeeCode ?? string.Empty,
			FullName = dto.FullName ?? string.Empty,
			Designation = dto.Designation ?? string.Empty
		};
	}
}
