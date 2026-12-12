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
        Assert.Equal("26 years old", values["speaker.age"]);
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
    }
}
