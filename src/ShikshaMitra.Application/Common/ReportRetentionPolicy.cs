using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Common;

public enum ReportCleanupMode { Preserve, ExistingReports, IncludeTransport }

public sealed class ReportRetentionPolicy(IConfiguration configuration) : ITransientDependency
{
    public ReportCleanupMode ForSchool(Guid? school)
    {
        if (school is null || school == Guid.Empty) return ReportCleanupMode.Preserve;

        var held = configuration.GetSection("ReportRetention:HeldSchools");
        var transport = configuration.GetSection("ReportRetention:TransportCleanupSchools");
        if (!held.Exists() && !transport.Exists()) return ReportCleanupMode.ExistingReports;

        var holds = Parse(held);
        if (holds.Contains(school.Value)) return ReportCleanupMode.Preserve;
        return transport.Exists() && Parse(transport).Contains(school.Value)
            ? ReportCleanupMode.IncludeTransport
            : ReportCleanupMode.ExistingReports;
    }

    private static HashSet<Guid> Parse(IConfigurationSection setting)
    {
        if (setting.Value == "none") return [];
        var schools = new HashSet<Guid>();
        foreach (var item in (setting.Value ?? "").Split(','))
        {
            if (!Guid.TryParseExact(item.Trim(), "D", out var id) || id == Guid.Empty)
                throw new InvalidOperationException("Invalid report retention configuration. Cleanup paused.");
            schools.Add(id);
        }
        return schools;
    }
}
