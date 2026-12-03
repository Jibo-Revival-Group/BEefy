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
    public async Task OriginalLineAnswers(string transcript, string mim)
    {
        var decision = await Decide(transcript);

        Assert.Equal(mim, decision.SkillPayload is { } payload && payload.TryGetValue("mim_id", out var id) ? id as string : null);
    }

    [Theory]
    [InlineData("when is your birthday", "robot_birthday")]                 // 5x1's own birthday for this robot
    [InlineData("when was your birthday", "robot_birthday")]
    [InlineData("what is your favorite tv show", "robot_favorite_tv_show")] // Zane's chosen favorite
    public async Task FiveByOneFeaturesKeepTheirAnswer(string transcript, string intent)
    {
        Assert.Equal(intent, (await Decide(transcript)).IntentName);
    }

    private static Task<JiboInteractionDecision> Decide(string transcript) => new JiboInteractionService(
            new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
            new FirstItemRandomizer(), new InMemoryPersonalMemoryStore())
        .BuildDecisionAsync(new TurnContext { RawTranscript = transcript, NormalizedTranscript = transcript });

    private sealed class FirstItemRandomizer : IJiboRandomizer
    {
        public T Choose<T>(IReadOnlyList<T> items) => items[0];
    }
}
