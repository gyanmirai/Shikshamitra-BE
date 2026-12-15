using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Communication.Settings;

public interface ICommunicationSettingsLock
{
    Task AcquireAsync(Guid tenantId, string catalogue);
}
