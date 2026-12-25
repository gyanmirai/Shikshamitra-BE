using System;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollApprovalSettings : AggregateRoot<Guid>, IMultiTenant
{
	public const string Legacy = "Legacy";
	public const string Active = "Active";
	public const string Paused = "Paused";
	public const string SectionReview = "SectionReview";
	public const string Combined = "Combined";
	public const string CombinedPaused = "CombinedPaused";

	public Guid? TenantId { get; private set; }
	public Guid? ApproverId { get; private set; }
	public Guid? AlternateApproverId => this.GetProperty<Guid?>(nameof(AlternateApproverId));
	public bool IsPaused => Mode is Paused or CombinedPaused;
	public bool AllowSelfFinalization { get; private set; }
	public int Version { get; private set; }
	public string Mode { get; private set; } = Legacy;
	public string? SectionRoutesJson { get; private set; }

	private PayrollApprovalSettings() { }
	public PayrollApprovalSettings(Guid tenantId) : base(tenantId) => TenantId = tenantId;

	public void Configure(Guid approverId, bool allowSelfFinalization)
	{
		if (Mode is not (Legacy or Active or Paused) || AlternateApproverId.HasValue)
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");
		if (approverId == Guid.Empty) throw new BusinessException("PAYROLL_APPROVER_REQUIRED");
		ApproverId = approverId;
		AllowSelfFinalization = allowSelfFinalization;
		Version++;
	}

	public void ConfigureSections(string? routesJson)
	{
		if (Mode is Combined or CombinedPaused || AlternateApproverId.HasValue || (routesJson == null && Mode != SectionReview))
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");

		ConfigureWorkflow(routesJson == null ? Legacy : SectionReview, null, null, false, routesJson);
	}

	public void ConfigureWorkflow(string mode, Guid? approverId, Guid? alternateApproverId, bool allowSelfFinalization, string? routesJson)
	{
		if (mode is not (Legacy or Active or SectionReview or Combined) || (allowSelfFinalization && mode != Active))
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");

		if (IsPaused && mode != (Mode == Paused ? Active : Combined))
			throw new BusinessException("PAYROLL_WORKFLOW_PAUSED");

		if (mode is Active or Combined)
		{
			if (approverId == null || approverId == Guid.Empty) throw new BusinessException("PAYROLL_APPROVER_REQUIRED");
			if (alternateApproverId == Guid.Empty || alternateApproverId == approverId)
				throw new BusinessException("PAYROLL_ALTERNATE_APPROVER_INVALID");
		}
		else if (approverId.HasValue || alternateApproverId.HasValue)
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");

		var hasRoutes = !string.IsNullOrWhiteSpace(routesJson);
		if (hasRoutes != (mode is SectionReview or Combined))
			throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID");

		if (!IsPaused) Mode = mode;
		SectionRoutesJson = routesJson;
		ApproverId = approverId;
		this.SetProperty(nameof(AlternateApproverId), alternateApproverId);
		AllowSelfFinalization = allowSelfFinalization;
		Version++;
	}

	public void Transition(string action)
	{
		Mode = (Mode, action, ApproverId.HasValue) switch
		{
			(Legacy, "activate", true) or (Paused, "resume", true) => Active,
			(Active, "pause", _) => Paused,
			(Combined, "pause", _) => CombinedPaused,
			(CombinedPaused, "resume", true) => Combined,
			_ => throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID")
		};
		Version++;
	}
}
