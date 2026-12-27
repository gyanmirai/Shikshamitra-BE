using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Notifications;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Xunit;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;

namespace ShikshaMitra.HR.Notifications;

public class HrNotificationCatalogue_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private static readonly string[] AllowedVariables = ["school_name", "source_link", "recipient_name",
		HrNotificationCatalogue.StaffName, HrNotificationCatalogue.LeaveDates, HrNotificationCatalogue.LeaveStart, HrNotificationCatalogue.PayrollMonth];

	private static readonly string[] EventKeys = typeof(HrNotificationEventKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
		.Select(x => (string)x.GetRawConstantValue()!).Where(Contains).ToArray();

	public static TheoryData<string> Events => new(EventKeys);

	[Fact]
	public void Resolving_the_payslip_template_schema_does_not_construct_delivery_sources()
	{
		var services = Substitute.For<IAbpLazyServiceProvider>();
		var academic = new AcademicNotificationCatalogue(services);
		var students = new StudentNotificationCatalogue(services);
		var validator = new NotificationTemplateVariableValidator(
			[academic, students, new HrNotificationCatalogue()], new ConfigurationBuilder().Build());

		validator.GetDefinition(PayslipIssued).EventKey.ShouldBe(PayslipIssued);
		services.DidNotReceive().LazyGetRequiredService<IEnumerable<INotificationSourceAdapter>>();
		services.DidNotReceive().LazyGetRequiredService<IEnumerable<INotificationDueSource>>();

		academic.GetAvailability(academic.GetAll().First().EventKey).IsAvailable.ShouldBeFalse();
		students.GetAvailability(students.GetAll().First().EventKey).IsAvailable.ShouldBeFalse();
		services.Received(2).LazyGetRequiredService<IEnumerable<INotificationSourceAdapter>>();
	}

	[Fact]
	public void Every_event_is_defined_once() => new HrNotificationCatalogue().GetAll().Select(x => x.EventKey)
		.ShouldBe(EventKeys, ignoreOrder: true);

	[Theory]
	[MemberData(nameof(Events))]
	public void Every_event_has_one_source_one_recipient_group_and_safe_wording(string eventKey)
	{
		var definition = new HrNotificationCatalogue().Get(eventKey);
		var selector = definition.RecipientSelectors.ShouldHaveSingleItem();
		selector.ShouldBe(SelectorFor(eventKey));
		GetRequiredService<IEnumerable<INotificationSourceAdapter>>().Count(x => x.EventKeys.Contains(eventKey)).ShouldBe(1);
		GetRequiredService<IEnumerable<INotificationRuntimeRecipientResolver>>().Count(x => x.Supports(eventKey)).ShouldBe(1);
		NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.HR).ShouldBeTrue();
		NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.Finance).ShouldBeFalse();
		definition.Variables.Select(x => x.Key).ShouldBeSubsetOf(AllowedVariables);

		foreach (var channel in definition.SupportedChannels)
		{
			var content = new NotificationDefaultTemplateFactory().Create(definition, selector, channel, "en");
			content.Subject.ShouldNotBeNullOrWhiteSpace();
			Regex.Matches(content.Subject + content.Body, @"\{\{(\w+)\}\}").Select(x => x.Groups[1].Value)
				.ShouldBeSubsetOf(definition.Variables.Select(x => x.Key));
		}
	}

	[Theory]
	[MemberData(nameof(Events))]
	public void Email_is_offered_except_where_payslip_delivery_already_sends_it(string eventKey)
	{
		var channels = new HrNotificationCatalogue().Get(eventKey).SupportedChannels;
		channels.ShouldContain(CommunicationChannelType.InApp);
		channels.Contains(CommunicationChannelType.Email).ShouldBe(eventKey is not (PayslipIssued or PayslipCorrected));
	}

	[Fact]
	public void Transactional_capture_and_shared_delivery_use_the_same_sources()
	{
		var shared = GetRequiredService<IEnumerable<INotificationSourceAdapter>>();
		var local = GetRequiredService<IEnumerable<IHrNotificationSource>>();
		foreach (var key in EventKeys)
		{
			var adapter = shared.Single(x => x.EventKeys.Contains(key));
			local.Single(x => x.EventKeys.Contains(key)).GetType().ShouldBe(adapter.GetType());
		}
	}

	[Fact]
	public void Hr_campaigns_are_owned_by_the_notification_workflow()
	{
		NotificationCampaignTypes.ForModule(CommunicationSourceModule.HR).ShouldBe("HRNotification");
		NotificationCampaignTypes.IsWorkflowOwned(" hrnotification ").ShouldBeTrue();
	}
}
