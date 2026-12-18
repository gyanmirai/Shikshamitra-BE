using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportAcademicScope
{
	Task<Guid> ResolveYearIdAsync(Guid? academicYearId, Guid academicMediumId = default);
}
