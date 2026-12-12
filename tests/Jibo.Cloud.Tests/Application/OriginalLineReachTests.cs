using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.Content;
using Jibo.Cloud.Infrastructure.Persistence;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Tests.Application;

// Phrases from the original server's own chitchat test suite (pegasus test-manifest.json) that 5x1 answered with a
// generic or 5x1 line although the original had its own (Dec 2026 accuracy pass).
public sealed class OriginalLineReachTests
{
    [Theory]
    [InlineData("do you like aphids", "RI_JBO_Likes_SS_Bug")]                  // semi-specific word lists
    [InlineData("do you love calzones", "RI_JBO_Likes_SS_FoodGeneral")]
    [InlineData("do you like archery", "RI_JBO_Likes_SS_Sport")]
    [InlineData("are you a crane", "RI_JBO_Is_SS_Bird")]
    [InlineData("are you a peregrine falcon", "RI_JBO_Is_SS_Bird")]
    [InlineData("what was your favorite nhl team", "RI_JBO_HasFavoriteHockeyTeam")] // past-tense favorites
    [InlineData("did you have a favorite flower", "RI_JBO_HasFavoriteFlower")]
    [InlineData("do you celebrate your birthday", "RI_JBO_CelebratesJiboBirthday")] // Jibo's birthday, not its date
    [InlineData("what should i do for the tony awards", "RI_USR_WhatShouldDoForTonyAwards")]
    [InlineData("what are you doing for halloween", "RI_JBO_PlansForHalloween")]
    [InlineData("did you have a good christmas", "RI_JBO_HowIsChristmas")]
    [InlineData("why did you ask about our day", "JBO_WhyAskAboutDay")]                 // grammar tag with a stray space
    [InlineData("thank you", "RN_ThanksJibo")]                                          // not a MIM's own listen
    [InlineData("did you like radio station", "RI_JBO_LikesRadioStation")]              // 5x1 quick matchers yield
    [InlineData("how are you celebrating new year", "RI_JBO_PlansForNewYears")]
    [InlineData("how do you spell your name", "RA_JBO_SpellJibo")]
    [InlineData("how do i set up personal report", "SUP_SKILL_PersonalReportHowSetUp")]
    [InlineData("what present do you want for your birthday", "RI_JBO_WhatGiftWantsJiboBirthday")]
    [InlineData("what are you doing next year", "RI_JBO_PlansForFutureTimes")]
    [InlineData("do you want some pretzels", "RI_JBO_Wants_SS_FoodGeneral")]     // "SomeFoodGeneral" named from the lists
    [InlineData("sing happy birthday for me", "RI_JBO_KnowsHappyBirthdaySong")]     // sung without a recognised name
    [InlineData("do you feel ecstatic", "RI_JBO_IsHappy")]                         // `jibo.emotion == "NEUTRAL"` with spaces
    [InlineData("will you be going to the saint patties day parties", "RI_JBO_IsGoingToHolidayParty")] // [pa(dd)|(tt)...]
    [InlineData("where should i shop for christmas", "RI_USR_WhereShouldHolidayShop")] // tie goes to the answered reading
    [InlineData("are you ready for black friday", "JF_ReadyForBlackFriday")]      // gap matchers yield to a specific line
    [InlineData("do you like honey", "RI_JBO_Likes_SS_Condiment")]
    [InlineData("what were you doing yesterday", "JBO_WhatDidYouDo")]             // a named past time
    public async Task OriginalLineAnswers(string transcript, string mim)
    {
        var decision = await Decide(transcript);

        Assert.Equal(mim, decision.SkillPayload is { } payload && payload.TryGetValue("mim_id", out var id) ? id as string : null);
    }

    [Theory]
    [InlineData("when is your birthday", "robot_birthday")]                 // 5x1's own birthday for this robot
    [InlineData("when was your birthday", "robot_birthday")]
    [InlineData("when were you born", "robot_birthday")]
    [InlineData("what are you up to", "robot_what_do_you_like_to_do")]
    [InlineData("how do you spell crepuscular", "spell_word")]                // real spelling
    [InlineData("what is your favorite tv show", "robot_favorite_tv_show")] // Zane's chosen favorite
    [InlineData("it's your birthday", "birthday_celebration")]                // date-aware birthday thanks
    [InlineData("what did you do", "robot_what_did_you_do")]
    [InlineData("what have you been up to", "robot_what_do_you_like_to_do")]
    public async Task FiveByOneFeaturesKeepTheirAnswer(string transcript, string intent)
    {
        Assert.Equal(intent, (await Decide(transcript)).IntentName);
    }

