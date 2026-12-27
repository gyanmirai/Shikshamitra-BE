using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeDirectoryReader<TEntity> : IReadOnlyRepository<TEntity, Guid> where TEntity : class, IEntity<Guid>;