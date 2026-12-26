using System;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Notifications;

public interface IHrNotificationTestEmailAppService : IApplicationService
{
	Task<HrTestEmailResult> SendAsync(HrTestEmailInput input, CancellationToken cancellationToken);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HrTestEmailInput([property: JsonRequired] Guid RequestId);

public sealed record HrTestEmailResult(string Status);
