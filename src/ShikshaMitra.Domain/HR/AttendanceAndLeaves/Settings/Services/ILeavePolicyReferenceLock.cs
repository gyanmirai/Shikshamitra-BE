using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public interface ILeavePolicyReferenceLock
{
	Task AcquireAsync(Guid policyId, Guid? tenantId);
}