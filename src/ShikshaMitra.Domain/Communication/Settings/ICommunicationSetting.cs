using System;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication.Settings;

public interface ICommunicationSetting : IEntity<Guid>, IMultiTenant, IHasExtraProperties
{
    string NormalizedName { get; set; }
    string? Description { get; }
    bool IsActive { get; set; }
    bool IsDefault { get; set; }
    bool HasBeenUsed { get; set; }
}
