using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.Content;
using Jibo.Cloud.Infrastructure.Holidays;
using Jibo.Cloud.Infrastructure.Persistence;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Tests.Application;

public sealed class CountdownInteractionServiceTests
{
    [Fact]
    public async Task BuildDecisionAsync_Christmas_ReturnsDayCountFromReferenceDate()
    {
        var service = CreateService(LoadCatalog());

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = "hey jibo how long until christmas",
            NormalizedTranscript = "hey jibo how long until christmas",
            Attributes = new Dictionary<string, object?>
            {
                ["context"] = """{"runtime":{"location":{"iso":"2026-07-12T12:00:00-04:00"}}}"""
            }
        });

        Assert.Equal("countdown", decision.IntentName);
        Assert.Equal("Christmas isn't until December 25th. You still have a while to wait.", decision.ReplyText);
    }

    [Theory]
    [InlineData("how many days until christmas")]
    [InlineData("how long till christmas")]
    [InlineData("when is christmas")]
    [InlineData("how many days is it until christmas")]
    [InlineData("how many more days until christmas")]
    [InlineData("how many days are left till christmas")]
    public async Task BuildDecisionAsync_Holiday_IsAnsweredTheOriginalWay(string transcript)
    {
        var service = CreateService(LoadCatalog());
        Task<JiboInteractionDecision> Ask(string? release, string beta) => service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript, NormalizedTranscript = transcript, FirmwareVersion = release,
            Attributes = new Dictionary<string, object?>
            {
                ["context"] = "{\"runtime\":{" + beta + "\"location\":{\"iso\":\"2026-12-24T12:00:00-05:00\"}}}"
            }
        });

        // The clock skill's dates end in 2019 up to 3.2.2: the server says that skill's lines, with their animations.
        var old = await Ask("3.2.2", "");
        Assert.Equal("It's tomorrow! Christmas is just a day away.", old.ReplyText);
        Assert.Contains("<anim name='Happy_02'", old.SkillPayload!["esml"]!.ToString());

        foreach (var decision in new[] { await Ask("3.2.3", ""), await Ask("3.2.2", "\"beta\":true,") })
        {
            Assert.Equal(("whenIsHoliday", "@be/clock"), (decision.IntentName, decision.SkillName));
            Assert.Equal("christmas", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(decision.SkillPayload!["nluEntities"])["holiday"]);
        }
    }

    [Theory]
    [InlineData("when is christmas eve")]
    [InlineData("how long until christmas eve")]
    public async Task BuildDecisionAsync_ChristmasEve_IsToday(string transcript)
    {
        var decision = await CreateService(LoadCatalog()).BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript, NormalizedTranscript = transcript, FirmwareVersion = "3.2.2",
            Attributes = new Dictionary<string, object?>
            {
                ["context"] = """{"runtime":{"location":{"iso":"2026-12-24T12:00:00-05:00"}}}"""
            }
        });
        Assert.Equal("It's today! Today is Christmas Eve.", decision.ReplyText);
    }

    [Fact]
    public async Task BuildDecisionAsync_HeyJiboWhileAnAnswerIsOpen_StillReachesTheOriginalGrammar()
    {
        var decision = await CreateService(LoadCatalog()).BuildDecisionAsync(new TurnContext
        {
            RawTranscript = "when is christmas eve", NormalizedTranscript = "when is christmas eve", FirmwareVersion = "3.2.2",
            Attributes = new Dictionary<string, object?>
            {
                ["listenHotphrase"] = true,
                ["context"] = """{"skill":{"id":"@be/nimbus"},"runtime":{"location":{"iso":"2026-12-24T12:00:00-05:00"}}}"""
            }
        });
        Assert.Equal("countdown", decision.IntentName);
    }

    [Fact]
    public void HolidayLines_SayTheDateLikeTheClockSkill()
    {
        var today = new DateOnly(2026, 12, 24);
        string First(DateOnly date) => CountdownSpokenReplyFormatter.HolidayLines("Epiphany", today, date)[0];
        Assert.Contains("It's on Wednesday.", First(today.AddDays(6)));
        Assert.Contains("It's December 31st.", First(today.AddDays(7)));
        Assert.Contains("It's January 6th 2027.", First(today.AddDays(13)));
        Assert.Contains("until December 23rd 2027.", First(today.AddDays(364)));
    }

    [Fact]
    public async Task BuildDecisionAsync_Monday_ReturnsDaysUntilNextMonday()
    {
        var service = CreateService(LoadCatalog());

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = "how long until monday",
            NormalizedTranscript = "how long until monday",
            Attributes = new Dictionary<string, object?>
            {
                ["context"] = """{"runtime":{"location":{"iso":"2026-07-12T12:00:00-04:00"}}}"""
            }
        });

        Assert.Equal("countdown", decision.IntentName);
        Assert.Equal("Monday is in 1 day.", decision.ReplyText);
    }

    [Fact]
    public async Task BuildDecisionAsync_AprilNinth_ReturnsDaysUntilDate()
    {
        var service = CreateService(LoadCatalog());

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = "how long until april ninth",
            NormalizedTranscript = "how long until april ninth",
            Attributes = new Dictionary<string, object?>
            {
                ["context"] = """{"runtime":{"location":{"iso":"2026-07-12T12:00:00-04:00"}}}"""
            }
        });

        Assert.Equal("countdown", decision.IntentName);
        Assert.Equal("April 9 is in 271 days.", decision.ReplyText);
    }

    [Fact]
    public async Task BuildDecisionAsync_UnknownTarget_ReturnsClarification()
    {
        var service = CreateService(LoadCatalog());

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = "how long until something unknown",
            NormalizedTranscript = "how long until something unknown"
        });

        Assert.Equal("countdown", decision.IntentName);
        Assert.Equal(
            "I didn't catch what you're asking about. Try asking how long until Christmas.",
            decision.ReplyText);
    }

    private static IHolidayCountdownCatalog LoadCatalog()
    {
        var catalogPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "..",
            "src",
            "Jibo.Cloud",
            "dotnet",
            "src",
            "Jibo.Cloud.Infrastructure",
            "Content",
            "HolidayCountdownCatalog.json"));
        return new HolidayCountdownCatalogLoader().LoadFromFile(catalogPath);
    }

    private static JiboInteractionService CreateService(IHolidayCountdownCatalog catalog)
    {
        return new JiboInteractionService(
            new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
            new FirstItemRandomizer(),
            new InMemoryPersonalMemoryStore(),
            holidayCountdownCatalog: catalog);
    }

    private sealed class FirstItemRandomizer : IJiboRandomizer
    {
        public T Choose<T>(IReadOnlyList<T> items) => items[0];
    }
}
