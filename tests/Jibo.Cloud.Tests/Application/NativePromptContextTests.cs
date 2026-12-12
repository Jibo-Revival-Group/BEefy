using Jibo.Cloud.Application.Services;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Tests.Application;

public sealed class NativePromptContextTests
{
    [Fact]
    public void ResolvesLoopOwnerSpeakerAndKnownBirthdateFromRobotRuntime()
    {
        var turn = new TurnContext { Attributes = new Dictionary<string, object?> { ["context"] = """
            {"data":{"runtime":{"location":{"iso":"2026-01-01T12:00:00Z","city":"Boston"},
            "perception":{"speaker":"person"},"dialog":{"referent":"person"},"character":{"emotion":{"name":"JOYFUL"}},
            "loop":{"owner":"person","users":[{"id":"person","firstName":"Amber","phoneticName":"Amber","gender":"female","birthdate":"2000-01-01"}]}}}}
            """ } };
        var values = new Dictionary<string, string>();
        NativePromptContext.Populate(turn, values);
        Assert.Equal("Amber", values["speaker"]);
        Assert.Equal("Amber", values["loop.owner"]);
        Assert.Equal("Amber", values["referent"]);
        Assert.Equal("1", values["loop.count"]);
        // pegasus NLAge: ${speaker.age} is the number, .supplemented adds the unit; the prompts say "old" themselves.
        Assert.Equal("26", values["speaker.age"]);
        Assert.Equal("26 years", values["speaker.age.supplemented"]);
        Assert.Equal("a Capricorn", values["speaker.zodiac.supplemented"]);
        Assert.Equal("Boston", values["location.city"]);
        var context = new LegacyMimConditionEvaluator.Context(null, null, new DateOnly(2026, 1, 1));
        Assert.True(NativePromptContext.Matches("!!loop.owner && !!speaker && (loop.owner.id === speaker.id)", values, context));
        Assert.True(NativePromptContext.Matches("!!referent && referent.gender == 'female'", values, context));
        Assert.False(NativePromptContext.Matches("referent.gender == 'male'", values, context));
    }

    [Fact]
    public void EvaluatesConditionsLikeTheOriginalJavaScript()
    {
        // pegasus evaluated prompt conditions as JavaScript over PromptData (baseskill Slimmer.generatePlay).
        var turn = new TurnContext { Attributes = new Dictionary<string, object?> { ["context"] = """
            {"data":{"runtime":{"location":{"iso":"2026-03-01T12:00:00Z"},
            "loop":{"jibo":{"id":"j","birthdate":"2020-01-01"},"users":[{"id":"a","firstName":"Amber"},{"id":"b","firstName":"Ben"}]}}}}
            """ } };
        var values = new Dictionary<string, string>();
        NativePromptContext.Populate(turn, values);
        var context = new LegacyMimConditionEvaluator.Context(null, null, new DateOnly(2026, 3, 1));
        Assert.True(NativePromptContext.Matches("!!jibo && !jibo.isBirthday", values, context));
        Assert.False(NativePromptContext.Matches("!!jibo && jibo.isBirthday && jibo.age.days.value > 1", values, context));
        Assert.True(NativePromptContext.Matches("jibo.age.value == 6 && jibo.age.days.value > 1", values, context));
        Assert.True(NativePromptContext.Matches("loop.count > 1 && !!loop.list", values, context));
        Assert.False(NativePromptContext.Matches("loop.count == 1", values, context));
        // A property of a missing speaker throws in JavaScript, so the prompt is not valid.
        Assert.False(NativePromptContext.Matches("!speaker.isBirthday", values, context));
        Assert.True(NativePromptContext.Matches("!speaker", values, context));
        Assert.Equal("Amber and Ben", values["loop.list"]);
    }

    [Fact]
    public void LoopMemberNamedInTheSentenceIsTheReferent()
    {
        // pegasus hub SkillRequestHelper.injectDialogContext: nlu loopMemberReferent -> runtime.dialog.referent.
        var turn = new TurnContext { Attributes = new Dictionary<string, object?> { ["context"] = """
            {"runtime":{"location":{"iso":"2017-12-11T16:05:52.585-05:00","countryCode":"US"},"perception":{"speaker":"jane"},"dialog":{"referent":null},
            "character":{"emotion":{"name":"NEUTRAL","valence":0.45}},
            "loop":{"jibo":{"id":"j","birthdate":1495216025271},"users":[{"id":"jane","firstName":"Jane","phoneticName":"Jane","birthdate":444528000000},
            {"id":"elroy","firstName":"Elroy","phoneticName":"Elroy","birthdate":1065139200000}]}}}
            """ } };
        var values = new Dictionary<string, string> { ["loopMemberReferent"] = "elroy" };
        NativePromptContext.Populate(turn, values);
        Assert.Equal("Elroy", values["referent"]);
        Assert.Equal("14 years", values["referent.age.supplemented"]);
        Assert.Equal("Jane", values["speaker"]);
        Assert.Equal("a Taurus", values["jibo.zodiac.supplemented"]);
        var context = new LegacyMimConditionEvaluator.Context(null, null, new DateOnly(2017, 12, 11), Emotion: "NEUTRAL");
        Assert.True(NativePromptContext.Matches("jibo.emotion.valence>0", values, context));
        Assert.True(NativePromptContext.Matches("location.home.isInRegion('US')", values, context));
        Assert.False(NativePromptContext.Matches("location.home.isInRegion('CA')", values, context));
    }
}
