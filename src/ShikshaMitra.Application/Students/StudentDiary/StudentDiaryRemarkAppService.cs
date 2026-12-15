using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.StudentDiary;

[Authorize]
[RemoteService(false)]
public class StudentDiaryRemarkAppService(
	IRepository<StudentDiaryRemark, Guid> remarks,
	IStudentRepository students,
	IRepository<Employee, Guid> employees,
	IRepository<ClassTeacher, Guid> classTeachers,
	IRepository<TeacherSubjectAllocation, Guid> subjectAllocations,
	IRepository<Standard, Guid> standards,
	IRepository<Division, Guid> divisions,
	IRepository<Subject, Guid> subjectsCatalog,
	IIdentityUserRepository users,
	StudentScopeAccessService studentScope,
	AttendanceWorkspaceAccessService staffAccess,
	StudentPortalAccessService portalAccess) : ApplicationService, IStudentDiaryRemarkAppService
{
	public async Task<StudentDiaryStudentListDto> GetStaffStudentsAsync(GetStudentDiaryRemarksInput input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.View);
		var query = await GetStaffStudentQueryAsync();
		if (!string.IsNullOrWhiteSpace(input.Filter))
		{
			var filter = input.Filter.Trim();
			query = query.Where(x => (x.FirstName ?? "").Contains(filter) || (x.MiddleName ?? "").Contains(filter) ||
				(x.LastName ?? "").Contains(filter));
		}
		var requestedStandardIds = input.StandardIds ?? Array.Empty<Guid>();
		if (requestedStandardIds.Length > 0)
			query = query.Where(x => x.StandardId.HasValue && Enumerable.Contains(requestedStandardIds, x.StandardId.Value));
		if (input.DivisionId.HasValue)
			query = query.Where(x => x.DivisionId == input.DivisionId.Value);
		var total = await AsyncExecuter.CountAsync(query);
		var page = Math.Max(0, input.SkipCount);
		var size = Math.Clamp(input.MaxResultCount, 1, 100);
		var studentRows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.FirstName).ThenBy(x => x.LastName)
			.Skip(page).Take(size).Select(x => new
			{
				x.Id,
				x.FirstName,
				x.MiddleName,
				x.LastName,
				x.GrNumber,
				x.StandardId,
				x.DivisionId
			}));
		var rows = studentRows.Select(x => new StudentDiaryStudentOptionDto
		{
			Id = x.Id,
			Name = string.Join(" ", new[] { x.FirstName, x.MiddleName, x.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))),
			AdmissionNumber = x.GrNumber,
			StandardId = x.StandardId,
			DivisionId = x.DivisionId
		}).ToList();
		var standardIds = rows.Where(x => x.StandardId.HasValue).Select(x => x.StandardId!.Value).Distinct().ToArray();
		var divisionIds = rows.Where(x => x.DivisionId.HasValue).Select(x => x.DivisionId!.Value).Distinct().ToArray();
		var standardNames = standardIds.Length == 0 ? new Dictionary<Guid, string>() :
			(await standards.GetListAsync(x => Enumerable.Contains(standardIds, x.Id))).ToDictionary(x => x.Id, x => x.Name);
		var divisionNames = divisionIds.Length == 0 ? new Dictionary<Guid, string>() :
			(await divisions.GetListAsync(x => Enumerable.Contains(divisionIds, x.Id))).ToDictionary(x => x.Id, x => x.Name);
		foreach (var row in rows)
		{
			if (row.StandardId.HasValue && standardNames.TryGetValue(row.StandardId.Value, out var standardName))
				row.StandardName = standardName;
			if (row.DivisionId.HasValue && divisionNames.TryGetValue(row.DivisionId.Value, out var divisionName))
				row.DivisionName = divisionName;
		}
		return new StudentDiaryStudentListDto { TotalCount = total, Items = rows };
	}

	public async Task<PagedResultDto<StudentDiaryRemarkDto>> GetStaffRemarksAsync(GetStudentDiaryRemarksInput input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.View);
		var allowedStudents = await GetStaffStudentQueryAsync();
		var query = (await remarks.GetQueryableAsync()).Where(x => allowedStudents.Any(s => s.Id == x.StudentId));
		if (!await IsSchoolWideStaffAsync())
		{
			var employeeIds = (await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == CurrentUser.Id &&
				x.EmployeeStatusType == EmployeeStatusType.Active)).Select(x => x.Id).ToArray();
			var classAssignments = await classTeachers.GetQueryableAsync();
			var subjectAssignments = await subjectAllocations.GetQueryableAsync();
			query = query.Where(remark =>
				classAssignments.Any(a => Enumerable.Contains(employeeIds, a.TeacherId) && a.Status == ClassTeacherAssignmentStatus.Active &&
					a.StandardId == remark.StandardId && a.DivisionId == remark.DivisionId &&
					(!a.AcademicYearId.HasValue || a.AcademicYearId == remark.AcademicYearId)) ||
				(remark.SubjectId.HasValue && subjectAssignments.Any(a => a.StandardId == remark.StandardId &&
					a.DivisionId == remark.DivisionId && a.SubjectId == remark.SubjectId &&
					a.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId)))));
		}
		if (input.StudentId.HasValue) query = query.Where(x => x.StudentId == input.StudentId.Value);
		if (!string.IsNullOrWhiteSpace(input.Filter))
		{
			var filter = input.Filter.Trim();
			query = query.Where(x => x.Text.Contains(filter) || (x.ParentComment != null && x.ParentComment.Contains(filter)));
		}
		var total = await AsyncExecuter.CountAsync(query);
		var page = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreationTime)
			.Skip(Math.Max(0, input.SkipCount)).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		foreach (var remark in page) await EnsureStaffCanReadRemarkAsync(remark);
		return new PagedResultDto<StudentDiaryRemarkDto>(total, await MapRemarksAsync(page, family: false));
	}

	public async Task<StudentDiarySubjectsDto> GetStaffSubjectsAsync(Guid studentId)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.View);
		var student = await GetStudentAsync(studentId);
		var permitted = await GetStaffStudentQueryAsync();
		if (!await AsyncExecuter.AnyAsync(permitted.Where(x => x.Id == studentId))) throw new AbpAuthorizationException();
		var canPostGeneralRemark = await IsSchoolWideStaffAsync() || await IsAssignedClassTeacherAsync(student);
		if (!student.StandardId.HasValue || !student.DivisionId.HasValue)
			return new StudentDiarySubjectsDto { CanPostGeneralRemark = canPostGeneralRemark };
		var allocations = await subjectAllocations.GetQueryableAsync();
		var subjects = allocations.Where(x => x.StandardId == student.StandardId && x.DivisionId == student.DivisionId);
		if (!await IsSchoolWideStaffAsync() && !await IsAssignedClassTeacherAsync(student))
		{
			var employeeIds = (await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == CurrentUser.Id &&
				x.EmployeeStatusType == EmployeeStatusType.Active)).Select(x => x.Id).ToArray();
			subjects = subjects.Where(x => x.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId)));
		}
		var subjectIds = await AsyncExecuter.ToListAsync(subjects.Select(x => x.SubjectId).Distinct());
		var items = await AsyncExecuter.ToListAsync((await subjectsCatalog.GetQueryableAsync())
			.Where(x => Enumerable.Contains(subjectIds, x.Id)).OrderBy(x => x.Name)
			.Select(x => new StudentDiarySubjectDto { Id = x.Id, Name = x.Name }));
		return new StudentDiarySubjectsDto { CanPostGeneralRemark = canPostGeneralRemark, Items = items };
	}

	public async Task<StudentDiaryRemarkDto> CreateAsync(Guid studentId, CreateStudentDiaryRemarkDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Add);
		var student = await GetStudentAsync(studentId);
		await EnsureStaffCanCreateAsync(student, input.SubjectId);
		if (!student.AcademicYearId.HasValue || !student.StandardId.HasValue)
			throw new BusinessException(StudentDiaryErrorCodes.StudentPlacementRequired);
		var remark = new StudentDiaryRemark(GuidGenerator.Create(), CurrentTenant.Id, student.Id,
			student.AcademicYearId.Value, student.StandardId.Value, student.DivisionId, input.SubjectId, input.Text);
		await remarks.InsertAsync(remark, autoSave: true);
		return (await MapRemarksAsync([remark], family: false))[0];
	}

	public async Task<StudentDiaryRemarkDto> EditAsync(Guid id, EditStudentDiaryRemarkDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Add);
		var remark = await remarks.GetAsync(id);
		await EnsureStaffCanReadRemarkAsync(remark);
		if (remark.CreatorId != CurrentUser.Id) throw new AbpAuthorizationException();
	await EnsureStaffCanCreateAsync(await GetStudentAsync(remark.StudentId), input.SubjectId);
		remark.Edit(input.Text, input.SubjectId);
		await remarks.UpdateAsync(remark, autoSave: true);
		return (await MapRemarksAsync([remark], family: false))[0];
	}

	public async Task<StudentDiaryRemarkDto> WithdrawAsync(Guid id, WithdrawStudentDiaryRemarkDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Delete);
		var original = await remarks.GetAsync(id);
		await EnsureStaffCanReadRemarkAsync(original);
		if (original.CreatorId != CurrentUser.Id) throw new AbpAuthorizationException();
		var replacement = new StudentDiaryRemark(GuidGenerator.Create(), CurrentTenant.Id, original.StudentId,
			original.AcademicYearId, original.StandardId, original.DivisionId, input.SubjectId, input.ReplacementText);
		await EnsureStaffCanCreateAsync(await GetStudentAsync(original.StudentId), input.SubjectId);
		original.Withdraw(replacement.Id);
		await remarks.InsertAsync(replacement);
		await remarks.UpdateAsync(original, autoSave: true);
		return (await MapRemarksAsync([original], family: false))[0];
	}

	public async Task<PagedResultDto<StudentDiaryRemarkDto>> GetFamilyRemarksAsync(Guid studentId)
	{
		var studentLink = await ResolveFamilyStudentAsync(studentId, guardianOnly: false);
		var rows = await remarks.GetListAsync(x => x.StudentId == studentLink.StudentId);
		return new PagedResultDto<StudentDiaryRemarkDto>(rows.Count,
			await MapRemarksAsync(rows.OrderByDescending(x => x.CreationTime).ToList(), family: true));
	}

	public async Task<StudentDiaryRemarkDto> AcknowledgeAsync(Guid id)
	{
		var remark = await remarks.GetAsync(id);
		await ResolveFamilyStudentAsync(remark.StudentId, guardianOnly: true);
		remark.Acknowledge(CurrentUser.Id ?? throw new AbpAuthorizationException(), Clock.Now);
		await remarks.UpdateAsync(remark, autoSave: true);
		return (await MapRemarksAsync([remark], family: true))[0];
	}

	public async Task<StudentDiaryRemarkDto> CommentAsync(Guid id, ParentStudentDiaryCommentDto input)
	{
		var remark = await remarks.GetAsync(id);
		await ResolveFamilyStudentAsync(remark.StudentId, guardianOnly: true);
		remark.AddParentComment(CurrentUser.Id ?? throw new AbpAuthorizationException(), input.Comment, Clock.Now);
		await remarks.UpdateAsync(remark, autoSave: true);
		return (await MapRemarksAsync([remark], family: true))[0];
	}

	private async Task<Student> GetStudentAsync(Guid studentId)
	{
		var student = await students.GetAsync(studentId, includeDetails: false);
		if (student.TenantId != CurrentTenant.Id) throw new EntityNotFoundException(typeof(Student), studentId);
		return student;
	}

	private async Task<IQueryable<Student>> GetStaffStudentQueryAsync()
	{
		var query = await students.GetQueryableWithoutAutoIncludesAsync();
		if (await IsSchoolWideStaffAsync()) return query.Where(x => x.TenantId == CurrentTenant.Id);
		query = await studentScope.ApplyCurrentUserScopeAsync(query);
		var employeeIds = (await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == CurrentUser.Id &&
			x.EmployeeStatusType == EmployeeStatusType.Active)).Select(x => x.Id).ToArray();
		if (employeeIds.Length == 0) return query.Where(_ => false);
		var classAssignments = await classTeachers.GetQueryableAsync();
		var subjectAssignments = await subjectAllocations.GetQueryableAsync();
		return query.Where(student =>
			classAssignments.Any(a => Enumerable.Contains(employeeIds, a.TeacherId) && a.Status == ClassTeacherAssignmentStatus.Active &&
				a.StandardId == student.StandardId && a.DivisionId == student.DivisionId &&
				(!a.AcademicYearId.HasValue || a.AcademicYearId == student.AcademicYearId)) ||
			subjectAssignments.Any(a => a.StandardId == student.StandardId && a.DivisionId == student.DivisionId &&
				a.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId))));
	}

	private async Task EnsureStaffCanCreateAsync(Student student, Guid? subjectId)
	{
		var allowed = await GetStaffStudentQueryAsync();
		if (!await AsyncExecuter.AnyAsync(allowed.Where(x => x.Id == student.Id))) throw new AbpAuthorizationException();
		if (await IsSchoolWideStaffAsync() || await IsAssignedClassTeacherAsync(student)) return;
		if (!subjectId.HasValue) throw new AbpAuthorizationException();
		await EnsureSubjectAssignmentAsync(student, subjectId.Value);
	}

	private async Task EnsureStaffCanReadRemarkAsync(StudentDiaryRemark remark)
	{
		var student = await GetStudentAsync(remark.StudentId);
		var accessible = await GetStaffStudentQueryAsync();
		if (!await AsyncExecuter.AnyAsync(accessible.Where(x => x.Id == student.Id))) throw new AbpAuthorizationException();
		if (await IsSchoolWideStaffAsync() || await IsAssignedClassTeacherAsync(student)) return;
		if (!remark.SubjectId.HasValue) throw new AbpAuthorizationException();
		await EnsureSubjectAssignmentAsync(student, remark.SubjectId.Value);
	}

	private async Task<bool> IsAssignedClassTeacherAsync(Student student)
	{
		if (!student.AcademicYearId.HasValue || !student.StandardId.HasValue || !student.DivisionId.HasValue) return false;
		var employeeIds = (await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == CurrentUser.Id &&
			x.EmployeeStatusType == EmployeeStatusType.Active)).Select(x => x.Id).ToArray();
		if (employeeIds.Length == 0) return false;
		var assignments = await classTeachers.GetQueryableAsync();
		return await AsyncExecuter.AnyAsync(assignments.Where(a => Enumerable.Contains(employeeIds, a.TeacherId) &&
			a.Status == ClassTeacherAssignmentStatus.Active && a.StandardId == student.StandardId &&
			a.DivisionId == student.DivisionId && (!a.AcademicYearId.HasValue || a.AcademicYearId == student.AcademicYearId)));
	}

	private async Task<bool> IsSchoolWideStaffAsync()
	{
		if (await staffAccess.IsAdminAsync()) return true;
		if (!CurrentUser.Id.HasValue) return false;
		var roles = await users.GetRolesAsync(CurrentUser.Id.Value);
		return roles.Any(role =>
			role.Name?.Equals("Principal", StringComparison.OrdinalIgnoreCase) == true ||
			role.Name?.Equals("Vice Principal", StringComparison.OrdinalIgnoreCase) == true ||
			role.Name?.Equals("School Admin", StringComparison.OrdinalIgnoreCase) == true ||
			role.Name?.Equals("School Administrator", StringComparison.OrdinalIgnoreCase) == true);
	}

	private async Task EnsureSubjectAssignmentAsync(Student student, Guid subjectId)
	{
		var employeeIds = (await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == CurrentUser.Id &&
			x.EmployeeStatusType == EmployeeStatusType.Active)).Select(x => x.Id).ToArray();
		var allocations = await subjectAllocations.GetQueryableAsync();
		if (employeeIds.Length == 0 || !await AsyncExecuter.AnyAsync(allocations.Where(a => a.StandardId == student.StandardId &&
			a.DivisionId == student.DivisionId && a.SubjectId == subjectId && a.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId)))))
			throw new AbpAuthorizationException();
	}

	private async Task<StudentPortalAccountDto> ResolveFamilyStudentAsync(Guid studentId, bool guardianOnly)
	{
		var linked = await portalAccess.GetMyStudentsAsync();
		var account = linked.FirstOrDefault(x => x.StudentId == studentId);
		if (account == null || (guardianOnly && account.AccountType != "guardian")) throw new AbpAuthorizationException();
		return account;
	}

	private async Task<List<StudentDiaryRemarkDto>> MapRemarksAsync(IReadOnlyList<StudentDiaryRemark> entities, bool family)
	{
		var actorIds = entities.SelectMany(x => new[] { x.CreatorId, x.AcknowledgedByUserId, x.ParentCommentByUserId })
			.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
		var actorNames = new Dictionary<Guid, string>();
		if (actorIds.Length > 0)
			foreach (var user in await users.GetListByIdsAsync(actorIds))
				actorNames[user.Id] = string.Join(" ", new[] { user.Name, user.Surname }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } name ? name : user.UserName ?? string.Empty;
		var studentIds = entities.Select(x => x.StudentId).Distinct().ToArray();
		var studentRows = await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(s => Enumerable.Contains(studentIds, s.Id)).Select(s => new { s.Id, Name = string.Join(" ", new[] { s.FirstName, s.MiddleName, s.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))) }));
		var studentNames = studentRows.ToDictionary(x => x.Id, x => x.Name);
		var subjectIds = entities.Where(x => x.SubjectId.HasValue).Select(x => x.SubjectId!.Value).Distinct().ToArray();
		List<Subject> subjectRows = subjectIds.Length == 0 ? new List<Subject>() : await subjectsCatalog.GetListAsync(x => Enumerable.Contains(subjectIds, x.Id));
		var subjectNames = subjectRows.ToDictionary(x => x.Id, x => x.Name);
		return entities.Select(x => new StudentDiaryRemarkDto
		{
			Id = x.Id,
			StudentId = x.StudentId,
			StudentName = studentNames.GetValueOrDefault(x.StudentId),
			AcademicYearId = x.AcademicYearId,
			StandardId = x.StandardId,
			DivisionId = x.DivisionId,
			SubjectId = x.SubjectId,
			SubjectName = x.SubjectId.HasValue ? subjectNames.GetValueOrDefault(x.SubjectId.Value) : null,
			Text = family && x.IsWithdrawn ? string.Empty : x.Text,
			AuthorName = actorNames.GetValueOrDefault(x.CreatorId ?? Guid.Empty),
			CreationTime = x.CreationTime,
			LastModificationTime = x.LastModificationTime,
			IsWithdrawn = x.IsWithdrawn,
			ReplacementRemarkId = x.ReplacementRemarkId,
			IsAcknowledged = x.AcknowledgedAt.HasValue,
			AcknowledgedByUserId = x.AcknowledgedByUserId,
			AcknowledgedByName = actorNames.GetValueOrDefault(x.AcknowledgedByUserId ?? Guid.Empty),
			AcknowledgedAt = x.AcknowledgedAt,
			ParentComment = family && x.IsWithdrawn ? null : x.ParentComment,
			ParentCommentByUserId = family && x.IsWithdrawn ? null : x.ParentCommentByUserId,
			ParentCommentByName = family && x.IsWithdrawn ? null : actorNames.GetValueOrDefault(x.ParentCommentByUserId ?? Guid.Empty),
			ParentCommentAt = family && x.IsWithdrawn ? null : x.ParentCommentAt,
			CanEdit = !family && x.CreatorId == CurrentUser.Id && !x.IsWithdrawn && !x.HasParentAction,
			CanWithdraw = !family && x.CreatorId == CurrentUser.Id && !x.IsWithdrawn
		}).ToList();
	}
}
