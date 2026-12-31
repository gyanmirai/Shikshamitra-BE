using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionApplicationNumberingService(IAdmissionApplicationNumberingRepository repository,
	IAdmissionReferenceSequenceRepository legacySequences, IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AcademicYear, Guid> years, IRepository<EducationBoard, Guid> boards, StudentJourneyActorReader actorReader) : ApplicationService, ITransientDependency
{
	public async Task<AdmissionApplicationNumberingDto> GetAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application,
		AdmissionNumberingScope? scope = null, EducationBoardType? boardType = null, Guid? academicYearId = null)
	{
		ValidateKind(kind);
		if (scope.HasValue && !Enum.IsDefined(scope.Value)) throw Invalid("Select a valid numbering scope.");
		var current = await repository.GetCurrentAsync(kind);
		var activeScope = ScopeOf(current);
		var selectedScope = scope ?? activeScope;
		var available = await AvailableBoardsAsync(academicYearId);
		if (selectedScope == AdmissionNumberingScope.BoardWise)
		{
			if (boardType.HasValue && !available.Any(board => board.BoardType == boardType))
				throw Invalid("Select an available board for the academic year.");
			boardType ??= available.Any(board => board.BoardType == current?.BoardType) ? current!.BoardType : available.FirstOrDefault()?.BoardType;
		}
		else if (boardType.HasValue) throw Invalid("Select Board-wise numbering to configure a board.");
		var rule = selectedScope == AdmissionNumberingScope.BoardWise && !boardType.HasValue
			? null : await repository.GetScopeRuleAsync(kind, boardType);
		return Map(rule, current?.Version ?? 0, kind, selectedScope, boardType, activeScope,
			await repository.HasIssuedAsync(kind, boardType), available);
	}

	public async Task<List<AdmissionApplicationNumberingHistoryDto>> GetHistoryAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application)
	{
		ValidateKind(kind);
		var rules = await repository.GetHistoryAsync(kind);
		var names = await actorReader.ReadAsync(rules.Select(rule => rule.CreatorId));
		return rules.Select(rule => new AdmissionApplicationNumberingHistoryDto
		{
			Kind = rule.Kind, Scope = ScopeOf(rule), BoardType = rule.BoardType,
			Version = rule.Version, CreationTime = rule.CreationTime,
			ChangedByName = StudentJourneyActorReader.Name(names, rule.CreatorId) ?? "System",
			Prefix = rule.Prefix, Suffix = rule.Suffix, Separator = rule.Separator,
			YearFormat = rule.YearFormat, ResetPolicy = rule.ResetPolicy,
			Digits = rule.Digits, StartingNumber = rule.StartingNumber
		}).ToList();
	}

	public async Task<AdmissionApplicationNumberingDto> SaveAsync(SaveAdmissionApplicationNumberingDto input)
	{
		ValidateKind(input.Kind);
		if (input.Kind == AdmissionReferenceKind.Inquiry) await repository.LockInquiryModeAsync(shared: false);
		await repository.LockAsync(input.Kind);
		var current = await repository.GetCurrentAsync(input.Kind);
		EnsureVersion(current, input.ExpectedVersion, "saving");
		var scope = await ValidateScopeAsync(input, current);
		var previous = await repository.GetScopeRuleAsync(input.Kind, input.BoardType);
		var issued = await repository.HasIssuedAsync(input.Kind, input.BoardType);
		if (!input.BeginNewSeries && issued && previous != null && (previous.StartingNumber != input.StartingNumber || previous.ResetPolicy != input.ResetPolicy))
			throw new BusinessException(AdmissionNumberingErrorCodes.SequenceLocked, "Starting number and reset policy cannot change after a number is issued.");
		var rule = CreateRule(input, previous, GuidGenerator.Create());
		await repository.InsertRuleAsync(rule);
		return Map(rule, rule.Version, input.Kind, scope, input.BoardType, scope, issued, await AvailableBoardsAsync(input.AcademicYearId));
	}

	public async Task<string> AllocateAsync(Guid admissionCycleId, Guid? boardId = null, AdmissionReferenceKind kind = AdmissionReferenceKind.Application)
	{
		ValidateKind(kind);
		// Legacy inquiries can still use the atomic counter concurrently. Saving a
		// numbering rule waits for those transactions before changing their mode.
		if (kind == AdmissionReferenceKind.Inquiry) await repository.LockInquiryModeAsync(shared: true);
		else await repository.LockAsync(kind);
		var rule = await repository.GetCurrentAsync(kind);
		var calendarYear = Clock.Now.ToUniversalTime().Year;
		if (rule == null)
			return AdmissionReferenceNumber.Format(kind, calendarYear, await legacySequences.IncrementAndGetAsync(calendarYear, kind));
		if (kind == AdmissionReferenceKind.Inquiry) await repository.LockAsync(kind);

		var cycle = await cycles.GetAsync(admissionCycleId);
		var year = await years.GetAsync(cycle.AcademicYearId);
		if (rule.BoardType.HasValue)
		{
			if (!boardId.HasValue) throw Invalid("A board is required for Board-wise numbering.");
			var board = await boards.FindAsync(boardId.Value);
			if (board == null || board.TenantId != CurrentTenant.Id || board.AcademicYearId != year.Id)
				throw Invalid("Select a valid board for this admission period.");
			rule = rule.BoardType == board.Type ? rule : await repository.GetScopeRuleAsync(kind, board.Type) ?? DefaultRule(kind, board.Type);
		}
		var yearText = rule.YearText(calendarYear, year.StartDate.Year, year.EndDate.Year);
		var sequence = await repository.TakeNextAsync(rule, rule.ScopeKey(calendarYear, year.Id), yearText);
		var number = rule.Format(sequence, yearText);
		// Database unique indexes remain the final invariant, including soft-deleted records.
		if (await repository.NumberExistsAsync(number, kind))
			throw Invalid("The generated admission number is already in use. Contact your administrator.");
		return number;
	}

	public async Task<AdmissionApplicationNumberPreviewDto> PreviewAsync(PreviewAdmissionApplicationNumberingDto input)
	{
		ValidateKind(input.Kind);
		await repository.LockAsync(input.Kind);
		var current = await repository.GetCurrentAsync(input.Kind);
		EnsureVersion(current, input.ExpectedVersion, "previewing");
		await ValidateScopeAsync(input, current);
		var previous = await repository.GetScopeRuleAsync(input.Kind, input.BoardType);
		var rule = CreateRule(input, previous, Guid.Empty);
		var calendarYear = Clock.Now.ToUniversalTime().Year;
		AcademicYear? year = null;
		if (input.AcademicYearId.HasValue) year = await years.GetAsync(input.AcademicYearId.Value);
		if (rule.YearFormat == AdmissionNumberYearFormat.AcademicYear && year == null)
			throw Invalid("Select an academic year to preview this format.");
		var yearText = rule.YearText(calendarYear, year?.StartDate.Year ?? calendarYear, year?.EndDate.Year ?? calendarYear + 1);
		var next = await repository.PeekNextAsync(rule, rule.ScopeKey(calendarYear, year?.Id ?? Guid.Empty), yearText);
		return new()
		{
			NextNumber = rule.Format(next, yearText), NextSequence = next,
			StartingNumberUnavailable = await repository.NumberExistsAsync(rule.Format(rule.StartingNumber, yearText), input.Kind)
		};
	}

	private async Task<AdmissionNumberingScope> ValidateScopeAsync(SaveAdmissionApplicationNumberingDto input, AdmissionApplicationNumberingRule? current)
	{
		if (!input.Scope.HasValue && current?.BoardType.HasValue == true)
			throw Invalid("Select a numbering scope before saving or previewing Board-wise settings.");
		var scope = input.Scope ?? AdmissionNumberingScope.SchoolWide;
		if (!Enum.IsDefined(scope) || (scope == AdmissionNumberingScope.BoardWise) != input.BoardType.HasValue)
			throw Invalid("Choose School-wide or select a board for Board-wise numbering.");
		if (input.BoardType.HasValue && (!input.AcademicYearId.HasValue ||
			!(await AvailableBoardsAsync(input.AcademicYearId)).Any(board => board.BoardType == input.BoardType.Value)))
			throw Invalid("Select an available board for the academic year.");
		return scope;
	}

	private async Task<List<AdmissionNumberingBoardDto>> AvailableBoardsAsync(Guid? academicYearId)
	{
		var query = (await boards.GetQueryableAsync()).Where(board => board.TenantId == CurrentTenant.Id);
		if (academicYearId.HasValue) query = query.Where(board => board.AcademicYearId == academicYearId.Value);
		var types = await AsyncExecuter.ToListAsync(query.Select(board => board.Type).Distinct().OrderBy(type => type));
		return types.Select(type => new AdmissionNumberingBoardDto { BoardType = type, Code = type.ToString() }).ToList();
	}

	private AdmissionApplicationNumberingRule CreateRule(SaveAdmissionApplicationNumberingDto input, AdmissionApplicationNumberingRule? previous, Guid id)
	{
		var rule = new AdmissionApplicationNumberingRule(id, CurrentTenant.Id, input.ExpectedVersion + 1,
			input.Prefix, input.Separator, input.Suffix, input.YearFormat, input.ResetPolicy, input.Digits, input.StartingNumber, input.Kind, input.BoardType);
		var series = input.BeginNewSeries ? rule.Version : previous?.GetSeriesVersion() ?? (input.BoardType.HasValue ? 0 : (int?)null);
		if (series.HasValue) rule.SetSeriesVersion(series.Value);
		return rule;
	}

	private AdmissionApplicationNumberingRule DefaultRule(AdmissionReferenceKind kind, EducationBoardType? boardType)
	{
		var prefix = kind == AdmissionReferenceKind.Inquiry ? "INQ" : "APP";
		if (boardType.HasValue) prefix = $"{boardType}-{prefix}";
		var rule = new AdmissionApplicationNumberingRule(Guid.Empty, CurrentTenant.Id, 0, prefix, "-", "",
			AdmissionNumberYearFormat.CalendarYear, AdmissionNumberResetPolicy.CalendarYear, 6, 1, kind, boardType);
		if (boardType.HasValue) rule.SetSeriesVersion(0);
		return rule;
	}

	private AdmissionApplicationNumberingDto Map(AdmissionApplicationNumberingRule? rule, int version, AdmissionReferenceKind kind,
		AdmissionNumberingScope scope, EducationBoardType? boardType, AdmissionNumberingScope activeScope, bool issued, List<AdmissionNumberingBoardDto> available)
	{
		var format = rule ?? DefaultRule(kind, boardType);
		return new()
		{
			ExpectedVersion = version, IsConfigured = rule != null, SequenceLocked = issued,
			Kind = kind, Scope = scope, BoardType = boardType, ActiveScope = activeScope, AvailableBoards = available,
			Prefix = format.Prefix, Separator = format.Separator, Suffix = format.Suffix, YearFormat = format.YearFormat,
			ResetPolicy = format.ResetPolicy, Digits = format.Digits, StartingNumber = format.StartingNumber
		};
	}

	private static AdmissionNumberingScope ScopeOf(AdmissionApplicationNumberingRule? rule) => rule?.BoardType.HasValue == true
		? AdmissionNumberingScope.BoardWise : AdmissionNumberingScope.SchoolWide;

	private static void ValidateKind(AdmissionReferenceKind kind)
	{
		if (kind is not (AdmissionReferenceKind.Inquiry or AdmissionReferenceKind.Application)) throw Invalid("Choose Inquiry or Registration numbering.");
	}

	private static void EnsureVersion(AdmissionApplicationNumberingRule? current, int expected, string operation)
	{
		if ((current?.Version ?? 0) != expected)
			throw new BusinessException(AdmissionNumberingErrorCodes.Changed, $"Numbering settings changed. Close and reopen this dialog before {operation}.");
	}

	private static BusinessException Invalid(string message) => new(AdmissionNumberingErrorCodes.Invalid, message);
}
