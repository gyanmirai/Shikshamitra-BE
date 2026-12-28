using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Seeders;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.ClassManagement.ClassTeacherAssignment;

[RemoteService(IsEnabled = false)]
public class ClassTeacherAssignmentAppService(
	IRepository<ClassTeacher.ClassTeacher, Guid> classTeacherRepository,
	IRepository<Standard, Guid> standardRepository,
	IRepository<Division, Guid> divisionRepository,
	IRepository<EducationMediumStage, Guid> educationMediumStageRepository,
	IRepository<Employee, Guid> employeeRepository,
	IIdentityUserRepository userRepository,
	IGuidGenerator guidGenerator,
	AcademicPermissionUserScopeSyncer academicPermissionUserScopeSyncer,
	IClassTeacherAccessService classTeacherAccessService,
	ILogger<ClassTeacherAssignmentAppService> logger
) : ApplicationService, IClassTeacherAssignmentAppService
{
	private const int MaximumClassTeacherAssignments = 2;

	public async Task<ClassTeacherWorkspaceDto> GetWorkspaceAsync(Guid organizationId)
	{
		var context = await LoadContextAsync(organizationId);
		var rows = BuildRows(context);
		return new ClassTeacherWorkspaceDto
		{
			Items = rows,
			Summary = BuildSummary(rows, rows.Count(row => row.AssignmentStatus == "Changed")),
			EligibleTeachers = BuildEligibleTeachers(context, null)
		};
	}

	public async Task<List<ClassTeacherRowDto>> GetClassTeacherAssignmentsAsync(Guid organizationId)
	{
		logger.LogInformation(
			"Getting class teacher assignments for organization {OrganizationId}",
			organizationId
		);

		var context = await LoadContextAsync(organizationId);
		return BuildRows(context);
	}

	public async Task<ClassTeacherSummaryDto> GetClassTeacherAssignmentSummaryAsync(Guid organizationId)
	{
		var rows = await GetClassTeacherAssignmentsAsync(organizationId);
		return BuildSummary(
			rows,
			pendingChanges: rows.Count(row => row.AssignmentStatus == "Changed")
		);
	}

	public async Task<List<ClassTeacherEligibleTeacherDto>> GetEligibleTeachersAsync(
		Guid organizationId,
		Guid? classId = null,
		Guid? divisionId = null,
		string? search = null
	)
	{
		var context = await LoadContextAsync(organizationId, activeTeachingEmployeesOnly: true);
		var normalizedSearch = search?.Trim().ToLowerInvariant();
		return BuildEligibleTeachers(context, normalizedSearch);
	}

	private List<ClassTeacherEligibleTeacherDto> BuildEligibleTeachers(
		ClassTeacherAssignmentContext context, string? normalizedSearch)
	{
		return context.Employees
			.Where(employee =>
				employee.EmployeeStatusType == EmployeeStatusType.Active &&
				employee.EmployeeGroup == EmployeeGroupType.Teaching
			)
			.Where(employee =>
				string.IsNullOrWhiteSpace(normalizedSearch) ||
				employee.EmployeeName.ToLowerInvariant().Contains(normalizedSearch) ||
				(employee.EmployeeCode ?? string.Empty).ToLowerInvariant().Contains(normalizedSearch) ||
				(employee.Department ?? string.Empty).ToLowerInvariant().Contains(normalizedSearch)
			)
			.Select(employee => BuildEligibleTeacher(employee, context))
			.OrderByDescending(teacher => teacher.IsEligible)
			.ThenByDescending(teacher => teacher.RecommendationScore)
			.ThenBy(teacher => teacher.TeacherName)
			.ToList();
	}

	public async Task<ClassTeacherValidationResultDto> ValidateClassTeacherAssignmentsAsync(
		SaveClassTeacherAssignmentsDto input
	)
	{
		var context = await LoadContextAsync(input.OrganizationId);
		var issues = BuildValidationIssues(input, context);
		var incomingRows = BuildRowsFromInput(input, context, issues);

		return new ClassTeacherValidationResultDto
		{
			CanConfirm = !issues.Any(issue => issue.Severity == "Critical"),
			Issues = issues,
			Summary = BuildSummary(incomingRows, pendingChanges: input.Assignments.Count)
		};
	}

	public async Task<List<ClassTeacherAssignmentHistoryDto>> GetClassTeacherAssignmentHistoryAsync(
		Guid organizationId
	)
	{
		var context = await LoadContextAsync(organizationId);
		var standardsById = context.Standards.ToDictionary(standard => standard.Id);
		var divisionsById = context.Divisions.ToDictionary(division => division.Id);
		var teachersById = context.Employees.ToDictionary(employee => employee.Id);
		var changedUserIds = context.ClassTeachers
			.Select(assignment => assignment.LastModifierId ?? assignment.CreatorId)
			.Where(id => id.HasValue)
			.Select(id => id!.Value)
			.Distinct()
			.ToList();
		var users = changedUserIds.Any()
			? await userRepository.GetListByIdsAsync(changedUserIds)
			: new List<IdentityUser>();

		return context.ClassTeachers
			.OrderByDescending(assignment => assignment.LastModificationTime ?? assignment.CreationTime)
			.Select(assignment =>
			{
				standardsById.TryGetValue(assignment.StandardId, out var standard);
				divisionsById.TryGetValue(assignment.DivisionId, out var division);
				teachersById.TryGetValue(assignment.TeacherId, out var teacher);
				var changedById = assignment.LastModifierId ?? assignment.CreatorId;
				var changedBy = changedById.HasValue
					? users.FirstOrDefault(user => user.Id == changedById.Value)
					: null;

				return new ClassTeacherAssignmentHistoryDto
				{
					ClassId = assignment.StandardId,
					ClassName = standard?.Name ?? "Class",
					DivisionId = assignment.DivisionId,
					DivisionName = division?.Name ?? "Division",
					NewTeacherId = assignment.TeacherId == Guid.Empty ? null : assignment.TeacherId,
					NewTeacherName = teacher?.EmployeeName,
					ChangedAt = assignment.LastModificationTime ?? assignment.CreationTime,
					ChangedBy = changedBy == null
						? "System"
						: $"{changedBy.Name} {changedBy.Surname}".Trim(),
					ChangeReason = assignment.LastModificationTime.HasValue
						? "Assignment updated"
						: "Assignment created"
				};
			})
			.ToList();
	}

	[UnitOfWork(true)]
	public async Task<ApiSuccessResponseDto> SaveClassTeacherAssignmentsAsync(
		SaveClassTeacherAssignmentsDto input
	)
	{
		logger.LogInformation(
			"Saving class teacher assignments for organization {OrganizationId}",
			input.OrganizationId
		);

		var notices = LazyServiceProvider.LazyGetRequiredService<ClassTeacherNotificationPublication>();
		var tenantId = CurrentTenant.Id;
		var placements = from stage in await educationMediumStageRepository.GetQueryableAsync()
			let medium = stage.EducationMedium
			let board = medium.EducationBoard
			where stage.Id == input.OrganizationId && stage.TenantId == tenantId &&
				medium.TenantId == tenantId && board.TenantId == tenantId && board.AcademicYear.TenantId == tenantId
			select new { StageId = stage.Id, MediumId = medium.Id, BoardId = board.Id, YearId = board.AcademicYearId };
		var placement = await AsyncExecuter.SingleOrDefaultAsync(placements)
			?? throw new BusinessException("ClassManagement:ClassTeacherAssignmentValidationFailed")
				.WithData("Message", "The selected organization has no valid academic placement.");
		await notices.LockAsync(placement.YearId);

		var validation = await ValidateClassTeacherAssignmentsAsync(input);
		if (!validation.CanConfirm)
		{
			var message = string.Join(
				" ",
				validation.Issues
					.Where(issue => issue.Severity == "Critical")
					.Take(3)
					.Select(issue => issue.Message)
			);

			throw new BusinessException("ClassManagement:ClassTeacherAssignmentValidationFailed")
				.WithData("Message", message);
		}

		try
		{
			var orgStandards = await standardRepository.GetListAsync(
				standard => standard.EducationMediumStageId == input.OrganizationId
			);
			var orgStandardIds = orgStandards.Select(standard => standard.Id).ToList();

			var existingAssignments = await classTeacherRepository.GetListAsync(
				assignment => orgStandardIds.Contains(assignment.StandardId)
			);
			var activeAssignments = existingAssignments.Where(assignment =>
				assignment.Status == ClassTeacherAssignmentStatus.Active).ToList();
			var activeKeys = activeAssignments.Select(assignment => (assignment.StandardId, assignment.DivisionId)).ToHashSet();
			var affectedTeacherIds = existingAssignments
				.Select(assignment => assignment.TeacherId)
				.Concat(input.Assignments.Select(assignment => assignment.TeacherId))
				.Distinct()
				.ToList();
			var affectedUserIds = affectedTeacherIds.Count == 0
				? []
				: (await employeeRepository.GetListAsync(employee => affectedTeacherIds.Contains(employee.Id)))
					.Where(employee => employee.UserId.HasValue)
					.Select(employee => employee.UserId!.Value)
					.ToList();
			var notificationChanges = await notices.PrepareAsync(input, orgStandardIds.ToArray(), existingAssignments, CurrentUser.Id);
			var obsolete = input.SaveAsDraft
				? existingAssignments.Where(assignment => assignment.Status != ClassTeacherAssignmentStatus.Active).ToList()
				: existingAssignments;
			if (obsolete.Count > 0)
			{
				await classTeacherRepository.DeleteManyAsync(obsolete, autoSave: true);
			}

			if (input.SaveAsDraft)
			{
				var proposed = input.Assignments.ToDictionary(assignment => (assignment.ClassId, assignment.DivisionId));
				foreach (var active in activeAssignments)
				{
					active.SaveDraftChange(proposed.GetValueOrDefault((active.StandardId, active.DivisionId))?.TeacherId);
					await classTeacherRepository.UpdateAsync(active);
				}
			}

			foreach (var assignment in input.Assignments)
			{
				if (input.SaveAsDraft && activeKeys.Contains((assignment.ClassId, assignment.DivisionId)))
					continue;
				var status = input.SaveAsDraft ? ClassTeacherAssignmentStatus.Draft : ClassTeacherAssignmentStatus.Active;

				var newAssignment = new ClassTeacher.ClassTeacher(
					guidGenerator.Create(),
					CurrentTenant.Id,
					assignment.ClassId,
					assignment.DivisionId,
					assignment.TeacherId,
					placement.MediumId,
					academicYearId: placement.YearId,
					educationBoardId: placement.BoardId,
					educationMediumId: placement.MediumId,
					educationMediumStageId: placement.StageId,
					status: status
				);

				await classTeacherRepository.InsertAsync(newAssignment);
			}

			// Class-teacher assignments are a first-class source of user scope. Persist
			// the replacement set before synchronizing so the synchronizer sees both
			// additions and removals in the same transaction.
			await CurrentUnitOfWork!.SaveChangesAsync();
			if (!input.SaveAsDraft)
			{
				await academicPermissionUserScopeSyncer.SyncAsync();
				await classTeacherAccessService.InvalidateAsync(affectedUserIds);
				await notices.CaptureAsync(notificationChanges);
			}

			return new ApiSuccessResponseDto
			{
				Success = true,
				Message = input.SaveAsDraft
					? "Class teacher assignment draft saved successfully."
					: "Class teacher assignments confirmed successfully."
			};
		}
		catch (BusinessException)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to save class teacher assignments");
			throw new BusinessException("ClassManagement:ClassTeacherAssignmentSaveFailed");
		}
	}

	private async Task<ClassTeacherAssignmentContext> LoadContextAsync(
		Guid organizationId,
		bool activeTeachingEmployeesOnly = false
	)
	{
		var standards = await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
			.Where(standard => standard.EducationMediumStageId == organizationId)
			.Select(standard => new StandardRead(standard.Id, standard.Name, standard.AgeLowerLimit)));
		var standardIds = standards.Select(standard => standard.Id).ToList();
		var divisions = standardIds.Any()
			? await AsyncExecuter.ToListAsync((await divisionRepository.GetQueryableAsync())
				.Where(division => Enumerable.Contains(standardIds, division.StandardId))
				.Select(division => new DivisionRead(division.Id, division.StandardId, division.Name, division.Strength)))
			: new List<DivisionRead>();
		var selectedYears = (await educationMediumStageRepository.GetQueryableAsync())
			.Where(stage => stage.Id == organizationId)
			.Select(stage => stage.EducationMedium.EducationBoard.AcademicYearId);
		var assignmentQuery = from assignment in await classTeacherRepository.GetQueryableAsync()
			join standard in await standardRepository.GetQueryableAsync() on assignment.StandardId equals standard.Id
			where standard.EducationMediumStageId == organizationId ||
				assignment.Status == ClassTeacherAssignmentStatus.Active &&
				selectedYears.Contains(standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId)
			select new
			{
				standard.EducationMediumStageId, assignment.StandardId, assignment.DivisionId, assignment.TeacherId,
				assignment.HasDraftChange, assignment.DraftTeacherId, assignment.Status, assignment.CreationTime,
				assignment.LastModificationTime, assignment.CreatorId, assignment.LastModifierId
			};
		var assignments = await AsyncExecuter.ToListAsync(assignmentQuery);
		var classTeachers = assignments.Where(assignment => assignment.EducationMediumStageId == organizationId)
			.Select(assignment => new AssignmentRead(assignment.StandardId, assignment.DivisionId,
				assignment.HasDraftChange ? assignment.DraftTeacherId ?? Guid.Empty : assignment.TeacherId,
				assignment.HasDraftChange ? ClassTeacherAssignmentStatus.Draft : assignment.Status, assignment.CreationTime,
				assignment.LastModificationTime, assignment.CreatorId, assignment.LastModifierId)).ToList();
		var outsideCounts = assignments.Where(assignment => assignment.EducationMediumStageId != organizationId)
			.GroupBy(assignment => assignment.TeacherId)
			.ToDictionary(group => group.Key, group => group.Select(item => item.DivisionId).Distinct().Count());
		var employeeQuery = await employeeRepository.GetQueryableAsync();
		if (activeTeachingEmployeesOnly)
			employeeQuery = employeeQuery.Where(employee => employee.EmployeeStatusType == EmployeeStatusType.Active &&
				employee.EmployeeGroup == EmployeeGroupType.Teaching);
		var employees = await AsyncExecuter.ToListAsync(employeeQuery.Select(employee => new TeacherRead(
			employee.Id, employee.FirstName, employee.LastName, employee.EmployeeCode, employee.Department,
			employee.EmployeeStatusType, employee.EmployeeGroup)));

		return new ClassTeacherAssignmentContext(
			organizationId,
			standards,
			divisions,
			classTeachers,
			employees,
			outsideCounts
		);
	}

	private List<ClassTeacherRowDto> BuildRows(ClassTeacherAssignmentContext context)
	{
		var classTeachersByKey = context.ClassTeachers.ToLookup(assignment => (assignment.StandardId, assignment.DivisionId));
		var employeesById = context.Employees.ToDictionary(employee => employee.Id);

		return context.Standards
			.OrderBy(standard => standard.AgeLowerLimit)
			.ThenBy(standard => standard.Name)
			.SelectMany(standard => context.Divisions
				.Where(division => division.StandardId == standard.Id)
				.OrderBy(division => division.Name)
				.Select(division =>
				{
					var assignments = classTeachersByKey[(standard.Id, division.Id)].ToList();
					var assignment = assignments.OrderByDescending(item => item.LastModificationTime ?? item.CreationTime)
						.ThenBy(item => item.TeacherId).FirstOrDefault();
					AssignedTeacherDto? assignedTeacher = null;
					var issues = new List<ClassTeacherValidationIssueDto>();
					if (assignments.Select(item => item.TeacherId).Distinct().Count() > 1)
						issues.Add(new ClassTeacherValidationIssueDto
						{
							Severity = "Critical", Code = "CONFLICTING_ASSIGNMENTS", ClassId = standard.Id, DivisionId = division.Id,
							Message = "More than one teacher is recorded for this division.",
							SuggestedFix = "Select and confirm a single teacher for this division."
						});

					if (assignment is { TeacherId: var teacherId, Status: ClassTeacherAssignmentStatus.Draft } && teacherId == Guid.Empty)
					{
						issues.Add(new ClassTeacherValidationIssueDto
						{
							Severity = "Warning", Code = "DRAFT_ASSIGNMENT", ClassId = standard.Id, DivisionId = division.Id,
							Message = "A class-teacher removal is awaiting confirmation.",
							SuggestedFix = "Review and confirm the draft assignment."
						});
					}
					else if (assignment != null && employeesById.TryGetValue(assignment.TeacherId, out var employee))
					{
						assignedTeacher = BuildAssignedTeacher(employee, context, standard.Id, division.Id);
						issues.AddRange(BuildTeacherIssues(employee, context, standard.Id, division.Id));
						if (assignment.Status == ClassTeacherAssignmentStatus.Draft)
						{
							issues.Add(new ClassTeacherValidationIssueDto
							{
								Severity = "Warning",
								Code = "DRAFT_ASSIGNMENT",
								ClassId = standard.Id,
								DivisionId = division.Id,
								TeacherId = employee.Id,
								Message = $"{standard.Name} {division.Name} has a saved class-teacher draft awaiting confirmation.",
								SuggestedFix = "Review and confirm the draft assignment."
							});
						}
					}
					else
					{
						issues.Add(new ClassTeacherValidationIssueDto
						{
							Severity = "Warning",
							Code = "UNASSIGNED",
							ClassId = standard.Id,
							DivisionId = division.Id,
							Message = $"{standard.Name} {division.Name} does not have a class teacher.",
							SuggestedFix = "Assign an active teacher before final confirmation."
						});
					}

					return new ClassTeacherRowDto
					{
						ClassId = standard.Id,
						ClassName = standard.Name,
						DivisionId = division.Id,
						DivisionName = division.Name,
						StudentCount = division.Strength,
						AssignmentStatus = issues.Any(issue => issue.Code == "CONFLICTING_ASSIGNMENTS") ? "Conflict"
							: assignment?.Status == ClassTeacherAssignmentStatus.Draft
							? "Changed"
							: assignedTeacher == null
								? "Unassigned"
							: issues.Any(issue => issue.Severity == "Critical")
								? "Conflict"
								: "Active",
						ApprovalStatus = assignment?.Status == ClassTeacherAssignmentStatus.Draft
							? "Pending"
							: assignedTeacher == null
								? "Not Submitted"
								: "Approved",
						AcknowledgmentStatus = assignedTeacher == null ? "Not Sent" : "Pending",
						HandoverStatus = assignedTeacher == null ? "Not Required" : "Pending",
						AssignmentType = "Permanent",
						LastUpdatedAt = assignment?.LastModificationTime ?? assignment?.CreationTime,
						ConflictCount = issues.Count(issue => issue.Severity != "Info"),
						Issues = issues,
						AssignedTeacher = assignedTeacher
					};
				}))
			.ToList();
	}

	private List<ClassTeacherRowDto> BuildRowsFromInput(
		SaveClassTeacherAssignmentsDto input,
		ClassTeacherAssignmentContext context,
		List<ClassTeacherValidationIssueDto> issues
	)
	{
		var employeesById = context.Employees.ToDictionary(employee => employee.Id);
		var assignmentsByKey = input.Assignments
			.GroupBy(assignment => (assignment.ClassId, assignment.DivisionId))
			.ToDictionary(group => group.Key, group => group.Last());

		return context.Standards
			.OrderBy(standard => standard.AgeLowerLimit)
			.ThenBy(standard => standard.Name)
			.SelectMany(standard => context.Divisions
				.Where(division => division.StandardId == standard.Id)
				.OrderBy(division => division.Name)
				.Select(division =>
				{
					assignmentsByKey.TryGetValue((standard.Id, division.Id), out var assignment);
					var rowIssues = issues
						.Where(issue => issue.ClassId == standard.Id && issue.DivisionId == division.Id)
						.ToList();

					return new ClassTeacherRowDto
					{
						ClassId = standard.Id,
						ClassName = standard.Name,
						DivisionId = division.Id,
						DivisionName = division.Name,
						StudentCount = division.Strength,
						AssignmentStatus = assignment == null
							? "Unassigned"
							: rowIssues.Any(issue => issue.Severity == "Critical")
								? "Conflict"
								: "Changed",
						ConflictCount = rowIssues.Count(issue => issue.Severity != "Info"),
						Issues = rowIssues,
						AssignedTeacher = assignment != null &&
							employeesById.TryGetValue(assignment.TeacherId, out var employee)
								? BuildAssignedTeacher(employee, context)
								: null
					};
				}))
			.ToList();
	}

	private ClassTeacherSummaryDto BuildSummary(List<ClassTeacherRowDto> rows, int pendingChanges)
	{
		var summary = new ClassTeacherSummaryDto
		{
			TotalClasses = rows.Count,
			Assigned = rows.Count(row => row.AssignedTeacher != null),
			Unassigned = rows.Count(row => row.AssignedTeacher == null),
			Conflicts = rows.Count(row => row.ConflictCount > 0),
			PendingChanges = pendingChanges,
			PendingApproval = rows.Count(row => row.ApprovalStatus == "Pending"),
			TemporaryAssignments = rows.Count(row => row.AssignmentType == "Temporary"),
			AcknowledgmentPending = rows.Count(row => row.AcknowledgmentStatus == "Pending")
		};

		summary.Status = summary.Conflicts > 0
			? "Attention Needed"
			: summary.Unassigned > 0
				? "Partially Assigned"
				: "Ready";

		if (summary.Unassigned > 0)
		{
			summary.Reasons.Add($"{summary.Unassigned} class divisions are unassigned.");
		}

		if (summary.Conflicts > 0)
		{
			summary.Reasons.Add($"{summary.Conflicts} assignments need review.");
		}

		if (summary.PendingChanges > 0)
		{
			summary.Reasons.Add($"{summary.PendingChanges} draft changes are not confirmed.");
		}

		return summary;
	}

	private AssignedTeacherDto BuildAssignedTeacher(
		TeacherRead employee,
		ClassTeacherAssignmentContext context,
		Guid? excludeClassId = null,
		Guid? excludeDivisionId = null
	)
	{
		var eligibleTeacher = BuildEligibleTeacher(employee, context, excludeClassId, excludeDivisionId);

		return new AssignedTeacherDto
		{
			TeacherId = employee.Id,
			TeacherName = employee.EmployeeName,
			EmployeeCode = employee.EmployeeCode,
			Department = employee.Department,
			IsActive = eligibleTeacher.IsActive,
			CurrentClassTeacherCount = eligibleTeacher.CurrentClassTeacherCount,
			MaximumClassTeacherCount = eligibleTeacher.MaximumClassTeacherCount,
			AvailabilityStatus = eligibleTeacher.AvailabilityStatus,
			WorkloadStatus = eligibleTeacher.WorkloadStatus,
			ConflictStatus = eligibleTeacher.ConflictStatus,
			RecommendationScore = eligibleTeacher.RecommendationScore
		};
	}

	private ClassTeacherEligibleTeacherDto BuildEligibleTeacher(
		TeacherRead employee,
		ClassTeacherAssignmentContext context,
		Guid? excludeClassId = null,
		Guid? excludeDivisionId = null
	)
	{
		var classTeacherCount = context.CountAssignments(employee.Id, excludeClassId, excludeDivisionId);
		var isActive = employee.EmployeeStatusType == EmployeeStatusType.Active;
		var isTeachingStaff = employee.EmployeeGroup == EmployeeGroupType.Teaching;
		var isOverLimit = classTeacherCount >= MaximumClassTeacherAssignments;
		var reasons = new List<string>();

		if (!isActive)
		{
			reasons.Add("Teacher is not active.");
		}

		if (!isTeachingStaff)
		{
			reasons.Add("Employee is not categorized as teaching staff.");
		}

		if (isOverLimit)
		{
			reasons.Add($"Teacher already has {classTeacherCount} class teacher responsibilities.");
		}

		var score = 100 - Math.Min(classTeacherCount * 25, 75);
		if (!isActive || !isTeachingStaff)
		{
			score = 0;
		}

		return new ClassTeacherEligibleTeacherDto
		{
			TeacherId = employee.Id,
			TeacherName = employee.EmployeeName,
			EmployeeCode = employee.EmployeeCode,
			Department = employee.Department,
			CurrentWorkload = classTeacherCount,
			MaximumWorkload = 30,
			CurrentClassTeacherCount = classTeacherCount,
			MaximumClassTeacherCount = MaximumClassTeacherAssignments,
			IsActive = isActive,
			IsEligible = isActive && isTeachingStaff && !isOverLimit,
			HasTimetableConflict = false,
			IsOnLeave = false,
			AvailabilityStatus = !isActive
				? "Inactive"
				: isTeachingStaff
					? "Available"
					: "Ineligible",
			WorkloadStatus = isOverLimit
				? "Exceeded"
				: classTeacherCount == MaximumClassTeacherAssignments - 1
					? "Near Capacity"
					: "Normal",
			ConflictStatus = reasons.Any() ? "Needs Review" : "None",
			RecommendationScore = score,
			IneligibilityReasons = reasons
		};
	}

	private List<ClassTeacherValidationIssueDto> BuildValidationIssues(
		SaveClassTeacherAssignmentsDto input,
		ClassTeacherAssignmentContext context
	)
	{
		var issues = new List<ClassTeacherValidationIssueDto>();
		var standardIds = context.Standards.Select(standard => standard.Id).ToHashSet();
		var divisionById = context.Divisions.ToDictionary(division => division.Id);
		var employeesById = context.Employees.ToDictionary(employee => employee.Id);
		var seenClassDivisions = new HashSet<(Guid ClassId, Guid DivisionId)>();
		var proposedCounts = input.Assignments.GroupBy(assignment => assignment.TeacherId)
			.ToDictionary(group => group.Key, group => group.Select(assignment => assignment.DivisionId).Distinct().Count());

		foreach (var assignment in input.Assignments)
		{
			if (!seenClassDivisions.Add((assignment.ClassId, assignment.DivisionId)))
			{
				issues.Add(new ClassTeacherValidationIssueDto
				{
					Severity = "Critical",
					Code = "DUPLICATE_CLASS_DIVISION",
					ClassId = assignment.ClassId,
					DivisionId = assignment.DivisionId,
					Message = "The same class and division has more than one primary class teacher in this request.",
					SuggestedFix = "Keep only one primary teacher for each class division."
				});
			}

			if (!standardIds.Contains(assignment.ClassId))
			{
				issues.Add(new ClassTeacherValidationIssueDto
				{
					Severity = "Critical",
					Code = "INVALID_CLASS",
					ClassId = assignment.ClassId,
					DivisionId = assignment.DivisionId,
					Message = "One selected class does not belong to the selected organization.",
					SuggestedFix = "Refresh the page and select a class from the current organization."
				});
			}

			if (!divisionById.TryGetValue(assignment.DivisionId, out var division) ||
				division.StandardId != assignment.ClassId)
			{
				issues.Add(new ClassTeacherValidationIssueDto
				{
					Severity = "Critical",
					Code = "INVALID_DIVISION",
					ClassId = assignment.ClassId,
					DivisionId = assignment.DivisionId,
					Message = "One selected division does not belong to the selected class.",
					SuggestedFix = "Refresh the assignment list before saving."
				});
			}

			if (!employeesById.TryGetValue(assignment.TeacherId, out var employee))
			{
				issues.Add(new ClassTeacherValidationIssueDto
				{
					Severity = "Critical",
					Code = "TEACHER_NOT_FOUND",
					ClassId = assignment.ClassId,
					DivisionId = assignment.DivisionId,
					TeacherId = assignment.TeacherId,
					Message = "One selected teacher could not be found.",
					SuggestedFix = "Choose the teacher again from the searchable list."
				});
				continue;
			}

			var otherAssignments = context.CountOutsideAssignments(employee.Id) + proposedCounts[employee.Id] - 1;
			issues.AddRange(BuildTeacherIssues(employee, context, assignment.ClassId, assignment.DivisionId, otherAssignments));

			if (assignment.EffectiveFrom.HasValue &&
				assignment.EffectiveTo.HasValue &&
				assignment.EffectiveTo.Value.Date < assignment.EffectiveFrom.Value.Date)
			{
				issues.Add(new ClassTeacherValidationIssueDto
				{
					Severity = "Critical",
					Code = "INVALID_EFFECTIVE_DATES",
					ClassId = assignment.ClassId,
					DivisionId = assignment.DivisionId,
					TeacherId = assignment.TeacherId,
					Message = "Effective To date cannot be before Effective From date.",
					SuggestedFix = "Correct the assignment date range."
				});
			}
		}

		if (!input.SaveAsDraft)
		{
			var assignedKeys = input.Assignments
				.Select(assignment => (assignment.ClassId, assignment.DivisionId))
				.ToHashSet();
			foreach (var division in context.Divisions)
			{
				if (!assignedKeys.Contains((division.StandardId, division.Id)))
				{
					var standard = context.Standards.FirstOrDefault(item => item.Id == division.StandardId);
					issues.Add(new ClassTeacherValidationIssueDto
					{
						Severity = "Warning",
						Code = "UNASSIGNED",
						ClassId = division.StandardId,
						DivisionId = division.Id,
						Message = $"{standard?.Name ?? "Class"} {division.Name} does not have a class teacher.",
						SuggestedFix = "Assign a teacher or save as draft until allocation is complete."
					});
				}
			}
		}

		return issues;
	}

	private List<ClassTeacherValidationIssueDto> BuildTeacherIssues(
		TeacherRead employee,
		ClassTeacherAssignmentContext context,
		Guid classId,
		Guid divisionId,
		int? otherAssignments = null
	)
	{
		var issues = new List<ClassTeacherValidationIssueDto>();
		var isActive = employee.EmployeeStatusType == EmployeeStatusType.Active;
		var isTeachingStaff = employee.EmployeeGroup == EmployeeGroupType.Teaching;
		// Exclude the current assignment so a teacher is not flagged for having the
		// assignment that already belongs to this class-division.
		var classTeacherCount = otherAssignments ?? context.CountAssignments(employee.Id, classId, divisionId);

		if (!isActive)
		{
			issues.Add(new ClassTeacherValidationIssueDto
			{
				Severity = "Critical",
				Code = "INACTIVE_TEACHER",
				ClassId = classId,
				DivisionId = divisionId,
				TeacherId = employee.Id,
				Message = $"{employee.EmployeeName} is not active and cannot be assigned as class teacher.",
				SuggestedFix = "Select an active teacher or update the employee status first."
			});
		}

		if (!isTeachingStaff)
		{
			issues.Add(new ClassTeacherValidationIssueDto
			{
				Severity = "Critical",
				Code = "NON_TEACHING_EMPLOYEE",
				ClassId = classId,
				DivisionId = divisionId,
				TeacherId = employee.Id,
				Message = $"{employee.EmployeeName} is not categorized as teaching staff and cannot be assigned as class teacher.",
				SuggestedFix = "Select an active teaching staff member."
			});
		}

		if (classTeacherCount >= MaximumClassTeacherAssignments)
		{
			issues.Add(new ClassTeacherValidationIssueDto
			{
				Severity = "Critical",
				Code = "WORKLOAD_EXCEEDED",
				ClassId = classId,
				DivisionId = divisionId,
				TeacherId = employee.Id,
				Message = $"{employee.EmployeeName} already has {classTeacherCount} class teacher responsibilities.",
				SuggestedFix = $"Choose a teacher below the {MaximumClassTeacherAssignments} class-teacher limit."
			});
		}
		else if (classTeacherCount == MaximumClassTeacherAssignments - 1)
		{
			issues.Add(new ClassTeacherValidationIssueDto
			{
				Severity = "Warning",
				Code = "NEAR_CAPACITY",
				ClassId = classId,
				DivisionId = divisionId,
				TeacherId = employee.Id,
				Message = $"{employee.EmployeeName} is near the class-teacher workload limit.",
				SuggestedFix = "Review workload before confirming."
			});
		}

		return issues;
	}

	private sealed record StandardRead(Guid Id, string Name, int AgeLowerLimit);
	private sealed record DivisionRead(Guid Id, Guid StandardId, string Name, int Strength);
	private sealed record AssignmentRead(Guid StandardId, Guid DivisionId, Guid TeacherId,
		ClassTeacherAssignmentStatus Status, DateTime CreationTime, DateTime? LastModificationTime,
		Guid? CreatorId, Guid? LastModifierId);
	private sealed record TeacherRead(Guid Id, string? FirstName, string? LastName, string EmployeeCode,
		string? Department, EmployeeStatusType? EmployeeStatusType, EmployeeGroupType? EmployeeGroup)
	{
		public string EmployeeName => string.Join(" ", new[] { FirstName, LastName }.Where(name => !string.IsNullOrWhiteSpace(name)));
	}

	private sealed class ClassTeacherAssignmentContext(
		Guid organizationId,
		List<StandardRead> standards,
		List<DivisionRead> divisions,
		List<AssignmentRead> classTeachers,
		List<TeacherRead> employees,
		Dictionary<Guid, int> outsideCounts
	)
	{
		public Guid OrganizationId { get; } = organizationId;
		public List<StandardRead> Standards { get; } = standards;
		public List<DivisionRead> Divisions { get; } = divisions;
		public List<AssignmentRead> ClassTeachers { get; } = classTeachers;
		public List<TeacherRead> Employees { get; } = employees;
		private readonly Dictionary<Guid, int> _counts = classTeachers
			.Select(row => (row.TeacherId, row.StandardId, row.DivisionId)).Distinct()
			.GroupBy(row => row.TeacherId).ToDictionary(group => group.Key, group => group.Count());
		private readonly Dictionary<(Guid TeacherId, Guid StandardId, Guid DivisionId), int> _countsByClass = classTeachers
			.Select(row => (row.TeacherId, row.StandardId, row.DivisionId)).Distinct().ToDictionary(key => key, _ => 1);
		public int CountAssignments(Guid teacherId, Guid? classId, Guid? divisionId) =>
			CountOutsideAssignments(teacherId) + _counts.GetValueOrDefault(teacherId) - (classId.HasValue && divisionId.HasValue
				? _countsByClass.GetValueOrDefault((teacherId, classId.Value, divisionId.Value)) : 0);
		public int CountOutsideAssignments(Guid teacherId) => outsideCounts.GetValueOrDefault(teacherId);
	}
}
