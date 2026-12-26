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
using ShikshaMitra.TenantSettings.AcademicYears;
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
	IRepository<AcademicYear, Guid> academicYears,
	IRepository<Subject, Guid> subjectsCatalog,
	IRepository<StudentDiaryRemarkCategory, Guid> categories,
	IRepository<StudentDiaryRemarkEvent, Guid> remarkEvents,
	IRepository<StudentPortalAccountLink, Guid> portalLinks,
	IIdentityUserRepository users,
	StudentScopeAccessService studentScope,
	AttendanceWorkspaceAccessService staffAccess,
	StudentPortalAccessService portalAccess) : ApplicationService, IStudentDiaryRemarkAppService
{
	public async Task<StudentDiaryStudentListDto> GetStaffStudentsAsync(GetStudentDiaryRemarksInput input)
	{
		await EnsureCapabilityAsync("View");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.View);
		var query = await GetStaffStudentQueryAsync();
		query = StudentDiaryStudentSearch.Apply(query, input.Filter);
		var requestedStandardIds = input.StandardIds ?? Array.Empty<Guid>();
		if (requestedStandardIds.Length > 0)
			query = query.Where(x => x.StandardId.HasValue && Enumerable.Contains(requestedStandardIds, x.StandardId.Value));
		if (input.DivisionId.HasValue)
			query = query.Where(x => x.DivisionId == input.DivisionId.Value);
		var total = await AsyncExecuter.CountAsync(query);
		var page = Math.Max(0, input.SkipCount);
		var size = Math.Clamp(input.MaxResultCount, 1, 100);
		var studentRows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.FirstName).ThenBy(x => x.LastName).ThenBy(x => x.Id)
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
		await EnsureCapabilityAsync("View");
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
				!remark.SubjectId.HasValue ||
				(remark.SubjectId.HasValue && subjectAssignments.Any(a => a.StandardId == remark.StandardId &&
					a.DivisionId == remark.DivisionId && a.SubjectId == remark.SubjectId &&
					a.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId)))));
			// Historical remark assignments and the student's current placement must both allow the row.
			query = query.Where(remark => allowedStudents.Any(student => student.Id == remark.StudentId &&
				(!remark.SubjectId.HasValue ||
				 (student.AcademicYearId.HasValue && student.StandardId.HasValue && student.DivisionId.HasValue &&
					classAssignments.Any(a => Enumerable.Contains(employeeIds, a.TeacherId) && a.Status == ClassTeacherAssignmentStatus.Active &&
						a.StandardId == student.StandardId && a.DivisionId == student.DivisionId &&
						(!a.AcademicYearId.HasValue || a.AcademicYearId == student.AcademicYearId))) ||
				 subjectAssignments.Any(a => a.StandardId == student.StandardId && a.DivisionId == student.DivisionId &&
					a.SubjectId == remark.SubjectId && a.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId))))));
		}
		if (input.StudentId.HasValue) query = query.Where(x => x.StudentId == input.StudentId.Value);
		if (!string.IsNullOrWhiteSpace(input.Filter))
		{
			var filter = input.Filter.Trim();
			query = query.Where(x => x.Text.Contains(filter) || (x.ParentComment != null && x.ParentComment.Contains(filter)));
		}
		var total = await AsyncExecuter.CountAsync(query);
		var page = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreationTime).ThenByDescending(x => x.Id)
			.Skip(Math.Max(0, input.SkipCount)).Take(Math.Clamp(input.MaxResultCount, 1, 100)));
		foreach (var remark in page) await EnsureStaffCanReadRemarkAsync(remark);
		return new PagedResultDto<StudentDiaryRemarkDto>(total, await MapRemarksAsync(page, family: false));
	}

	public async Task<StudentDiarySubjectsDto> GetStaffSubjectsAsync(Guid studentId)
	{
		await EnsureCapabilityAsync("View");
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
		await EnsureCapabilityAsync(input.SaveAsDraft ? "Draft" : "Send");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Add);
		var student = await GetStudentAsync(studentId);
		await EnsureStaffCanCreateAsync(student, input.SubjectId);
		if (!student.AcademicYearId.HasValue || !student.StandardId.HasValue)
			throw new BusinessException(StudentDiaryErrorCodes.StudentPlacementRequired);
		var structured = !string.IsNullOrWhiteSpace(input.Title) || input.IncidentDate.HasValue || input.CategoryId.HasValue;
		if (structured && (!input.IncidentDate.HasValue || !input.CategoryId.HasValue || string.IsNullOrWhiteSpace(input.Title)))
			throw new BusinessException("StudentDiary:StructuredFieldsRequired");
		// The legacy constructor represents an already-posted remark. Never let a draft
		// request fall through that path and silently become visible to the family.
		if (input.SaveAsDraft && !structured)
			throw new BusinessException("StudentDiary:StructuredFieldsRequired");
		var legacy = !structured;
		var category = input.CategoryId.HasValue ? await categories.GetAsync(input.CategoryId.Value) : null;
		if (category != null && (category.TenantId != CurrentTenant.Id || category.IsArchived)) throw new EntityNotFoundException(typeof(StudentDiaryRemarkCategory), input.CategoryId);
		if (structured) await EnsureIncidentDateAsync(student.AcademicYearId.Value, input.IncidentDate!.Value);
		var remark = legacy
			? new StudentDiaryRemark(GuidGenerator.Create(), CurrentTenant.Id, student.Id, student.AcademicYearId.Value,
				student.StandardId.Value, student.DivisionId, input.SubjectId, input.Text)
			: new StudentDiaryRemark(GuidGenerator.Create(), CurrentTenant.Id, student.Id, student.AcademicYearId.Value,
				student.StandardId.Value, student.DivisionId, input.SubjectId, input.IncidentDate, category!.Id, category!.Name,
				input.Title, input.Text, input.NextStep, !input.SaveAsDraft, null);
		await remarks.InsertAsync(remark, autoSave: true);
		await RecordEventAsync(remark, legacy ? "Legacy" : input.SaveAsDraft ? "DraftSaved" : "Sent",
			input.SaveAsDraft ? "Saved as a staff-only draft" : null);
		return (await MapRemarksAsync([remark], family: false))[0];
	}

	public async Task<StudentDiaryRemarkDto> SendAsync(Guid id, SendStudentDiaryRemarkDto input)
	{
		await EnsureCapabilityAsync("Send");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Add);
		var remark = await remarks.GetAsync(id);
		await EnsureStaffCanReadRemarkAsync(remark);
		if (remark.CreatorId != CurrentUser.Id) throw new AbpAuthorizationException();
		if (remark.IsSent) return (await MapRemarksAsync([remark], family: false))[0];
		remark.PublishToStudentFamily();
		await remarks.UpdateAsync(remark, autoSave: true);
		await RecordEventAsync(remark, "Sent", "Published to linked student and family accounts");
		return (await MapRemarksAsync([remark], family: false))[0];
	}

	public async Task<StudentDiaryGuardiansDto> GetGuardiansAsync(Guid studentId)
	{
		await EnsureCapabilityAsync("View");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.View);
		var permittedStudents = await GetStaffStudentQueryAsync();
		if (!await AsyncExecuter.AnyAsync(permittedStudents.Where(x => x.Id == studentId))) throw new AbpAuthorizationException();
		return new StudentDiaryGuardiansDto { Items = await GetEligibleGuardiansAsync(studentId) };
	}

	public async Task<StudentDiaryCapabilitiesDto> GetMyCapabilitiesAsync()
	{
		if (!CurrentUser.Id.HasValue) throw new AbpAuthorizationException();
		var userId = CurrentUser.Id.Value;
		var roleRows = await users.GetRolesAsync(userId);
		var roleNames = roleRows.Select(x => x.Name ?? string.Empty).ToArray();
		var schoolwide = roleNames.Any(IsSchoolWideRole) || await staffAccess.IsAdminAsync();
		var activeEmployee = await employees.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == userId && x.EmployeeStatusType == EmployeeStatusType.Active);
		if (!activeEmployee && !schoolwide) throw new EntityNotFoundException(typeof(Employee), userId);
		var employeeIds = (await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.UserId == userId &&
			x.EmployeeStatusType == EmployeeStatusType.Active)).Select(x => x.Id).ToArray();
		var hasDiaryAssignment = employeeIds.Length > 0 &&
			(await AsyncExecuter.AnyAsync((await classTeachers.GetQueryableAsync()).Where(x =>
				Enumerable.Contains(employeeIds, x.TeacherId) && x.Status == ClassTeacherAssignmentStatus.Active))) ||
			(employeeIds.Length > 0 && await AsyncExecuter.AnyAsync((await subjectAllocations.GetQueryableAsync()).Where(x =>
				x.Teachers.Any(t => Enumerable.Contains(employeeIds, t.TeacherId)))));
		// Assignment records are the source of truth for teaching access. The role fallback
		// supports teachers whose assignment record has not been configured yet, while every
		// student/remark operation still applies the actual class and subject scope.
		var teacher = hasDiaryAssignment || roleNames.Any(x => x.Equals("Teacher", StringComparison.OrdinalIgnoreCase) || x.Equals("Class Teacher", StringComparison.OrdinalIgnoreCase) || x.Equals("Subject Teacher", StringComparison.OrdinalIgnoreCase));
		return new StudentDiaryCapabilitiesDto
		{
			CanView = teacher || schoolwide,
			CanCreateDraft = teacher || schoolwide,
			CanSend = teacher || schoolwide,
			CanEditOwn = teacher || schoolwide,
			CanWithdraw = teacher || schoolwide,
			CanManageCategories = schoolwide
		};
	}

	private static bool IsSchoolWideRole(string roleName) => roleName.Equals("Principal", StringComparison.OrdinalIgnoreCase) || roleName.Equals("Vice Principal", StringComparison.OrdinalIgnoreCase) || roleName.Equals("School Admin", StringComparison.OrdinalIgnoreCase) || roleName.Equals("School Administrator", StringComparison.OrdinalIgnoreCase);

	private async Task EnsureCapabilityAsync(string capability)
	{
		if (!CurrentUser.Id.HasValue) throw new AbpAuthorizationException();
		var access = await GetMyCapabilitiesAsync();
		var allowed = capability switch { "View" => access.CanView, "Draft" => access.CanCreateDraft, "Send" => access.CanSend, "Edit" => access.CanEditOwn, "Withdraw" => access.CanWithdraw, "Categories" => access.CanManageCategories, _ => false };
		if (!allowed) throw new AbpAuthorizationException();
	}

	private async Task<List<StudentDiaryGuardianDto>> GetEligibleGuardiansAsync(Guid studentId)
	{
		var linkRows = await portalLinks.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == studentId && x.AccountType == "guardian");
		var result = new List<StudentDiaryGuardianDto>();
		foreach (var link in linkRows.OrderBy(x => x.CreationTime).ThenBy(x => x.Id))
		{
			var associations = await portalAccess.GetDeliveryAssociationsAsync(link.UserId);
			if (!associations.Any(x => x.StudentId == studentId && x.AccountType == "guardian")) continue;
			var user = await users.FindAsync(link.UserId);
			if (user == null) continue;
			result.Add(new StudentDiaryGuardianDto { Id = link.UserId, Name = string.Join(" ", new[] { user.Name, user.Surname }.Where(x => !string.IsNullOrWhiteSpace(x))), Relationship = link.Relationship, IsPrimary = result.Count == 0 });
		}
		return result;
	}

	public async Task<List<StudentDiaryRemarkCategoryDto>> GetCategoriesAsync(bool includeArchived = false)
	{
		await EnsureCapabilityAsync("View");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.View);
		var rows = await categories.GetListAsync(x => includeArchived || !x.IsArchived);
		return rows.OrderBy(x => x.SortOrder).ThenBy(x => x.Name).Select(x => new StudentDiaryRemarkCategoryDto { Id = x.Id, Name = x.Name, IsArchived = x.IsArchived, SortOrder = x.SortOrder }).ToList();
	}

	public async Task<StudentDiaryRemarkCategoryDto> CreateCategoryAsync(SaveStudentDiaryRemarkCategoryDto input)
	{
		await EnsureCapabilityAsync("Categories");
		var duplicate = await categories.AnyAsync(x => x.Name == input.Name.Trim());
		if (duplicate) throw new BusinessException("StudentDiary:DuplicateCategory");
		var item = new StudentDiaryRemarkCategory(GuidGenerator.Create(), CurrentTenant.Id, input.Name, input.SortOrder);
		await categories.InsertAsync(item, autoSave: true);
		return new StudentDiaryRemarkCategoryDto { Id = item.Id, Name = item.Name, IsArchived = item.IsArchived, SortOrder = item.SortOrder };
	}

	public async Task<StudentDiaryRemarkCategoryDto> UpdateCategoryAsync(Guid id, SaveStudentDiaryRemarkCategoryDto input)
	{
		await EnsureCapabilityAsync("Categories");
		var item = await categories.GetAsync(id);
		if (item.TenantId != CurrentTenant.Id || item.IsArchived) throw new EntityNotFoundException(typeof(StudentDiaryRemarkCategory), id);
		item.Rename(input.Name);
		item.SetSortOrder(input.SortOrder);
		await categories.UpdateAsync(item, autoSave: true);
		return new StudentDiaryRemarkCategoryDto { Id = item.Id, Name = item.Name, IsArchived = item.IsArchived, SortOrder = item.SortOrder };
	}

	public async Task ArchiveCategoryAsync(Guid id)
	{
		await EnsureCapabilityAsync("Categories");
		var item = await categories.GetAsync(id);
		if (item.TenantId != CurrentTenant.Id) throw new EntityNotFoundException(typeof(StudentDiaryRemarkCategory), id);
		if (await remarks.AnyAsync(x => x.CategoryId == id)) item.Archive();
		else await categories.DeleteAsync(item, autoSave: true);
		if (item.IsArchived) await categories.UpdateAsync(item, autoSave: true);
	}

	public async Task<StudentDiaryRemarkDto> EditAsync(Guid id, EditStudentDiaryRemarkDto input)
	{
		await EnsureCapabilityAsync("Edit");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Add);
		var remark = await remarks.GetAsync(id);
		await EnsureStaffCanReadRemarkAsync(remark);
		if (remark.CreatorId != CurrentUser.Id) throw new AbpAuthorizationException();
		var student = await GetStudentAsync(remark.StudentId);
		var subjectId = input.SubjectId ?? remark.SubjectId;
		await EnsureStaffCanCreateAsync(student, subjectId);
		if (input.IncidentDate.HasValue && input.CategoryId.HasValue && !string.IsNullOrWhiteSpace(input.Title))
		{
			var category = await categories.GetAsync(input.CategoryId.Value);
			if (category.TenantId != CurrentTenant.Id || category.IsArchived) throw new EntityNotFoundException(typeof(StudentDiaryRemarkCategory), input.CategoryId);
			await EnsureIncidentDateAsync(remark.AcademicYearId, input.IncidentDate.Value);
			remark.EditStructured(input.IncidentDate.Value, category.Id, category.Name, input.Title, input.Text, input.NextStep, subjectId);
		}
		else remark.Edit(input.Text, subjectId);
		await remarks.UpdateAsync(remark, autoSave: true);
		await RecordEventAsync(remark, "Edited");
		return (await MapRemarksAsync([remark], family: false))[0];
	}

	private async Task EnsureIncidentDateAsync(Guid academicYearId, DateOnly incidentDate)
	{
		var year = await academicYears.GetAsync(x => x.Id == academicYearId && x.TenantId == CurrentTenant.Id);
		var date = incidentDate.ToDateTime(TimeOnly.MinValue);
		if (date.Date < year.StartDate.Date || date.Date > year.EndDate.Date || date.Date > Clock.Now.Date)
			throw new BusinessException(StudentDiaryErrorCodes.InvalidIncidentDate);
	}

	public async Task<StudentDiaryRemarkDto> WithdrawAsync(Guid id, WithdrawStudentDiaryRemarkDto input)
	{
		await EnsureCapabilityAsync("Withdraw");
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.StudentDiary.Delete);
		var original = await remarks.GetAsync(id);
		await EnsureStaffCanReadRemarkAsync(original);
		if (original.CreatorId != CurrentUser.Id) throw new AbpAuthorizationException();
		var subjectId = input.SubjectId ?? original.SubjectId;
		StudentDiaryRemark replacement;
		if (original.CategoryId.HasValue && original.IncidentDate.HasValue)
		{
			var category = input.CategoryId.HasValue ? await categories.GetAsync(input.CategoryId.Value) : await categories.GetAsync(original.CategoryId.Value);
			if (category.TenantId != CurrentTenant.Id || category.IsArchived) throw new EntityNotFoundException(typeof(StudentDiaryRemarkCategory), category.Id);
			var incidentDate = input.IncidentDate ?? original.IncidentDate.Value;
			await EnsureIncidentDateAsync(original.AcademicYearId, incidentDate);
			var replacementTitle = string.IsNullOrWhiteSpace(input.ReplacementTitle)
				? original.Title ?? "Updated remark"
				: input.ReplacementTitle.Trim();
			replacement = new StudentDiaryRemark(GuidGenerator.Create(), CurrentTenant.Id, original.StudentId, original.AcademicYearId,
				original.StandardId, original.DivisionId, subjectId, incidentDate, category.Id, category.Name,
				replacementTitle, input.ReplacementText, input.NextStep ?? original.NextStep, true, original.RecipientUserId);
		}
		else replacement = new StudentDiaryRemark(GuidGenerator.Create(), CurrentTenant.Id, original.StudentId,
			original.AcademicYearId, original.StandardId, original.DivisionId, subjectId, input.ReplacementText);
		await EnsureStaffCanCreateAsync(await GetStudentAsync(original.StudentId), replacement.SubjectId);
		original.Withdraw(replacement.Id);
		await remarks.InsertAsync(replacement);
		await remarks.UpdateAsync(original, autoSave: true);
		await RecordEventAsync(original, "Withdrawn", $"Replacement: {replacement.Id}");
		await RecordEventAsync(replacement, "ReplacementPosted", $"Replaces: {original.Id}");
		return (await MapRemarksAsync([original], family: false))[0];
	}

	public async Task<PagedResultDto<StudentDiaryRemarkDto>> GetFamilyRemarksAsync(Guid studentId, int? skipCount = null, int? maxResultCount = null)
	{
		var studentLink = await ResolveFamilyStudentAsync(studentId, guardianOnly: false);
		var query = (await remarks.GetQueryableAsync()).Where(x => x.StudentId == studentLink.StudentId && x.IsSent);
		var total = await AsyncExecuter.CountAsync(query);
		var ordered = query.OrderByDescending(x => x.IncidentDate).ThenByDescending(x => x.CreationTime).ThenByDescending(x => x.Id);
		var rows = skipCount.HasValue || maxResultCount.HasValue
			? await AsyncExecuter.ToListAsync(ordered.Skip(Math.Max(0, skipCount ?? 0)).Take(Math.Clamp(maxResultCount ?? 25, 1, 100)))
			: await AsyncExecuter.ToListAsync(ordered);
		return new PagedResultDto<StudentDiaryRemarkDto>(total, await MapRemarksAsync(rows, family: true));
	}

	public async Task<StudentDiaryRemarkDto> AcknowledgeAsync(Guid id)
	{
		var remark = await remarks.GetAsync(id);
		if (!remark.IsSent) throw new EntityNotFoundException(typeof(StudentDiaryRemark), id);
		await ResolveFamilyStudentAsync(remark.StudentId, guardianOnly: true);
		remark.Acknowledge(CurrentUser.Id ?? throw new AbpAuthorizationException(), Clock.Now);
		await remarks.UpdateAsync(remark, autoSave: true);
		await RecordEventAsync(remark, "Acknowledged");
		return (await MapRemarksAsync([remark], family: true))[0];
	}

	public async Task<StudentDiaryRemarkDto> CommentAsync(Guid id, ParentStudentDiaryCommentDto input)
	{
		var remark = await remarks.GetAsync(id);
		if (!remark.IsSent) throw new EntityNotFoundException(typeof(StudentDiaryRemark), id);
		await ResolveFamilyStudentAsync(remark.StudentId, guardianOnly: true);
		remark.AddParentComment(CurrentUser.Id ?? throw new AbpAuthorizationException(), input.Comment, Clock.Now);
		await remarks.UpdateAsync(remark, autoSave: true);
		await RecordEventAsync(remark, "Replied");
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
		if (subjectId.HasValue) await EnsureSubjectAssignmentAsync(student, subjectId.Value);
	}

	private async Task EnsureStaffCanReadRemarkAsync(StudentDiaryRemark remark)
	{
		var student = await GetStudentAsync(remark.StudentId);
		var accessible = await GetStaffStudentQueryAsync();
		if (!await AsyncExecuter.AnyAsync(accessible.Where(x => x.Id == student.Id))) throw new AbpAuthorizationException();
		if (await IsSchoolWideStaffAsync() || await IsAssignedClassTeacherAsync(student)) return;
		if (remark.SubjectId.HasValue) await EnsureSubjectAssignmentAsync(student, remark.SubjectId.Value);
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
		return roles.Any(role => IsSchoolWideRole(role.Name ?? string.Empty));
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
		var ids = entities.Select(x => x.Id).ToArray();
		var events = ids.Length == 0 ? new List<StudentDiaryRemarkEvent>() : await remarkEvents.GetListAsync(x => Enumerable.Contains(ids, x.RemarkId));
		var actorIds = entities.SelectMany(x => new[] { x.CreatorId, x.AcknowledgedByUserId, x.ParentCommentByUserId, x.RecipientUserId })
			.Concat(events.Select(x => x.ActorUserId))
			.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
		var actorNames = new Dictionary<Guid, string>();
		if (actorIds.Length > 0)
			foreach (var user in await users.GetListByIdsAsync(actorIds))
				actorNames[user.Id] = string.Join(" ", new[] { user.Name, user.Surname }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } name ? name : user.UserName ?? string.Empty;
		var authorRoles = new Dictionary<Guid, string>();
		var classTeacherRemarkIds = new HashSet<Guid>();
		if (family)
		{
			var diaryRoles = new[] { "Class Teacher", "Subject Teacher", "Principal", "Vice Principal", "School Admin", "School Administrator", "Teacher", "Admin" };
			var authorIds = entities.Where(x => x.CreatorId.HasValue).Select(x => x.CreatorId!.Value).Distinct().ToArray();
			foreach (var authorId in authorIds)
			{
				if (!actorNames.ContainsKey(authorId)) continue;
				var roles = (await users.GetRolesAsync(authorId)).Select(x => x.Name).ToArray();
				var specific = diaryRoles.Take(6).Where(role => roles.Contains(role, StringComparer.OrdinalIgnoreCase)).ToArray();
				var matched = specific.Length == 0
					? diaryRoles.Skip(6).Where(role => roles.Contains(role, StringComparer.OrdinalIgnoreCase)).ToArray()
					: specific;
				if (matched.Length == 1) authorRoles[authorId] = matched[0];
			}
			if (authorIds.Length > 0)
			{
				var authorEmployees = await employees.GetListAsync(x => x.TenantId == CurrentTenant.Id &&
					x.UserId.HasValue && Enumerable.Contains(authorIds, x.UserId.Value) && x.EmployeeStatusType == EmployeeStatusType.Active);
				var employeeIds = authorEmployees.Select(x => x.Id).ToArray();
				var assignments = await classTeachers.GetListAsync(x => x.TenantId == CurrentTenant.Id &&
					Enumerable.Contains(employeeIds, x.TeacherId) && x.Status == ClassTeacherAssignmentStatus.Active);
				var employeeUsers = authorEmployees.ToDictionary(x => x.Id, x => x.UserId);
				foreach (var remark in entities)
				{
					if (!remark.CreatorId.HasValue) continue;
					var role = authorRoles.GetValueOrDefault(remark.CreatorId.Value);
					if (role != null && (IsSchoolWideRole(role) || role == "Admin")) continue;
					if (assignments.Any(a => employeeUsers.GetValueOrDefault(a.TeacherId) == remark.CreatorId &&
						a.StandardId == remark.StandardId && a.DivisionId == remark.DivisionId &&
						(!a.AcademicYearId.HasValue || a.AcademicYearId == remark.AcademicYearId)))
						classTeacherRemarkIds.Add(remark.Id);
				}
			}
		}
		var studentIds = entities.Select(x => x.StudentId).Distinct().ToArray();
		var studentRows = await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync())
			.Where(s => Enumerable.Contains(studentIds, s.Id))
			.Select(s => new { s.Id, s.FirstName, s.MiddleName, s.LastName }));
		// Keep name formatting out of the EF query. Provider translation of string.Join/Where
		// inside the projection fails on SQL Server, turning a successful create into a 500
		// while mapping the response.
		var studentNames = studentRows.ToDictionary(
			x => x.Id,
			x => string.Join(" ", new[] { x.FirstName, x.MiddleName, x.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))));
		var subjectIds = entities.Where(x => x.SubjectId.HasValue).Select(x => x.SubjectId!.Value).Distinct().ToArray();
		List<Subject> subjectRows = subjectIds.Length == 0 ? new List<Subject>() : await subjectsCatalog.GetListAsync(x => Enumerable.Contains(subjectIds, x.Id));
		var subjectNames = subjectRows.ToDictionary(x => x.Id, x => x.Name);
		var mapped = entities.Select(x => new StudentDiaryRemarkDto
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
			IncidentDate = x.IncidentDate,
			CategoryId = x.CategoryId,
			CategoryLabel = x.CategoryLabel ?? (x.Title == null ? "Legacy" : null),
			Title = family && x.IsWithdrawn ? null : x.Title ?? "Legacy remark",
			NextStep = family ? null : x.NextStep,
			IsSent = x.IsSent,
			Status = x.IsWithdrawn ? "Withdrawn" : x.Title == null ? "Legacy" : !x.IsSent ? "Draft" : x.ParentCommentAt.HasValue ? "Replied" : x.AcknowledgedAt.HasValue ? "Acknowledged" : "Sent",
			RecipientUserId = x.RecipientUserId,
			RecipientName = actorNames.GetValueOrDefault(x.RecipientUserId ?? Guid.Empty),
			AuthorName = actorNames.GetValueOrDefault(x.CreatorId ?? Guid.Empty),
			AuthorRole = classTeacherRemarkIds.Contains(x.Id) ? "Class Teacher" : authorRoles.GetValueOrDefault(x.CreatorId ?? Guid.Empty),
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
			CanPublish = !family && x.CreatorId == CurrentUser.Id && !x.IsSent && !x.IsWithdrawn,
			CanWithdraw = !family && x.CreatorId == CurrentUser.Id && !x.IsWithdrawn
		}).ToList();
		foreach (var dto in mapped)
		{
			IEnumerable<StudentDiaryRemarkEvent> itemEvents = events.Where(x => x.RemarkId == dto.Id).OrderBy(x => x.OccurredAt);
			if (family && dto.IsWithdrawn) itemEvents = itemEvents.Where(x => x.Action == "Withdrawn").OrderBy(x => x.OccurredAt);
			dto.Timeline = itemEvents.Select(x => new StudentDiaryRemarkTimelineDto
			{
				Time = x.OccurredAt,
				Action = x.Action,
				ActorName = actorNames.GetValueOrDefault(x.ActorUserId ?? Guid.Empty),
				Details = family && dto.IsWithdrawn ? null : x.Details
			}).ToList();
		}
		return mapped;
	}

	private Task RecordEventAsync(StudentDiaryRemark remark, string action, string? details = null) =>
		remarkEvents.InsertAsync(new StudentDiaryRemarkEvent(GuidGenerator.Create(), CurrentTenant.Id, remark.Id, CurrentUser.Id, Clock.Now, action, details), autoSave: true);
}
