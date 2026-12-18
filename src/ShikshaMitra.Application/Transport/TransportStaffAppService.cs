using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.TransportStaffManagement)]
[RemoteService(false)]
public class TransportStaffAppService(
	IRepository<TransportStaff, Guid> staffRepository,
	IRepository<TransportRouteAssignment, Guid> assignmentRepository,
	IRepository<TransportRoute, Guid> routeRepository,
	IRepository<Employee, Guid> employeeRepository,
	TransportAcademicScope academicScope,
	TransportStaffEnrollmentAccess enrollmentAccess,
	TransportStaffDocumentPolicy documentPolicy,
	TransportStaffLicenceStatus licenceStatus,
	ITransportSettingsDependencyLock dependencyLock
) : ApplicationService, ITransportStaffAppService
{
	public async Task<PagedResultDto<TransportStaffDto>> GetListAsync(TransportStaffListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetListAsync));

		var staffQuery = (await staffRepository.GetQueryableAsync())
			.Where(staff => staff.AcademicYearId == input.AcademicYearId);
		var employeeQuery = await employeeRepository.GetQueryableAsync();
		var query =
			from staff in staffQuery
			join employee in employeeQuery on staff.EmployeeId equals employee.Id
			select new { Staff = (TransportStaff?)staff, Employee = employee, staff.Role };

		if (input.IncludeDirectoryStaff)
		{
			var candidates = await enrollmentAccess.GetDirectoryCandidatesAsync();
			query =
				from employee in employeeQuery
				join staff in staffQuery on employee.Id equals staff.EmployeeId into profiles
				from profile in profiles.DefaultIfEmpty()
				join candidate in candidates on (Guid?)employee.Id equals candidate.EmployeeId into directory
				from directoryStaff in directory.DefaultIfEmpty()
				where profile != null || directoryStaff.EmployeeId.HasValue
				select new
				{
					Staff = (TransportStaff?)profile,
					Employee = employee,
					Role = profile != null ? profile.Role : directoryStaff.Role
				};
		}

		if (input.Role.HasValue)
		{
			query = query.Where(row => row.Role == input.Role.Value);
		}

		if ((input.StaffStatus ?? input.Status) is { } status)
		{
			query = query.Where(row => row.Staff == null ? status == TransportStaffStatus.Active : row.Staff.Status == status);
		}

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(row =>
				row.Employee.EmployeeCode.ToLower().Contains(search) ||
				(row.Employee.FirstName != null && row.Employee.FirstName.ToLower().Contains(search)) ||
				(row.Employee.MiddleName != null && row.Employee.MiddleName.ToLower().Contains(search)) ||
				(row.Employee.LastName != null && row.Employee.LastName.ToLower().Contains(search)) ||
				(row.Staff != null && ((row.Employee.MobileNo != null && row.Employee.MobileNo.ToLower().Contains(search)) ||
					(row.Staff.LicenseNo != null && row.Staff.LicenseNo.ToLower().Contains(search)))));
		}

		var today = await licenceStatus.TodayAsync();
		var expiryLimit = today.AddDays(TransportStaffLicenceStatus.ExpiringInDays + 1);
		query = input.LicenceStatus switch
		{
			"Expired" => query.Where(row => row.Role == TransportStaffRole.Driver && row.Staff != null && row.Staff.LicenseExpiryDate < today),
			"ExpiringSoon" => query.Where(row => row.Role == TransportStaffRole.Driver && row.Staff != null &&
				row.Staff.LicenseExpiryDate >= today && row.Staff.LicenseExpiryDate < expiryLimit),
			"Current" => query.Where(row => row.Role == TransportStaffRole.Driver && row.Staff != null && row.Staff.LicenseExpiryDate >= expiryLimit),
			"NoExpiry" => query.Where(row => row.Role != TransportStaffRole.Driver || row.Staff == null || row.Staff.LicenseExpiryDate == null),
			_ => query
		};

		var definitions = await documentPolicy.GetDefinitionsAsync();
		var driverTypes = definitions.Driver.Select(setting => (Guid?)setting.Id).ToArray();
		var conductorTypes = definitions.Conductor.Select(setting => (Guid?)setting.Id).ToArray();
		var readiness = query.Select(row => new
		{
			row.Staff,
			row.Employee,
			row.Role,
			Expected = row.Role == TransportStaffRole.Driver ? driverTypes.Length : conductorTypes.Length,
			Uploaded = row.Role == TransportStaffRole.Driver
				? row.Employee.Documents.Where(document => Enumerable.Contains(driverTypes, document.DocumentNameId))
					.Select(document => document.DocumentNameId).Distinct().Count()
				: row.Employee.Documents.Where(document => Enumerable.Contains(conductorTypes, document.DocumentNameId))
					.Select(document => document.DocumentNameId).Distinct().Count()
		});
		readiness = input.DocumentStatus switch
		{
			"OnFile" => readiness.Where(row => row.Expected > 0 && row.Expected == row.Uploaded),
			"Pending" => readiness.Where(row => row.Expected > row.Uploaded),
			"NotConfigured" => readiness.Where(row => row.Expected == 0),
			_ => readiness
		};
		var totalCount = await AsyncExecuter.CountAsync(readiness);
		var rows = await AsyncExecuter.ToListAsync(
			readiness
				.OrderBy(row => row.Employee.FirstName)
				.ThenBy(row => row.Employee.LastName)
				.ThenBy(row => row.Staff == null ? row.Employee.Id : row.Staff.Id)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		var assignments = await GetCurrentAssignmentsForStaffAsync(rows.Where(row => row.Staff != null)
			.Select(row => row.Staff!.Id).ToList());
		return new PagedResultDto<TransportStaffDto>(
			totalCount,
			rows.Select(row => row.Staff is { } staff
				? MapStaff(staff, row.Employee, assignments, today, row.Expected, row.Uploaded)
				: MapDirectoryStaff(input.AcademicYearId, row.Employee, row.Role, row.Expected, row.Uploaded)).ToList());
	}

	public async Task<TransportStaffDto> GetAsync(Guid staffId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetAsync));
		var staff = await GetStaffForYearAsync(staffId, academicYearId);
		var employee = await GetEmployeeAsync(staff.EmployeeId);
		var assignments = await GetCurrentAssignmentsForStaffAsync([staff.Id]);
		var definitions = (await documentPolicy.GetDefinitionsAsync()).ForRole(staff.Role);
		var typeIds = definitions.Select(setting => setting.Id).ToHashSet();
		return MapStaff(staff, employee, assignments, await licenceStatus.TodayAsync(), typeIds.Count,
			employee.Documents.Where(document => document.DocumentNameId.HasValue &&
				typeIds.Contains(document.DocumentNameId.Value)).Select(document => document.DocumentNameId).Distinct().Count());
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransportStaffDto> CreateAsync(Guid academicYearId, CreateUpdateTransportStaffDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateAsync), writing: true);
		await dependencyLock.AcquireAsync();
		ValidateStaffInput(input);
		var employee = await GetActiveEmployeeAsync(input.EmployeeId);
		await EnsureStaffIsUniqueAsync(academicYearId, input.EmployeeId, input.Role);
		await EnsureEmployeeInEnrollmentScopeAsync(input.EmployeeId);
		await ValidateDriverLicenceAsync(input);

		var staff = new TransportStaff(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			Guid.Empty,
			input.EmployeeId,
			input.Role,
			GetLicenseNo(input),
			GetLicenseExpiryDate(input),
			input.ExperienceYears,
			input.Remarks);
		staff.SetAcademicYear(academicYearId);

		await staffRepository.InsertAsync(staff, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.StaffAdded, staff.Id);
		return MapStaff(staff, employee, new Dictionary<Guid, TransportStaffCurrentAssignment>());
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransportStaffDto> UpdateAsync(Guid staffId, Guid academicYearId, CreateUpdateTransportStaffDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateAsync), writing: true);
		await dependencyLock.AcquireAsync();
		ValidateStaffInput(input);
		var staff = await GetStaffForYearAsync(staffId, academicYearId);
		var employee = await GetActiveEmployeeAsync(input.EmployeeId);
		if (staff.EmployeeId != input.EmployeeId || staff.Role != input.Role)
		{
			await EnsureStaffIsUniqueAsync(academicYearId, input.EmployeeId, input.Role, staffId);
			await EnsureEmployeeInEnrollmentScopeAsync(input.EmployeeId);
		}
		await ValidateDriverLicenceAsync(input, staff);

		staff.UpdateDetails(
			input.EmployeeId,
			input.Role,
			GetLicenseNo(input),
			GetLicenseExpiryDate(input),
			input.ExperienceYears,
			input.Remarks);

		await staffRepository.UpdateAsync(staff, autoSave: true);
		var assignments = await GetCurrentAssignmentsForStaffAsync([staff.Id]);
		return MapStaff(staff, employee, assignments);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStaffDto> ChangeStatusAsync(Guid staffId, Guid academicYearId, ChangeTransportStaffStatusDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ChangeStatusAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var staff = await GetStaffForYearAsync(staffId, academicYearId);

		if (input.Status != TransportStaffStatus.Active)
		{
			var currentAssignment = await FindCurrentAssignmentForStaffAsync(staff.Id, academicYearId);
			if (currentAssignment != null)
			{
				throw new BusinessException(TransportErrorCodes.RouteAssignmentConflict)
					.WithData("StaffId", staffId)
					.WithData("RouteId", currentAssignment.RouteId);
			}
		}

		staff.ChangeStatus(input.Status, input.Remarks);
		await staffRepository.UpdateAsync(staff, autoSave: true);
		var employee = await GetEmployeeAsync(staff.EmployeeId);
		return MapStaff(staff, employee, new Dictionary<Guid, TransportStaffCurrentAssignment>());
	}

	public async Task<List<TransportOptionDto>> GetOptionsAsync(TransportStaffOptionsRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetOptionsAsync));

		var staffQuery = await staffRepository.GetQueryableAsync();
		var employeeQuery = await employeeRepository.GetQueryableAsync();
		var query =
			from staff in staffQuery
			join employee in employeeQuery on staff.EmployeeId equals employee.Id
			where staff.AcademicYearId == input.AcademicYearId && staff.Status == TransportStaffStatus.Active
			select new { Staff = staff, Employee = employee };

		if (input.Role.HasValue)
		{
			query = query.Where(row => row.Staff.Role == input.Role.Value);
		}

		if (input.OnlyAssignable)
		{
			var assignedStaffIds = await GetAssignedStaffIdsAsync(input.AcademicYearId);
			query = query.Where(row => !assignedStaffIds.Contains(row.Staff.Id));
		}

		var rows = await AsyncExecuter.ToListAsync(
			query
				.OrderBy(row => row.Employee.FirstName)
				.ThenBy(row => row.Employee.LastName));

		return rows.Select(row =>
		{
			var name = GetEmployeeName(row.Employee);
			var code = row.Employee.EmployeeCode;
			var label = string.IsNullOrWhiteSpace(code) ? name : $"{name} ({code})";
			return new TransportOptionDto
			{
				Id = row.Staff.Id,
				Label = label,
				Value = row.Staff.Id.ToString("D"),
				Name = name,
				Code = code,
				Description = row.Staff.Role.ToString()
			};
		}).ToList();
	}

	public async Task<PagedResultDto<TransportOptionDto>> GetEmployeeOptionsAsync(TransportStaffEmployeeSearchDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await enrollmentAccess.EnsureYearAsync(input.AcademicYearId, nameof(GetEmployeeOptionsAsync));
		if (!Enum.IsDefined(input.Role))
			throw new BusinessException(TransportErrorCodes.StaffRoleInvalid);
		if (input.StaffId.HasValue)
			await enrollmentAccess.RequireStaffAsync(input.StaffId.Value, input.AcademicYearId);

		var query = await enrollmentAccess.GetCandidatesAsync(input.AcademicYearId, input.Role, input.StaffId);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(employee => employee.EmployeeCode.ToLower().Contains(search) ||
				((employee.FirstName ?? "") + " " + (employee.LastName ?? "")).ToLower().Contains(search) ||
				(employee.MiddleName != null && employee.MiddleName.ToLower().Contains(search)));
		}

		var page = Math.Clamp(input.PageNumber, 1, 1_000_000);
		var pageSize = Math.Clamp(input.PageSize, 1, 50);
		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(employee => employee.FirstName)
			.ThenBy(employee => employee.LastName).ThenBy(employee => employee.Id)
			.Skip((page - 1) * pageSize).Take(pageSize)
			.Select(employee => new { employee.Id, employee.EmployeeCode, employee.FirstName, employee.MiddleName, employee.LastName }));
		return new(total, rows.Select(employee =>
		{
			var name = string.Join(" ", new[] { employee.FirstName, employee.MiddleName, employee.LastName }
				.Where(part => !string.IsNullOrWhiteSpace(part)));
			name = string.IsNullOrWhiteSpace(name) ? employee.EmployeeCode : name;
			return new TransportOptionDto
			{
				Id = employee.Id,
				Value = employee.Id.ToString("D"),
				Name = name,
				Code = employee.EmployeeCode,
				Label = string.IsNullOrWhiteSpace(employee.EmployeeCode) ? name : $"{name} ({employee.EmployeeCode})"
			};
		}).ToList());
	}

	private async Task EnsureEmployeeInEnrollmentScopeAsync(Guid employeeId)
	{
		if (!await enrollmentAccess.CanAccessHrEmployeeAsync(employeeId))
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
	}

	private async Task<TransportStaff> GetStaffForYearAsync(Guid staffId, Guid academicYearId)
	{
		var staff = await staffRepository.FindAsync(staffId);
		if (staff == null || staff.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportStaff), staffId);
		}

		return staff;
	}

	private async Task<Employee> GetEmployeeAsync(Guid employeeId)
	{
		var employee = await employeeRepository.FindAsync(employeeId);
		if (employee == null)
		{
			throw new BusinessException(TransportErrorCodes.StaffEmployeeNotFound).WithData("EmployeeId", employeeId);
		}

		return employee;
	}

	private async Task<Employee> GetActiveEmployeeAsync(Guid employeeId)
	{
		var employee = await GetEmployeeAsync(employeeId);
		if (employee.EmployeeStatusType.HasValue && employee.EmployeeStatusType.Value != EmployeeStatusType.Active)
		{
			throw new BusinessException(TransportErrorCodes.StaffEmployeeInactive).WithData("EmployeeId", employeeId);
		}

		return employee;
	}

	private Task EnsureCanUseYearAsync(Guid academicYearId, string operation, bool writing = false) =>
		academicScope.EnsureAsync(academicYearId, operation, writing);

	private async Task EnsureStaffIsUniqueAsync(Guid academicYearId, Guid employeeId, TransportStaffRole role, Guid? excludingStaffId = null)
	{
		var exists = await staffRepository.AnyAsync(staff =>
			staff.AcademicYearId == academicYearId &&
			staff.EmployeeId == employeeId &&
			staff.Role == role &&
			(!excludingStaffId.HasValue || staff.Id != excludingStaffId.Value));

		if (exists)
		{
			throw new BusinessException(TransportErrorCodes.StaffAlreadyExists)
				.WithData("EmployeeId", employeeId)
				.WithData("Role", role.ToString())
				.WithData("AcademicYearId", academicYearId);
		}
	}

	private async Task<TransportRouteAssignment?> FindCurrentAssignmentForStaffAsync(Guid staffId, Guid academicYearId)
	{
		var query = await assignmentRepository.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(query.Where(assignment =>
			assignment.AcademicYearId == academicYearId &&
			assignment.EffectiveTo == null &&
			(assignment.DriverStaffId == staffId || assignment.ConductorStaffId == staffId)));
	}

	private async Task<HashSet<Guid>> GetAssignedStaffIdsAsync(Guid academicYearId)
	{
		var query = await assignmentRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(query.Where(assignment =>
			assignment.AcademicYearId == academicYearId &&
			assignment.EffectiveTo == null));

		return rows
			.SelectMany(assignment => new[] { assignment.DriverStaffId, assignment.ConductorStaffId ?? Guid.Empty })
			.Where(id => id != Guid.Empty)
			.ToHashSet();
	}

	private async Task<IReadOnlyDictionary<Guid, TransportStaffCurrentAssignment>> GetCurrentAssignmentsForStaffAsync(List<Guid> staffIds)
	{
		if (staffIds.Count == 0)
		{
			return new Dictionary<Guid, TransportStaffCurrentAssignment>();
		}

		var assignmentQuery = await assignmentRepository.GetQueryableAsync();
		var routeQuery = await routeRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from assignment in assignmentQuery
			join route in routeQuery on assignment.RouteId equals route.Id
			where assignment.EffectiveTo == null &&
				(staffIds.Contains(assignment.DriverStaffId) ||
					(assignment.ConductorStaffId.HasValue && staffIds.Contains(assignment.ConductorStaffId.Value)))
			select new { Assignment = assignment, Route = route });

		var result = new Dictionary<Guid, TransportStaffCurrentAssignment>();
		foreach (var row in rows)
		{
			result[row.Assignment.DriverStaffId] = new TransportStaffCurrentAssignment(row.Route.Id, row.Route.RouteName);
			if (row.Assignment.ConductorStaffId.HasValue)
			{
				result[row.Assignment.ConductorStaffId.Value] = new TransportStaffCurrentAssignment(row.Route.Id, row.Route.RouteName);
			}
		}

		return result;
	}

	private static void ValidateStaffInput(CreateUpdateTransportStaffDto input)
	{
		if (input.EmployeeId == Guid.Empty)
		{
			throw new UserFriendlyException("Employee is required.");
		}

		if (!Enum.IsDefined(input.Role))
		{
			throw new BusinessException(TransportErrorCodes.StaffRoleInvalid).WithData("Role", input.Role);
		}

		if (input.Role == TransportStaffRole.Driver)
		{
			if (string.IsNullOrWhiteSpace(GetLicenseNo(input)))
			{
				throw new UserFriendlyException("Driver license no. is required.");
			}

			if (!GetLicenseExpiryDate(input).HasValue)
			{
				throw new UserFriendlyException("Driver license expiry date is required.");
			}
		}

		if (input.ExperienceYears.HasValue && input.ExperienceYears.Value < 0)
		{
			throw new UserFriendlyException("Experience years cannot be negative.");
		}
	}

	private static string? GetLicenseNo(CreateUpdateTransportStaffDto input) =>
		string.IsNullOrWhiteSpace(input.LicenseNo) ? input.LicenceNo : input.LicenseNo;

	private static DateTime? GetLicenseExpiryDate(CreateUpdateTransportStaffDto input) =>
		input.LicenseExpiryDate ?? input.LicenceExpiryDate;

	private async Task ValidateDriverLicenceAsync(CreateUpdateTransportStaffDto input, TransportStaff? existing = null)
	{
		if (input.Role != TransportStaffRole.Driver)
			return;

		var licenceNo = GetLicenseNo(input)!.Trim();
		var licenceKey = NormalizeLicenceNumber(licenceNo);
		if (licenceNo.Length > 50 || licenceKey.Length == 0)
			throw new BusinessException(TransportErrorCodes.StaffLicenceNumberInvalid);

		var sameDriverLicence = existing?.Role == TransportStaffRole.Driver &&
			existing.EmployeeId == input.EmployeeId && existing.LicenseNo is { } existingNumber &&
			string.Equals(NormalizeLicenceNumber(existingNumber), licenceKey, StringComparison.Ordinal);
		var expiry = GetLicenseExpiryDate(input)!.Value.Date;
		if ((!sameDriverLicence || existing?.LicenseExpiryDate?.Date != expiry) &&
			expiry < await licenceStatus.TodayAsync())
			throw new BusinessException(TransportErrorCodes.StaffLicenceExpiryPast);

		if (sameDriverLicence)
			return;

		await dependencyLock.AcquireAsync();
		var tenantId = CurrentTenant.Id;
		var existingId = existing?.Id;
		if (await staffRepository.AnyAsync(staff =>
			staff.TenantId == tenantId && staff.Role == TransportStaffRole.Driver &&
			staff.EmployeeId != input.EmployeeId && (!existingId.HasValue || staff.Id != existingId.Value) &&
			staff.LicenseNo != null && staff.LicenseNo.Replace(" ", "").Replace("-", "").ToUpper() == licenceKey))
			throw new BusinessException(TransportErrorCodes.StaffLicenceNumberDuplicate);
	}

	private static string NormalizeLicenceNumber(string licenceNo) =>
		licenceNo.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();

	private static TransportStaffDto MapStaff(
		TransportStaff staff,
		Employee employee,
		IReadOnlyDictionary<Guid, TransportStaffCurrentAssignment> assignments,
		DateTime? schoolDate = null,
		int expectedDocuments = 0,
		int uploadedDocuments = 0)
	{
		assignments.TryGetValue(staff.Id, out var assignment);
		var name = GetEmployeeName(employee);
		var employeeCode = employee.EmployeeCode ?? string.Empty;
		return new TransportStaffDto
		{
			Id = staff.Id,
			AcademicYearId = staff.AcademicYearId ?? Guid.Empty,
			AcademicMediumId = staff.AcademicMediumId,
			EmployeeId = staff.EmployeeId,
			EmployeeCode = employeeCode,
			EmployeeIdentifier = employeeCode,
			Name = name,
			Email = employee.Email,
			PhoneNo = employee.MobileNo,
			Role = staff.Role.ToString(),
			RoleId = staff.Role,
			LicenseNo = staff.LicenseNo,
			LicenceNo = staff.LicenseNo,
			LicenseExpiryDate = staff.LicenseExpiryDate,
			LicenceStatus = TransportStaffLicenceStatus.Evaluate(staff.Role, staff.LicenseExpiryDate, schoolDate ?? DateTime.UtcNow.Date),
			DocumentStatus = GetDocumentStatus(expectedDocuments, uploadedDocuments),
			LicenceExpiryDate = staff.LicenseExpiryDate,
			LicenceExpiry = staff.LicenseExpiryDate?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture),
			ExperienceYears = staff.ExperienceYears,
			Experience = staff.ExperienceYears.HasValue ? $"{staff.ExperienceYears.Value} years" : string.Empty,
			Status = staff.Status,
			StatusName = staff.Status == TransportStaffStatus.OnLeave ? "On Leave" : staff.Status.ToString(),
			AssignedRoute = assignment?.RouteName,
			AssignedRouteId = assignment?.RouteId,
			Remarks = staff.Remarks,
			CreationTime = staff.CreationTime,
			CreatorId = staff.CreatorId,
			LastModificationTime = staff.LastModificationTime,
			LastModifierId = staff.LastModifierId
		};
	}

	private static TransportStaffDto MapDirectoryStaff(Guid academicYearId, Employee employee,
		TransportStaffRole role, int expectedDocuments, int uploadedDocuments) => new()
	{
		Id = employee.Id,
		IsDirectoryOnly = true,
		AcademicYearId = academicYearId,
		EmployeeId = employee.Id,
		EmployeeCode = employee.EmployeeCode,
		EmployeeIdentifier = employee.EmployeeCode,
		Name = GetEmployeeName(employee),
		Role = role.ToString(),
		RoleId = role,
		Status = TransportStaffStatus.Active,
		StatusName = nameof(TransportStaffStatus.Active),
		DocumentStatus = GetDocumentStatus(expectedDocuments, uploadedDocuments)
	};

	private static string GetDocumentStatus(int expectedDocuments, int uploadedDocuments) =>
		expectedDocuments == 0 ? "NotConfigured" : uploadedDocuments == expectedDocuments ? "OnFile" : "Pending";

	private static string GetEmployeeName(Employee employee)
	{
		var name = employee.EmployeeName;
		return string.IsNullOrWhiteSpace(name) ? employee.EmployeeCode : name;
	}

	private sealed record TransportStaffCurrentAssignment(Guid RouteId, string RouteName);
}
