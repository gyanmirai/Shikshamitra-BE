using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeExitCorrectionAppService : IApplicationService
{
	Task<EmployeeExitImpactDto> GetImpactAsync(Guid employeeId, DateOnly lastDay);
	Task<List<EmployeeExitCorrectionDto>> GetListAsync(Guid employeeId);
	Task<EmployeeExitCorrectionDto> RequestAsync(Guid employeeId, RequestEmployeeExitCorrectionDto input);
	Task<EmployeeExitCorrectionDto> DecideAsync(Guid employeeId, Guid id, DecideEmployeeExitCorrectionDto input);
	Task RestoreSignInAsync(Guid employeeId);
}

public class RequestEmployeeExitCorrectionDto
{
	[Required]
	public EmployeeExitCorrectionType? Type { get; set; }

	/// <summary>Required to change the last working day and left empty to undo the exit.</summary>
	public DateOnly? LastDay { get; set; }

	public string? Reason { get; set; }
}

public class DecideEmployeeExitCorrectionDto
{
	[Required]
	public bool? Approve { get; set; }

	public string? Remarks { get; set; }
}

public class EmployeeExitCorrectionDto
{
	public Guid Id { get; set; }
	public EmployeeExitCorrectionType Type { get; set; }
	public EmployeeExitCorrectionStatus Status { get; set; }
	public DateOnly PreviousLastDay { get; set; }
	public DateOnly? NewLastDay { get; set; }
	public string Reason { get; set; } = string.Empty;
	public DateTime RequestedAt { get; set; }
	public bool RequestedByMe { get; set; }
	public DateTime? DecidedAt { get; set; }
	public string? DecisionRemarks { get; set; }

	/// <summary>The exit was undone and the person's login is still off.</summary>
	public bool SignInOff { get; set; }
}
