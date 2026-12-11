using System;
using ShikshaMitra.Communication.AnnouncementTypes;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Communication;

public class CommunicationSettingLifecycleTests
{
    [Theory]
    [InlineData(typeof(AnnouncementType))]
    [InlineData(typeof(EventType))]
    [InlineData(typeof(HolidayType))]
    public void Existing_catalogue_entries_expose_the_shared_lifecycle(Type entryType)
    {
        Assert.NotNull(entryType.GetProperty("IsActive"));
        Assert.NotNull(entryType.GetProperty("IsDefault"));
        Assert.NotNull(entryType.GetProperty("HasBeenUsed"));
    }

    [Fact]
    public void Archive_reason_is_optional_and_has_a_trimmed_length_limit()
    {
        Assert.Null(CommunicationSettingRules.ArchiveReason("   "));
        Assert.Equal("No longer offered", CommunicationSettingRules.ArchiveReason("  No longer offered  "));
        var error = Assert.Throws<BusinessException>(() =>
            CommunicationSettingRules.ArchiveReason(new string('x', 501)));
        Assert.Equal("CommunicationSettings:InvalidArchiveReason", error.Code);
    }

    [Fact]
    public void Setting_names_capitalize_words_and_require_only_letters_numbers_and_spaces()
    {
        Assert.Equal("Parent Meeting 2", CommunicationSettingRules.Name("  parent meeting 2  "));
        Assert.Equal("शिक्षा बैठक २", CommunicationSettingRules.Name("शिक्षा बैठक २"));
        Assert.Equal("2Factor API", CommunicationSettingRules.ProviderName("2Factor API"));
        Assert.Throws<BusinessException>(() => CommunicationSettingRules.Name("Ab"));
        Assert.Throws<BusinessException>(() => CommunicationSettingRules.Name("Parent-Meeting"));
        Assert.Throws<BusinessException>(() => CommunicationSettingRules.Name("2nd Meeting"));
        Assert.Throws<BusinessException>(() => CommunicationSettingRules.ProviderName("SMS@Provider"));
    }
}
