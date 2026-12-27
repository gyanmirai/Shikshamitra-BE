using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Security;

public interface IAuthenticationReader<TEntity> : IReadOnlyRepository<TEntity, Guid> where TEntity : class, IEntity<Guid>;