    [Fact]
    public void ListPlaceholderIsNamedFromTheSemiSpecificLists()
    {
        // The grammar tags Zodiac='SomeZodiac'; the original parser's fallback NLU named the sign from the same lists.
        Assert.Equal("Sagittarius", NativeGrammar.Instance.Parse("are you a sagittarius", ["launch"], [])!.Entities["Zodiac"]);
    }

    [Fact]
    public async Task NamedLoopMemberGetsTheLoopMemberLine()
    {
        // pegasus LoopMemberDetector: a loop member named in the sentence becomes loopMemberReferent.
        var turn = new TurnContext
        {
            RawTranscript = "do you know amber", NormalizedTranscript = "do you know amber",
            Attributes = new Dictionary<string, object?> { ["context"] = """
                {"data":{"runtime":{"loop":{"owner":"p1","users":[{"id":"p1","firstName":"Amber","lastName":"Lee","phoneticName":"Amber"}]}}}}
                """ }
        };
        var decision = await Service().BuildDecisionAsync(turn);

        Assert.Equal("USR_WhoIsLoopMember", decision.SkillPayload is { } payload && payload.TryGetValue("mim_id", out var id) ? id as string : null);
        Assert.Contains("Amber", decision.ReplyText);
    }

    [Theory]
    // The robot's runtime context, shaped like the original test fixture (pegasus test-utils mockRuntimeData).
    [InlineData("how old is elroy", "USR_HowOldAmI", "Elroy is 14 years old.")]
    [InlineData("try to guess elroy's age in seconds", "USR_HowOldAmISeconds", null)]
    [InlineData("how old am i", "USR_HowOldAmI", "Jane you're 33 years old.")]
    [InlineData("where are we", "USR_WhatIsCurrentLocation", "boston")]
    [InlineData("are you a gemini", "RI_JBO_Is_SS_Zodiac", "I'm a Taurus. First powered up on May 19.")]
    [InlineData("be giddy", "OI_JBO_ShouldBeHappy", "feeling quite great")]
    public async Task RobotContextFillsTheOriginalLine(string transcript, string mim, string? reply)
    {
        var decision = await Service().BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript, NormalizedTranscript = transcript,
            Attributes = new Dictionary<string, object?> { ["context"] = """
                {"runtime":{"location":{"city":"boston","countryCode":"US","iso":"2017-12-11T16:05:52.585-05:00"},
                "perception":{"speaker":"jane"},"dialog":{"referent":null},"character":{"emotion":{"name":"NEUTRAL","valence":0.45}},
                "loop":{"jibo":{"id":"j","birthdate":1495216025271},"owner":"jane","users":[
                {"id":"jane","firstName":"Jane","lastName":"Jetson","phoneticName":"Jane","birthdate":444528000000},
                {"id":"elroy","firstName":"Elroy","lastName":"Jetson","phoneticName":"Elroy","birthdate":1065139200000}]}}}
                """ }
        });

        Assert.Equal(mim, decision.SkillPayload is { } payload && payload.TryGetValue("mim_id", out var id) ? id as string : null);
        if (reply is not null) Assert.Contains(reply, decision.ReplyText);
    }

    private static JiboInteractionService Service() => new(
        new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
        new FirstItemRandomizer(), new InMemoryPersonalMemoryStore());

    private static Task<JiboInteractionDecision> Decide(string transcript) => new JiboInteractionService(
            new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
            new FirstItemRandomizer(), new InMemoryPersonalMemoryStore())
        .BuildDecisionAsync(new TurnContext { RawTranscript = transcript, NormalizedTranscript = transcript });

    private sealed class FirstItemRandomizer : IJiboRandomizer
    {
        public T Choose<T>(IReadOnlyList<T> items) => items[0];
    }
}
