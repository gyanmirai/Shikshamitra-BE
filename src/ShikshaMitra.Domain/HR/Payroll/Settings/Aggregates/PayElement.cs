using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Settings;

public class PayElement : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; }

	public string Code { get; set; } = string.Empty;

	public string Name { get; set; } = string.Empty;

	public PayElementType Type { get; }

	public bool IsEmployeeSpecific { get; set; }

	public bool IsDependent { get; set; }

	public DependentProperties? Dependent { get; set; }

	public bool IsVisibleInPaySlip { get; set; }

	protected PayElement()
	{
	}

	public PayElement(Guid id, Guid? tenantId, string code, string name, PayElementType type, bool isEmployeeSpecific,
		bool isDependent, DependentProperties? dependent, bool isVisibleInPaySlip) : base(id)
	{
		TenantId = tenantId ?? throw new ArgumentNullException(nameof(tenantId));
		Code = code ?? throw new ArgumentNullException(nameof(code));
		Name = name ?? throw new ArgumentNullException(nameof(name));
		Type = type;
		IsEmployeeSpecific = isEmployeeSpecific;
		IsDependent = isDependent;
		Dependent = dependent;
		IsVisibleInPaySlip = isVisibleInPaySlip;
	}


	public class DependentProperties
	{
		public string ElementId { get; set; } = string.Empty;

		private decimal? percentage;
		private decimal? amount;

		public decimal? Percentage
		{
			get => percentage;
			init
			{
				if (value.HasValue && Amount.HasValue)
				{
					throw new InvalidOperationException("Only one of Percentage or Amount can be set.");
				}

				percentage = value;
			}
		}

		public decimal? Amount
		{
			get => amount;
			init
			{
				if (value.HasValue && Percentage.HasValue)
				{
					throw new InvalidOperationException("Only one of Percentage or Amount can be set.");
				}

				amount = value;
			}
		}
	}
}
