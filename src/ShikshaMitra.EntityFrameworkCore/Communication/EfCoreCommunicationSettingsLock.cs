using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Communication.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Communication;

public class EfCoreCommunicationSettingsLock(IDbContextProvider<ShikshaMitraDbContext> provider)
    : ICommunicationSettingsLock, ITransientDependency
{
    public async Task AcquireAsync(Guid tenantId, string catalogue)
    {
        var db = await provider.GetDbContextAsync();
        if (!db.Database.IsNpgsql()) return;

        var key = $"communication-settings:{tenantId:N}:{catalogue}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))");
    }
}
