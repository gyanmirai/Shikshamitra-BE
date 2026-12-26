using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.Students.Records;

public sealed class StudentRecordTransitionDueItem
{
	public Guid Id { get; set; }
	public Guid TenantId { get; set; }
}

public interface IStudentRecordTransitionDueReader
{
	Task<List<StudentRecordTransitionDueItem>> GetDueAsync(DateTime today, int limit);
}
