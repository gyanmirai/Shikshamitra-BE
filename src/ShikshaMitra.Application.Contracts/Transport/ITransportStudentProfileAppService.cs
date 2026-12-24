using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportStudentProfileAppService
{
	Task<TransportStudentProfileDto> GetAsync(Guid studentId, Guid academicYearId);
}
