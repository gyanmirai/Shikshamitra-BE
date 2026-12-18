using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportPricingModel_Tests
{
	private static readonly DateOnly InitialDate = new(2027, 1, 1);
	private static readonly DateOnly RevisedDate = new(2027, 2, 1);
	private static readonly DateTime SavedAt = new(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Unlock_And_Relock_Preserve_Prior_Pricing_And_Validate_The_Edit()
	{
		var model = Create(TransportPricingModelType.SchoolFixed, amount: 800m);
		var original = model.GetRateOn(InitialDate);
		var adminId = Guid.NewGuid();
		var editId = Guid.NewGuid();
		model.Unlock(editId, adminId, SavedAt);
		model.IsLocked.ShouldBeFalse();
		model.GetRateOn(InitialDate).ShouldBe(original);
		Should.Throw<BusinessException>(() => model.ScheduleRate(RevisedDate, InitialDate, 900m, null, adminId, SavedAt));
		Should.Throw<BusinessException>(() => model.Relock(Guid.NewGuid(), TransportPricingModelType.StopBased,
			TransportFeeFrequency.Monthly, RevisedDate, InitialDate, null, null, adminId, SavedAt));
		Should.Throw<BusinessException>(() => model.Relock(editId, TransportPricingModelType.StopBased,
			TransportFeeFrequency.Monthly, InitialDate, InitialDate, null, null, adminId, SavedAt));

		model.Relock(editId, TransportPricingModelType.StopBased, TransportFeeFrequency.Monthly,
			RevisedDate, InitialDate, null, null, adminId, SavedAt);

		model.IsLocked.ShouldBeTrue();
		model.GetRateOn(RevisedDate.AddDays(-1)).ShouldBe(original);
		var revised = model.GetRateOn(RevisedDate)!;
		revised.Model.ShouldBe(TransportPricingModelType.StopBased);
		revised.FeePeriod.ShouldBe(TransportFeeFrequency.Monthly);
		revised.EffectiveFrom.ShouldBe(RevisedDate);
	}

	[Fact]
	public void Rate_Revisions_Preserve_Original_Amount_Model_And_Period()
	{
		var model = Create(TransportPricingModelType.SchoolFixed, amount: 800m);
		var revisedBy = Guid.NewGuid();
		var revisedAt = SavedAt.AddDays(1);

		model.ScheduleRate(RevisedDate, InitialDate, 900m, null, revisedBy, revisedAt);

		model.Model.ShouldBe(TransportPricingModelType.SchoolFixed);
		model.FeePeriod.ShouldBe(TransportFeeFrequency.Quarterly);
		model.GetRateOn(InitialDate.AddDays(-1)).ShouldBeNull();
		model.GetRateOn(RevisedDate.AddDays(-1))!.Amount.ShouldBe(800m);
		var revised = model.GetRateOn(RevisedDate)!;
		revised.Amount.ShouldBe(900m);
		revised.SavedBy.ShouldBe(revisedBy);
		revised.SavedAtUtc.ShouldBe(revisedAt);
	}

	[Fact]
	public void Rate_Revisions_Require_A_Later_Future_Date()
	{
		var model = Create(TransportPricingModelType.DistanceBased, ratePerKm: 12.50m);
		model.ScheduleRate(RevisedDate, InitialDate, null, 15m, null, SavedAt);

		Should.Throw<BusinessException>(() =>
			model.ScheduleRate(RevisedDate, InitialDate, null, 20m, null, SavedAt))
			.Code.ShouldBe(TransportPricingModelErrorCodes.RevisionDateRequired);
		Should.Throw<BusinessException>(() =>
			model.ScheduleRate(RevisedDate.AddDays(1), RevisedDate.AddDays(1), null, 20m, null, SavedAt))
			.Code.ShouldBe(TransportPricingModelErrorCodes.RevisionDateRequired);
		model.GetRateOn(InitialDate)!.RatePerKm.ShouldBe(12.50m);
		model.GetRateOn(RevisedDate)!.RatePerKm.ShouldBe(15m);
		model.GetRates().Count.ShouldBe(2);
	}

	[Fact]
	public void Fixed_Amounts_Allow_Zero_And_Require_Two_Decimal_Places_At_Most()
	{
		Create(TransportPricingModelType.SchoolFixed, amount: 0m).GetRateOn(InitialDate)!.Amount.ShouldBe(0m);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.SchoolFixed)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidAmount);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.SchoolFixed, amount: -1m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidAmount);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.SchoolFixed, amount: 100_000_000m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidAmount);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.SchoolFixed, amount: 12.345m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidAmount);
	}

	[Fact]
	public void Distance_Rates_Require_A_Positive_Per_Km_Value()
	{
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.DistanceBased)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidRate);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.DistanceBased, ratePerKm: 0m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidRate);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.DistanceBased, ratePerKm: 3.001m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.InvalidRate);
	}

	[Fact]
	public void Rate_Fields_Must_Belong_To_The_Chosen_Model()
	{
		var model = Create(TransportPricingModelType.StopBased);
		model.GetRateOn(InitialDate)!.Amount.ShouldBeNull();
		model.GetRateOn(InitialDate)!.RatePerKm.ShouldBeNull();
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.StopBased, amount: 700m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.UnexpectedRateFields);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.SchoolFixed, 800m, 15m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.UnexpectedRateFields);
		Should.Throw<BusinessException>(() => Create(TransportPricingModelType.DistanceBased, 800m, 15m)).Code
			.ShouldBe(TransportPricingModelErrorCodes.UnexpectedRateFields);
		Should.Throw<BusinessException>(() =>
			model.ScheduleRate(RevisedDate, InitialDate, null, null, null, SavedAt))
			.Code.ShouldBe(TransportPricingModelErrorCodes.StopBasedRateRevision);
	}

	private static TransportPricingModel Create(TransportPricingModelType type, decimal? amount = null,
		decimal? ratePerKm = null) =>
		new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), type, TransportFeeFrequency.Quarterly,
			InitialDate, amount, ratePerKm, Guid.NewGuid(), SavedAt);
}
