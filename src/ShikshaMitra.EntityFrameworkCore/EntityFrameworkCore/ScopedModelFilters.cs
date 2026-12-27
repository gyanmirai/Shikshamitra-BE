using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Volo.Abp;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore;

internal static class ScopedModelFilters
{
	internal static void Verify(ModelBuilder builder)
	{
		foreach (var entity in builder.Model.GetEntityTypes())
		{
			if (entity.IsOwned() || entity.BaseType != null) continue;
			if ((typeof(IMultiTenant).IsAssignableFrom(entity.ClrType) || typeof(ISoftDelete).IsAssignableFrom(entity.ClrType)) &&
				!entity.GetDeclaredQueryFilters().Any())
				throw new InvalidOperationException($"Missing query filter for {entity.Name}.");
		}
	}
}