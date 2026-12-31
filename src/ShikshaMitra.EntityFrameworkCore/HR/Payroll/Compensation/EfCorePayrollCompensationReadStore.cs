using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees.Payroll;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.Compensation;

public class EfCorePayrollCompensationReadStore(IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICurrentTenant tenant, ICancellationTokenProvider cancellation)
	: IPayrollCompensationReadStore, ITransientDependency, IUnitOfWorkEnabled
{
	public static async Task PrepareAsync(ShikshaMitraDbContext db, Guid? school, DateTime month,
		Guid[] ids, CancellationToken token)
	{
		await SchoolReadPlans.CompileAsync(History(db, school, Guid.Empty), token);
		await SchoolReadPlans.CompileAsync(Effective(db, school, ids, month), token);
		await SchoolReadPlans.CompileAsync(Lines(db, school, ids), token);
		await SchoolReadPlans.CompileAsync(Temporary(db, school, ids), token);
	}

	public async Task<List<EmployeeCompensationRevision>> HistoryAsync(Guid employeeId) =>
		await History(await contexts.GetDbContextAsync(), tenant.Id, employeeId).ToListAsync(cancellation.Token);

	private static IQueryable<EmployeeCompensationRevision> History(ShikshaMitraDbContext db, Guid? school, Guid employeeId) =>
		db.Set<EmployeeCompensationRevision>().AsNoTracking()
			.Where(x => x.TenantId == school && x.EmployeeId == employeeId)
			.OrderByDescending(x => x.EffectiveMonth)
			.ThenByDescending(x => x.RevisionNumber);

	public async Task<List<EmployeeCompensationRevision>> EffectiveAsync(Guid[] employeeIds, DateTime month) =>
		await Effective(await contexts.GetDbContextAsync(), tenant.Id, employeeIds, month).ToListAsync(cancellation.Token);

	public async Task<IReadOnlyDictionary<Guid, decimal>> GrossAsync(Guid[] employeeIds, DateTime month) =>
		await Effective(await contexts.GetDbContextAsync(), tenant.Id, employeeIds, month).Select(x => new { x.EmployeeId, x.GrossSalary })
			.ToDictionaryAsync(x => x.EmployeeId, x => x.GrossSalary, cancellation.Token);

	private static IQueryable<EmployeeCompensationRevision> Effective(ShikshaMitraDbContext db, Guid? school, Guid[] employeeIds, DateTime month)
	{
		var approved = db.Set<EmployeeCompensationRevision>().AsNoTracking()
			.Where(x => x.TenantId == school && x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= month);
		return approved.Where(x => Enumerable.Contains(employeeIds, x.EmployeeId) &&
			x.Id == approved.Where(other => other.EmployeeId == x.EmployeeId)
				.OrderByDescending(other => other.EffectiveMonth)
				.ThenByDescending(other => other.RevisionNumber)
				.Select(other => other.Id)
				.First());
	}

	public async Task<List<EmployeeCompensationRevisionLine>> LinesAsync(Guid[] revisionIds) =>
		await Lines(await contexts.GetDbContextAsync(), tenant.Id, revisionIds).ToListAsync(cancellation.Token);

	private static IQueryable<EmployeeCompensationRevisionLine> Lines(ShikshaMitraDbContext db, Guid? school, Guid[] revisionIds) =>
		db.Set<EmployeeCompensationRevisionLine>().AsNoTracking()
			.Where(x => x.TenantId == school && Enumerable.Contains(revisionIds, x.RevisionId));

	public async Task<List<EmployeePayrollComponent>> TemporaryAsync(Guid[] employeeIds) =>
		await Temporary(await contexts.GetDbContextAsync(), tenant.Id, employeeIds).ToListAsync(cancellation.Token);

	private static IQueryable<EmployeePayrollComponent> Temporary(ShikshaMitraDbContext db, Guid? school, Guid[] employeeIds) =>
		db.Set<EmployeePayrollComponent>().AsNoTracking()
			.Where(x => x.IsTemp && x.Employee.TenantId == school && Enumerable.Contains(employeeIds, x.EmployeeId));
}
