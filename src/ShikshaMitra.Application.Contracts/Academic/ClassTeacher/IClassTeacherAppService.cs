using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.Academic.ClassTeacher;

public interface IClassTeacherAppService
{
	Task<List<ClassTeacherDto>> GetAllClassTeachersAsync(Guid educationMediumId);
}
