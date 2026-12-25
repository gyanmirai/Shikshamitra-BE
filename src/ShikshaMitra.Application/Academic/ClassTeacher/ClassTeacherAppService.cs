using ShikshaMitra.Constants.Permissions;
using Microsoft.AspNetCore.Authorization;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.ClassTeacher;

[RemoteService(false)]
public class ClassTeacherAppService(
	IRepository<ClassTeacher, Guid> assignmentRepository
) : ApplicationService, IClassTeacherAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.ClassManagement.ClassTeacherAssignment.View)]
	public async Task<List<ClassTeacherDto>> GetAllClassTeachersAsync(Guid educationMediumId)
	{
		try
		{
			var classTeachers = await assignmentRepository.GetListAsync(x =>
				x.AcademicMediumId == educationMediumId &&
				x.Status == ClassTeacherAssignmentStatus.Active
			);

			var result = new List<ClassTeacherDto>();

			foreach (var classTeacher in classTeachers)
			{
				result.Add(
					new ClassTeacherDto
					{
						Id = classTeacher.Id,
						TeacherId = classTeacher.TeacherId,
						ClassId = classTeacher.StandardId,
						DivisionId = classTeacher.DivisionId,
					}
				);
			}

			return result;
		}
		catch (Exception ex)
		{
			throw new UserFriendlyException(
				"An error occurred while retrieving class teachers.",
				ex.Message
			);
		}
	}
}
