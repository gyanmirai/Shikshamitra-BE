using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionReportExportLock
{
	Task AcquireAsync(Guid tenantId, Guid requesterId, Guid clientId);
}
