using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using System;
using Volo.Abp;
using System.Linq;

using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Identity;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService
{
	public async Task<ExamListResultDto> GetListAsync(GetExamsInput input)
	{
		if (input.StartDate.HasValue && input.EndDate.HasValue && input.StartDate > input.EndDate)
			throw new UserFriendlyException("StartDate cannot be greater than EndDate.");

		var isDefaultDateRange = !input.StartDate.HasValue && !input.EndDate.HasValue;
		var filterStartDate = input.StartDate?.DateTime;
		var filterEndDate = input.EndDate?.DateTime;
		if (isDefaultDateRange)
		{
			var today = (await GetExamSchoolTimeAsync()).Date;
			var daysFromMonday = ((int)today.DayOfWeek + 6) % 7;
			filterStartDate = today.AddDays(-daysFromMonday);
			filterEndDate = filterStartDate.Value.AddDays(7).AddTicks(-1);
		}
		else
		{
			// Be tolerant of a one-sided range while retaining the explicit bound.
			filterStartDate ??= DateTime.MinValue;
			filterEndDate ??= DateTime.MaxValue;
		}

		var examQuery = await examRepository.WithDetailsAsync();
		var standardQuery = await standardRepository.GetQueryableAsync();
		var stageQuery = await educationMediumStageRepository.GetQueryableAsync();
		var examTypeQuery = await examTypeRepository.GetQueryableAsync();

		var baseQuery = from exam in examQuery
						join standard in standardQuery on exam.StandardId equals standard.Id
						join stage in stageQuery on standard.EducationMediumStageId equals stage.Id
						join examType in examTypeQuery on exam.ExamTypeId equals examType.Id
						where !input.AcademicMediumId.HasValue || stage.EducationMediumId == input.AcademicMediumId.Value
						select new { exam, standard, stage, examType };

		var query = baseQuery;

		if (input.StandardId.HasValue)
		{
			query = query.Where(x => x.exam.StandardId == input.StandardId.Value);
		}

		if (input.DivisionId.HasValue)
		{
			query = query.Where(x => x.exam.ExamDivisions.Any(d => d.DivisionId == input.DivisionId.Value));
		}

		if (input.SubjectId.HasValue)
		{
			query = query.Where(x => x.exam.ExamSubjects.Any(s => s.SubjectId == input.SubjectId.Value));
		}

		if (input.GradeEntryPublishedOnly == true && input.DivisionId.HasValue)
		{
			var workflowQuery = await examMarksWorkflowStateRepository.GetQueryableAsync();
			query = query.Where(x =>
				x.exam.ExamSubjects.Any() &&
				x.exam.ExamSubjects.All(s =>
					workflowQuery.Any(w =>
						w.ExamId == x.exam.Id &&
						w.SubjectId == s.SubjectId &&
						w.DivisionId == input.DivisionId.Value &&
						w.Status == ExamMarksWorkflowStatus.Published
					)
				)
			);
		}

		var utcNow = Clock.Now;
		var institutionNow = ExamScheduleStatusResolver.GetInstitutionNow(utcNow);
		var todayInInstitution = DateTime.SpecifyKind(institutionNow.Date, DateTimeKind.Utc);
		var currentSecond = institutionNow.Hour * 3600 + institutionNow.Minute * 60 + institutionNow.Second;
		var rangeStartDate = DateTime.SpecifyKind(filterStartDate!.Value.Date, DateTimeKind.Utc);
		var rangeStartSecond = filterStartDate.Value.Hour * 3600 + filterStartDate.Value.Minute * 60 + filterStartDate.Value.Second;
		var rangeEndDate = DateTime.SpecifyKind(filterEndDate!.Value, DateTimeKind.Utc);
		var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
		if (!scope.IsAdmin && !scope.HasWildcardAcademicYear)
		{
			var standardIds = await AsyncExecuter.ToListAsync(query.Select(row => row.exam.StandardId).Distinct());
			var primaryTeacherSubjects = await GetCurrentPrimaryTeacherSubjectIdsByStandardAsync(standardIds);
			var permittedIds = query.Where(row =>
				row.exam.ExamDivisions.Any(division => scope.DivisionIds.Contains(division.DivisionId)) ||
				scope.WildcardDivisionStandardIds.Contains(row.exam.StandardId) ||
				(scope.HasWildcardStandard && scope.WildcardStandardMediumStageIds.Contains(row.standard.EducationMediumStageId)) ||
				(scope.HasWildcardMediumStage && scope.WildcardMediumStageMediumIds.Contains(row.stage.EducationMediumId)) ||
				(scope.HasWildcardMedium && scope.MediumIds.Contains(row.stage.EducationMediumId)))
				.Select(row => row.exam.Id);
			foreach (var entry in primaryTeacherSubjects)
			{
				var standardId = entry.Key;
				var subjectIds = entry.Value.ToList();
				permittedIds = permittedIds.Concat(query.Where(row => row.exam.StandardId == standardId &&
					row.exam.ExamSubjects.Any() && row.exam.ExamSubjects.All(subject => subjectIds.Contains(subject.SubjectId)))
					.Select(row => row.exam.Id));
			}
			query = query.Where(row => permittedIds.Contains(row.exam.Id));
		}
		// SQLite cannot compare TimeSpan and rounds sub-millisecond date parts. Read exact
		// schedule keys only near a comparison boundary, then apply their IDs before SQL paging.
		var currentBoundarySeconds = new[] { (currentSecond + 86399) % 86400, currentSecond, (currentSecond + 1) % 86400 };
		var rangeBoundarySeconds = new[] { (rangeStartSecond + 86399) % 86400, rangeStartSecond, (rangeStartSecond + 1) % 86400 };
		var boundaryIds = await AsyncExecuter.ToListAsync(query.Where(row => row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue &&
			((subject.ExamDate.Value.Date == todayInInstitution &&
			  ((subject.StartTime.HasValue && Enumerable.Contains(currentBoundarySeconds, subject.StartTime.Value.Hour * 3600 + subject.StartTime.Value.Minute * 60 + subject.StartTime.Value.Second)) ||
			   (subject.EndTime.HasValue && Enumerable.Contains(currentBoundarySeconds, subject.EndTime.Value.Hour * 3600 + subject.EndTime.Value.Minute * 60 + subject.EndTime.Value.Second)))) ||
			 (subject.ExamDate.Value.Date == rangeStartDate && subject.EndTime.HasValue &&
			  Enumerable.Contains(rangeBoundarySeconds, subject.EndTime.Value.Hour * 3600 + subject.EndTime.Value.Minute * 60 + subject.EndTime.Value.Second)))))
			.Select(row => row.exam.Id));
		var boundaryRows = boundaryIds.Count == 0 ? new List<ExamListBoundaryCandidate>() : await AsyncExecuter.ToListAsync(query
			.Where(row => boundaryIds.Contains(row.exam.Id)).Select(row => new ExamListBoundaryCandidate(row.exam.Id, row.exam.Status,
				row.exam.ExamSubjects.Select(subject => new ExamListSubjectSchedule(subject.SubjectId, subject.ExamDate, subject.StartTime, subject.EndTime)).ToList())));
		var excludedBoundaryIds = new List<Guid>();
		var boundaryStatuses = new Dictionary<Guid, ExamStatus>();
		foreach (var row in boundaryRows)
		{
			var window = GetExamScheduleWindow(row.Subjects);
			if (!IsExamInDateRange(row.Status, window, filterStartDate.Value, filterEndDate.Value, isDefaultDateRange)) excludedBoundaryIds.Add(row.Id);
			else boundaryStatuses[row.Id] = ExamScheduleStatusResolver.Resolve(row.Status, window.StartAt, window.EndAt, utcNow);
		}
		var pendingBoundaryIds = boundaryStatuses.Where(entry => entry.Value == ExamStatus.Pending).Select(entry => entry.Key).ToList();
		var publishedBoundaryIds = boundaryStatuses.Where(entry => entry.Value == ExamStatus.Published).Select(entry => entry.Key).ToList();
		var ongoingBoundaryIds = boundaryStatuses.Where(entry => entry.Value == ExamStatus.Ongoing).Select(entry => entry.Key).ToList();
		var completedBoundaryIds = boundaryStatuses.Where(entry => entry.Value == ExamStatus.Completed).Select(entry => entry.Key).ToList();
		query = query.Where(row => !excludedBoundaryIds.Contains(row.exam.Id) && (boundaryIds.Contains(row.exam.Id) ||
			(!row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue) && (isDefaultDateRange || row.exam.Status == ExamStatus.Pending)) ||
			(row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue && subject.ExamDate.Value.Date <= rangeEndDate) &&
			 row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue &&
				 (subject.ExamDate.Value.Date > rangeStartDate || (subject.ExamDate.Value.Date == rangeStartDate &&
					 (!subject.EndTime.HasValue || (subject.EndTime.Value.Hour * 3600 + subject.EndTime.Value.Minute * 60 + subject.EndTime.Value.Second) >= rangeStartSecond)))))));
		var coarseStatusRows = query.Select(row => new
		{
			Id = row.exam.Id,
			row.exam.CreationTime,
			EffectiveStatus = row.exam.Status == ExamStatus.Pending || !row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue)
				? ExamStatus.Pending
				: row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue &&
					(subject.ExamDate.Value.Date < todayInInstitution || (subject.ExamDate.Value.Date == todayInInstitution &&
					 (!subject.StartTime.HasValue || (subject.StartTime.Value.Hour * 3600 + subject.StartTime.Value.Minute * 60 + subject.StartTime.Value.Second) <= currentSecond)))) &&
				  row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue &&
					(subject.ExamDate.Value.Date > todayInInstitution || (subject.ExamDate.Value.Date == todayInInstitution &&
					 (!subject.EndTime.HasValue || (subject.EndTime.Value.Hour * 3600 + subject.EndTime.Value.Minute * 60 + subject.EndTime.Value.Second) >= currentSecond))))
					? ExamStatus.Ongoing
					: !row.exam.ExamSubjects.Any(subject => subject.ExamDate.HasValue &&
						(subject.ExamDate.Value.Date > todayInInstitution || (subject.ExamDate.Value.Date == todayInInstitution &&
						 (!subject.EndTime.HasValue || (subject.EndTime.Value.Hour * 3600 + subject.EndTime.Value.Minute * 60 + subject.EndTime.Value.Second) >= currentSecond))))
						? ExamStatus.Completed : row.exam.Status
		});
		var rowsWithEffectiveStatus = coarseStatusRows.Select(row => new
		{
			row.Id, row.CreationTime,
			EffectiveStatus = pendingBoundaryIds.Contains(row.Id) ? ExamStatus.Pending :
				publishedBoundaryIds.Contains(row.Id) ? ExamStatus.Published :
				ongoingBoundaryIds.Contains(row.Id) ? ExamStatus.Ongoing :
				completedBoundaryIds.Contains(row.Id) ? ExamStatus.Completed : row.EffectiveStatus
		});
		var counts = await AsyncExecuter.ToListAsync(rowsWithEffectiveStatus.GroupBy(row => row.EffectiveStatus)
			.Select(group => new { Status = group.Key, Count = group.Count() }));
		var statusCounts = counts.ToDictionary(count => count.Status, count => count.Count);
		var pendingCount = statusCounts.GetValueOrDefault(ExamStatus.Pending);
		var publishedCount = statusCounts.GetValueOrDefault(ExamStatus.Published);
		var ongoingCount = statusCounts.GetValueOrDefault(ExamStatus.Ongoing);
		var completedCount = statusCounts.GetValueOrDefault(ExamStatus.Completed);
		var filteredRows = rowsWithEffectiveStatus.Where(row => !input.Status.HasValue || row.EffectiveStatus == input.Status.Value);
		var totalCount = input.Status.HasValue ? statusCounts.GetValueOrDefault(input.Status.Value) : counts.Sum(count => count.Count);
		var selectedPage = await AsyncExecuter.ToListAsync(filteredRows.OrderBy(row => row.CreationTime)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		var pageIds = selectedPage.Select(row => row.Id).ToList();
		// Project setup names instead of entities: Standard and Stage have model auto-includes
		// that otherwise expand a small exam page into the whole academic setup graph.
		var pageDetails = await AsyncExecuter.ToListAsync(query.Where(row => pageIds.Contains(row.exam.Id))
			.Select(row => new { row.exam, StandardName = row.standard.Name, ExamTypeName = row.examType.Name }));
		var detailsById = pageDetails.ToDictionary(row => row.exam.Id);
		var queryResult = selectedPage.Where(row => detailsById.ContainsKey(row.Id)).Select(row => new
		{
			detailsById[row.Id].exam,
			detailsById[row.Id].StandardName,
			detailsById[row.Id].ExamTypeName,
			row.EffectiveStatus
		}).ToList();

		// Fetch Divisions
		var allDivisionIds = queryResult.SelectMany(x => x.exam.ExamDivisions.Select(d => d.DivisionId)).Distinct().ToList();
		var divisions = await AsyncExecuter.ToListAsync((await divisionRepository.GetQueryableAsync())
			.Where(x => allDivisionIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));
		var divisionDict = divisions.ToDictionary(x => x.Id, x => x.Name);

		// Fetch creator names
		var creatorIds = queryResult.Select(x => x.exam.CreatorId).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
		var creatorUsers = await AsyncExecuter.ToListAsync((await identityUserRepository.GetQueryableAsync())
			.Where(x => creatorIds.Contains(x.Id)).Select(x => new { x.Id, x.Name, x.UserName, x.Email }));
		var creatorNameById = creatorUsers.ToDictionary(
			x => x.Id,
			x => !string.IsNullOrWhiteSpace(x.Name) ? x.Name! : !string.IsNullOrWhiteSpace(x.UserName) ? x.UserName! : x.Email ?? "Unknown");

		var listStandardIds = queryResult.Select(x => x.exam.StandardId).Distinct().ToList();
		var listSubjectIds = queryResult
			.SelectMany(x => x.exam.ExamSubjects.Select(subject => subject.SubjectId))
			.Distinct()
			.ToList();
		var electiveGroupByStandardAndSubject = await GetElectiveGroupIdsByStandardAndSubjectAsync(listStandardIds, listSubjectIds);

		var items = queryResult.Select(x =>
		{
			var startDate = GetExamStartDate(x.exam);
			var finalEndAt = GetExamFinalEndAt(x.exam);
			var subjectCount = x.exam.ExamSubjects.Count;
			var roomRequiredSubjects = GetRoomRequiredSubjects(x.exam, electiveGroupByStandardAndSubject);
			var missingRoomAssignmentCount = roomRequiredSubjects
				.SelectMany(subject => x.exam.ExamDivisions.Select(division => new { subject, division }))
				.Count(row => !row.subject.RoomAssignments.Any(assignment => assignment.DivisionId == row.division.DivisionId));

			return new ExamTableItemDto
			{
                ExamId = x.exam.Id,
                ExamName = x.exam.ExamName,
                ExamTypeName = x.ExamTypeName,
                StandardId = x.exam.StandardId,
                StandardName = x.StandardName,
				CreatedBy = x.exam.CreatorId,
				CreatorName = x.exam.CreatorId.HasValue ? creatorNameById.GetValueOrDefault(x.exam.CreatorId.Value) : null,
				Status = x.EffectiveStatus,
				SubjectCount = subjectCount,
				StartDate = startDate,
				EndDate = finalEndAt,
				IsScheduleComplete = IsExamScheduleComplete(x.exam, electiveGroupByStandardAndSubject),
				HasRoomAssignment = roomRequiredSubjects.Count > 0 && missingRoomAssignmentCount == 0,
					MissingRoomAssignmentCount = missingRoomAssignmentCount,
					IssueCount = 0,
					WarningCount = missingRoomAssignmentCount,
				LastUpdatedAt = x.exam.LastModificationTime ?? x.exam.CreationTime,
				Divisions = x.exam.ExamDivisions.Select(d => divisionDict.GetValueOrDefault(d.DivisionId) ?? string.Empty).OrderBy(name => name).ToList()
			};
		}).ToList();

		return new ExamListResultDto
		{
			TotalCount = totalCount,
			Items = items,
			PendingCount = pendingCount,
			PublishedCount = publishedCount,
			OngoingCount = ongoingCount,
			CompletedCount = completedCount
		};
	}
}
