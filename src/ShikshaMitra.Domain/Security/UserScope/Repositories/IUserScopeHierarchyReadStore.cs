using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Security.UserScope;

/// <summary>Child projections used only by the full academic access tree.</summary>
public interface IUserScopeHierarchyReadStore
{
	Task<List<ScopeBoardRow>> GetBoardsAsync(Guid[] yearIds, CancellationToken cancellationToken);
	Task<List<ScopeMediumRow>> GetMediumsAsync(Guid[] boardIds, CancellationToken cancellationToken);
	Task<List<ScopeStageRow>> GetStagesAsync(Guid[] mediumIds, CancellationToken cancellationToken);
	Task<List<ScopeStandardRow>> GetStandardsAsync(Guid[] stageIds, CancellationToken cancellationToken);
	Task<List<ScopeDivisionRow>> GetDivisionsAsync(Guid[] standardIds, CancellationToken cancellationToken);
}

public sealed record ScopeBoardRow(Guid Id, Guid AcademicYearId, EducationBoardType Type);
public sealed record ScopeMediumRow(Guid Id, Guid EducationBoardId, string Name);
public sealed record ScopeStageRow(Guid Id, Guid EducationMediumId, string Name, int SortOrder);
public sealed record ScopeStandardRow(Guid Id, Guid EducationMediumStageId, string Name, int SortOrder);
public sealed record ScopeDivisionRow(Guid Id, Guid StandardId, string Name, string RoomNumber, int SortOrder);
