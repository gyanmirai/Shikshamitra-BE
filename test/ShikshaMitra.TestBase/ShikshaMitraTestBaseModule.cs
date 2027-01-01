using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Autofac;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Data;
using Volo.Abp.Modularity;

namespace ShikshaMitra;

[DependsOn(
    typeof(AbpAutofacModule),
    typeof(AbpTestBaseModule),
    typeof(AbpAuthorizationModule),
    typeof(AbpBackgroundJobsAbstractionsModule)
    )]
public class ShikshaMitraTestBaseModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        HrTestKeys.Initialize();
        Configure<AbpBackgroundJobOptions>(options =>
        {
            options.IsJobExecutionEnabled = false;
        });

        context.Services.AddAlwaysAllowAuthorization();
    }

    public override async Task OnApplicationInitializationAsync(ApplicationInitializationContext context)
    {
        using var scope = context.ServiceProvider.CreateScope();
        await SeedSampleSchoolAsync(scope.ServiceProvider);
    }

    public static Task SeedSampleSchoolAsync(System.IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        configuration["ShikshaMitra:Seeders:Profile"] ??= "FullDemo";
        // Fixed attendance and payroll scenarios span both sides of the June 2026 year boundary.
        var context = new DataSeedContext()
            .WithProperty("ShikshaMitra:SampleSchool", true)
            .WithProperty("ShikshaMitra:AdditionalAcademicYearStarts", new[] { 2025, 2026 });
        return services.GetRequiredService<IDataSeeder>().SeedAsync(context);
    }
}
