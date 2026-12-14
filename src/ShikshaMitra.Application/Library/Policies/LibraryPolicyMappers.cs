using Riok.Mapperly.Abstractions;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.Library.Policies;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LibraryBorrowingTermsToLibraryBorrowingTermsDtoMapper : MapperBase<LibraryBorrowingTerms, LibraryBorrowingTermsDto>
{
	public override partial LibraryBorrowingTermsDto Map(LibraryBorrowingTerms source);

	public override partial void Map(LibraryBorrowingTerms source, LibraryBorrowingTermsDto destination);
}

public class LibraryBorrowingTermsDtoToLibraryBorrowingTermsMapper : MapperBase<LibraryBorrowingTermsDto, LibraryBorrowingTerms>
{
	public override LibraryBorrowingTerms Map(LibraryBorrowingTermsDto x) => new(x.MaxBooksAtTime,
	x.ReservationLimit, x.LoanDays, (LibraryDayCountingMode)x.DayCountingMode, x.MaxRenewals,
	x.RenewalDays, x.PickupWindowDays, x.MoveDueDateToNextOpenDay, (LibraryDueDateMode)x.DueDateMode);

	public override void Map(LibraryBorrowingTermsDto source, LibraryBorrowingTerms destination)
	{
		SetMaxBooksAtTime(destination, source.MaxBooksAtTime);
		SetReservationLimit(destination, source.ReservationLimit);
		SetLoanDays(destination, source.LoanDays);
		SetDayCountingMode(destination, (global::ShikshaMitra.Library.Policies.LibraryDayCountingMode)source.DayCountingMode);
		SetMaxRenewals(destination, source.MaxRenewals);
		SetRenewalDays(destination, source.RenewalDays);
		SetPickupWindowDays(destination, source.PickupWindowDays);
		SetMoveDueDateToNextOpenDay(destination, source.MoveDueDateToNextOpenDay);
		SetDueDateMode(destination, (global::ShikshaMitra.Library.Policies.LibraryDueDateMode)source.DueDateMode);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MaxBooksAtTime")]
	private static extern void SetMaxBooksAtTime(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ReservationLimit")]
	private static extern void SetReservationLimit(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_LoanDays")]
	private static extern void SetLoanDays(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DayCountingMode")]
	private static extern void SetDayCountingMode(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, global::ShikshaMitra.Library.Policies.LibraryDayCountingMode value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MaxRenewals")]
	private static extern void SetMaxRenewals(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_RenewalDays")]
	private static extern void SetRenewalDays(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_PickupWindowDays")]
	private static extern void SetPickupWindowDays(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MoveDueDateToNextOpenDay")]
	private static extern void SetMoveDueDateToNextOpenDay(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, bool value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DueDateMode")]
	private static extern void SetDueDateMode(global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms destination, global::ShikshaMitra.Library.Policies.LibraryDueDateMode value);
}

public class LibraryBorrowingPolicyDraftRequestToLibraryBorrowingPolicyDefinitionMapper : MapperBase<LibraryBorrowingPolicyDraftRequest, LibraryBorrowingPolicyDefinition>
{
	public override LibraryBorrowingPolicyDefinition Map(LibraryBorrowingPolicyDraftRequest x) => new(
	x.Name, x.Role, x.EffectiveFrom, x.EffectiveTo, x.BookCategoryId, x.SectionId,
	x.EducationMediumStageId, x.StandardId, x.Priority, new LibraryBorrowingTermsDtoToLibraryBorrowingTermsMapper().Map(x.Terms));

	public override void Map(LibraryBorrowingPolicyDraftRequest source, LibraryBorrowingPolicyDefinition destination)
	{
		SetName(destination, source.Name);
		SetRole(destination, source.Role);
		SetEffectiveFrom(destination, source.EffectiveFrom);
		SetEffectiveTo(destination, source.EffectiveTo);
		SetBookCategoryId(destination, source.BookCategoryId);
		SetSectionId(destination, source.SectionId);
		SetEducationMediumStageId(destination, source.EducationMediumStageId);
		SetStandardId(destination, source.StandardId);
		SetPriority(destination, source.Priority);
		SetTerms(destination, source.Terms is { } value ? new LibraryBorrowingTermsDtoToLibraryBorrowingTermsMapper().Map(value) : null);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Role")]
	private static extern void SetRole(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EffectiveFrom")]
	private static extern void SetEffectiveFrom(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, DateOnly value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EffectiveTo")]
	private static extern void SetEffectiveTo(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, DateOnly? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BookCategoryId")]
	private static extern void SetBookCategoryId(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SectionId")]
	private static extern void SetSectionId(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EducationMediumStageId")]
	private static extern void SetEducationMediumStageId(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StandardId")]
	private static extern void SetStandardId(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Priority")]
	private static extern void SetPriority(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Terms")]
	private static extern void SetTerms(global::ShikshaMitra.Library.Policies.LibraryBorrowingPolicyDefinition destination, global::ShikshaMitra.Library.Policies.LibraryBorrowingTerms? value);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LibraryBorrowingPolicyVersionToLibraryBorrowingPolicyVersionDtoMapper : MapperBase<LibraryBorrowingPolicyVersion, LibraryBorrowingPolicyVersionDto>
{
	public override LibraryBorrowingPolicyVersionDto Map(LibraryBorrowingPolicyVersion source) => Create(source);

	[MapPropertyFromSource(nameof(LibraryBorrowingPolicyVersionDto.Terms), Use = nameof(MapTerms))]
	private partial LibraryBorrowingPolicyVersionDto Create(LibraryBorrowingPolicyVersion source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(LibraryBorrowingPolicyVersion source, LibraryBorrowingPolicyVersionDto destination);

	private static LibraryBorrowingTermsDto MapTerms(LibraryBorrowingPolicyVersion source) => source.Terms is { } terms ? new LibraryBorrowingTermsToLibraryBorrowingTermsDtoMapper().Map(terms) : null!;
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class LibraryCalendarClosureToLibraryCalendarClosureDtoMapper : MapperBase<LibraryCalendarClosure, LibraryCalendarClosureDto>
{
	public override partial LibraryCalendarClosureDto Map(LibraryCalendarClosure source);

	public override partial void Map(LibraryCalendarClosure source, LibraryCalendarClosureDto destination);
}

public class LibraryBorrowingPolicyDecisionToLibraryBorrowingPolicySnapshotDtoMapper : MapperBase<LibraryBorrowingPolicyDecision, LibraryBorrowingPolicySnapshotDto>
{
	public override LibraryBorrowingPolicySnapshotDto Map(LibraryBorrowingPolicyDecision x) => new()
{
	PolicyVersionId = x.Policy == null ? null : x.Policy.Id, PolicyId = x.Policy == null ? null : x.Policy.PolicyId,
	Version = x.Policy == null ? null : x.Policy.Version, Role = x.Role, IsLegacyManualDate = x.IsLegacyManualDate,
	EffectiveFrom = x.Policy == null ? null : x.Policy.EffectiveFrom,
	EffectiveTo = x.Policy == null || x.Policy.LastEffectiveDate == System.DateOnly.MaxValue ? null : x.Policy.LastEffectiveDate,
	Terms = new()
	{
		MaxBooksAtTime = x.MaxBooksAtTime, ReservationLimit = x.ReservationLimit,
		DueDateMode = x.Policy == null ? null : (int)x.Policy.Terms.DueDateMode,
		LoanDays = x.Policy == null || x.Policy.Terms.DueDateMode == LibraryDueDateMode.Manual ? null : x.Policy.Terms.LoanDays,
		DayCountingMode = x.Policy == null || x.Policy.Terms.DueDateMode == LibraryDueDateMode.Manual ? null : (int)x.Policy.Terms.DayCountingMode,
		MaxRenewals = x.Policy == null ? null : x.Policy.Terms.MaxRenewals,
		RenewalDays = x.Policy == null || x.Policy.Terms.DueDateMode == LibraryDueDateMode.Manual ? null : x.Policy.Terms.RenewalDays,
		PickupWindowDays = x.Policy == null || x.Policy.Terms.DueDateMode == LibraryDueDateMode.Manual ? null : x.Policy.Terms.PickupWindowDays,
		MoveDueDateToNextOpenDay = x.Policy == null || x.Policy.Terms.DueDateMode == LibraryDueDateMode.Manual ? null : x.Policy.Terms.MoveDueDateToNextOpenDay
	}
};

	public override void Map(LibraryBorrowingPolicyDecision source, LibraryBorrowingPolicySnapshotDto destination) { }
}
