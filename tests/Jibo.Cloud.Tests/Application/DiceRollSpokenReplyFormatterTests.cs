using Jibo.Cloud.Application.Services;

namespace Jibo.Cloud.Tests.Application;

public sealed class DiceRollSpokenReplyFormatterTests
{
    [Fact]
    public void Format_DefaultResult_UsesLandedOn()
    {
        Assert.Equal("It landed on 4.", DiceRollSpokenReplyFormatter.Format(6, 4));
    }

    [Fact]
    public void Format_D20CriticalFailure_UsesSpecialLine()
    {
        Assert.Equal(
            "It landed on a 1. Critical failure!",
            DiceRollSpokenReplyFormatter.Format(20, 1));
    }

    [Fact]
    public void FormatInvalidSides_ReturnsClarification()
    {
        Assert.Equal(
            "I can roll dice with 2 to 100 sides. Try asking me to roll a dice or roll a 20 sided die.",
            DiceRollSpokenReplyFormatter.FormatInvalidSides());
    }
}
