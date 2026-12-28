using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;

namespace ShikshaMitra.Students.Records;

public interface IStudentCertificateNumberReader
{
	Task<int> GetHighestSequenceAsync(StudentCertificateType certificateType, string prefix);
}
