using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore;

[DisableConventionalRegistration]
internal sealed class AuthenticationReader<TEntity>(IDbContextProvider<AuthenticationDbContext> contexts)
	: EfCoreRepository<AuthenticationDbContext, TEntity, Guid>(contexts), IAuthenticationReader<TEntity>
	where TEntity : class, IEntity<Guid>
{
	public override async Task<IQueryable<TEntity>> GetQueryableAsync() => (await base.GetQueryableAsync()).AsNoTracking();
}

[DisableConventionalRegistration]
internal sealed class EmployeeDirectoryReader<TEntity>(IDbContextProvider<EmployeeDirectoryDbContext> contexts)
	: EfCoreRepository<EmployeeDirectoryDbContext, TEntity, Guid>(contexts), IEmployeeDirectoryReader<TEntity>
	where TEntity : class, IEntity<Guid>
{
	public override async Task<IQueryable<TEntity>> GetQueryableAsync() => (await base.GetQueryableAsync()).AsNoTracking();
}