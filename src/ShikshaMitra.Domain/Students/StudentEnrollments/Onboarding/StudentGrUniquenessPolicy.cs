using System;
using System.Threading.Tasks;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

public class StudentGrUniquenessPolicy : AggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public string BoardKey { get; private set; } = string.Empty;
	public bool IsBoardWide { get; private set; }

	protected StudentGrUniquenessPolicy() { }

	public StudentGrUniquenessPolicy(Guid id, Guid? tenantId, string boardKey, bool isBoardWide) : base(id)
	{
		TenantId = tenantId;
		BoardKey = boardKey;
		IsBoardWide = isBoardWide;
	}

	public void SetBoardWide(bool value) => IsBoardWide = value;
}

public interface IStudentGrUniquenessLock
{
	Task AcquireAsync(Guid? tenantId);
}
