using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ShikshaMitra.OpenIddict;
using ShikshaMitra.Seeders;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Data;

public class ShikshaMitraDbMigrationService(
	IDataSeeder dataSeeder,
	IEnumerable<IShikshaMitraDbSchemaMigrator> dbSchemaMigrators,
	ITenantRepository tenantRepository,
	ICurrentTenant currentTenant,
	IConfiguration configuration,
	IUnitOfWorkManager units,
	OpenIddictDataSeedContributor openIddict,
	HostTenants.HostAdministratorBootstrapper hostAdministrator)
	: ITransientDependency
{
    public ILogger<ShikshaMitraDbMigrationService> Logger { get; set; } = NullLogger<ShikshaMitraDbMigrationService>.Instance;

    public async Task MigrateAsync(bool isDevelopment = false)
    {
        var seederOptions = ShikshaMitraSeederOptions.ForMigration(configuration, isDevelopment);
        var initialMigrationAdded = AddInitialMigrationIfNotExist();

        if (initialMigrationAdded)
        {
            return;
        }

        Logger.LogInformation("Started database migrations...");

        await MigrateDatabaseSchemaAsync();
        if (seederOptions.Enabled && !seederOptions.IsDemo)
        {
            // Generic ABP seeding runs the identity and school contributors. Keep the
            // first-install path on an explicit allowlist, including on every retry.
            using (currentTenant.Change(null))
            using (var unit = units.Begin(requiresNew: true, isTransactional: true))
            {
                await hostAdministrator.EnsureAsync();
                await openIddict.BootstrapAsync();
                await unit.CompleteAsync();
            }
        }
        else if (seederOptions.Enabled)
        {
            await SeedDemoDataAsync();
        }
        else
        {
            Logger.LogInformation("Skipping database seed because ShikshaMitra:Seeders:Enabled=false.");
        }

        Logger.LogInformation($"Successfully completed host database migrations.");

        var tenants = (await tenantRepository.GetListAsync(includeDetails: true))
            .Where(tenant => tenant.Id == TenantSeederContributor.DdvsTenantId)
            .ToList();

        var migratedDatabaseSchemas = new HashSet<string>();
        foreach (var tenant in tenants)
        {
            using (currentTenant.Change(tenant.Id))
            {
                if (tenant.ConnectionStrings.Any())
                {
                    var tenantConnectionStrings = tenant.ConnectionStrings
                        .Select(x => x.Value)
                        .ToList();

                    if (!migratedDatabaseSchemas.IsSupersetOf(tenantConnectionStrings))
                    {
                        await MigrateDatabaseSchemaAsync(tenant);

                        migratedDatabaseSchemas.AddIfNotContains(tenantConnectionStrings);
                    }
                }

                if (tenant.ConnectionStrings.Any() && seederOptions.IsDemo)
                {
                    await SeedDemoDataAsync(tenant);
                }
                else if (!tenant.ConnectionStrings.Any())
                {
                    Logger.LogInformation(
                        "Skipping {TenantName} tenant database seed because shared-database tenant data was already handled during host seed.",
                        tenant.Name);
                }
                else
                {
                    Logger.LogInformation(
                        "Skipping {TenantName} tenant database seed because demo seeding is off.",
                        tenant.Name);
                }
            }

            Logger.LogInformation($"Successfully completed {tenant.Name} tenant database migrations.");
        }

        Logger.LogInformation("Successfully completed all database migrations.");
        Logger.LogInformation("You can safely end this process...");
    }

    private async Task MigrateDatabaseSchemaAsync(Tenant? tenant = null)
    {
        Logger.LogInformation(
            $"Migrating schema for {(tenant == null ? "host" : tenant.Name + " tenant")} database...");

        foreach (var migrator in dbSchemaMigrators)
        {
            await migrator.MigrateAsync();
        }
    }

    private async Task SeedDemoDataAsync(Tenant? tenant = null)
    {
        Logger.LogInformation($"Executing {(tenant == null ? "host" : tenant.Name + " tenant")} database seed...");

		var context = tenant == null ? ShikshaMitraSeederContributor.CreateSampleSchoolContext() : new DataSeedContext(tenant.Id);
		if (tenant == null)
		{
			var admin = await hostAdministrator.EnsureAsync();
			context.WithProperty("AdminUserName", admin.UserName)
				.WithProperty(IdentityDataSeedContributor.AdminEmailPropertyName, admin.Email)
				// The identity seeder requires a value even when it reuses the existing account.
				.WithProperty(IdentityDataSeedContributor.AdminPasswordPropertyName, Guid.NewGuid().ToString("N") + "Aa!9");
		}
		else
		{
			context.WithProperty(IdentityDataSeedContributor.AdminEmailPropertyName, IdentityDataSeedContributor.AdminEmailDefaultValue)
				.WithProperty(IdentityDataSeedContributor.AdminPasswordPropertyName, IdentityDataSeedContributor.AdminPasswordDefaultValue);
		}
		await dataSeeder.SeedAsync(context);
    }

    private bool AddInitialMigrationIfNotExist()
    {
        try
        {
            if (!DbMigrationsProjectExists())
            {
                return false;
            }
        }
        catch (Exception)
        {
            return false;
        }

        try
        {
            if (!MigrationsFolderExists())
            {
                AddInitialMigration();
                return true;
            }
            else
            {
                return false;
            }
        }
        catch (Exception e)
        {
            Logger.LogWarning("Couldn't determinate if any migrations exist : " + e.Message);
            return false;
        }
    }

    private bool DbMigrationsProjectExists()
    {
        var dbMigrationsProjectFolder = GetEntityFrameworkCoreProjectFolderPath();

        return dbMigrationsProjectFolder != null;
    }

    private bool MigrationsFolderExists()
    {
        var dbMigrationsProjectFolder = GetEntityFrameworkCoreProjectFolderPath();
        return dbMigrationsProjectFolder != null && Directory.Exists(Path.Combine(dbMigrationsProjectFolder, "Migrations"));
    }

    private void AddInitialMigration()
    {
        Logger.LogInformation("Creating initial migration...");

        string argumentPrefix;
        string fileName;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) || RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            argumentPrefix = "-c";
            fileName = "/bin/bash";
        }
        else
        {
            argumentPrefix = "/C";
            fileName = "cmd.exe";
        }

        var procStartInfo = new ProcessStartInfo(fileName,
            $"{argumentPrefix} \"abp create-migration-and-run-migrator \"{GetEntityFrameworkCoreProjectFolderPath()}\"\""
        );

        try
        {
            Process.Start(procStartInfo);
        }
        catch (Exception)
        {
            throw new Exception("Couldn't run ABP CLI...");
        }
    }

    private string? GetEntityFrameworkCoreProjectFolderPath()
    {
        var slnDirectoryPath = GetSolutionDirectoryPath();

        if (slnDirectoryPath == null)
        {
            throw new Exception("Solution folder not found!");
        }

        var srcDirectoryPath = Path.Combine(slnDirectoryPath, "src");

        return Directory.GetDirectories(srcDirectoryPath)
            .FirstOrDefault(d => d.EndsWith(".EntityFrameworkCore"));
    }

    private string? GetSolutionDirectoryPath()
    {
        var currentDirectory = new DirectoryInfo(Directory.GetCurrentDirectory());

        while (currentDirectory != null && Directory.GetParent(currentDirectory.FullName) != null)
        {
            currentDirectory = Directory.GetParent(currentDirectory.FullName);

            if (currentDirectory != null && Directory.GetFiles(currentDirectory.FullName).FirstOrDefault(f => f.EndsWith(".sln")) != null)
            {
                return currentDirectory.FullName;
            }
        }

        return null;
    }
}
