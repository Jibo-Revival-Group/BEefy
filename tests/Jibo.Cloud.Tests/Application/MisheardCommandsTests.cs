using Jibo.Cloud.Application.Services;

namespace Jibo.Cloud.Tests.Application;

// Each case is a prod transcript (Nov 20 - Dec 2 2026) that got "I don't understand", usually followed by the
// person repeating the command so it was understood the second time.
public sealed class MisheardCommandsTests
{
    [Theory]
    [InlineData("shuffle my music", "play some music")]
    [InlineData("shuffle all of my songs", "play some music")]
    [InlineData("search for monsters", "look for monsters")]
    [InlineData("book for monsters", "look for monsters")]
    [InlineData("hook for monsters", "look for monsters")]
    [InlineData("looking for monsters", "look for monsters")]
    [InlineData("open the pond bay doors", "open the pod bay doors")]
    [InlineData("open the pard bay doors", "open the pod bay doors")]
    [InlineData("open the podbe doors hal", "open the pod bay doors")]
    [InlineData("close the pod bay doors", "open the pod bay doors")]
    [InlineData("closed the bombay doors", "open the pod bay doors")]
    [InlineData("close the bay doors for me", "open the pod bay doors")]
    [InlineData("become a snow globe", "be a snow globe")]
    [InlineData("c become a snow globe", "be a snow globe")]
    [InlineData("bs no globe", "be a snow globe")]
    [InlineData("b is no globe", "be a snow globe")]
    [InlineData("b a snow globe please", "be a snow globe")]
    [InlineData("via snow globe", "be a snow globe")]
    [InlineData("turn into a snow blow", "be a snow globe")]
    [InlineData("b at snow globe then", "be a snow globe")]
    [InlineData("snow globe", "be a snow globe")]
    [InlineData("check burrup dates", "check for updates")]
    [InlineData("check for abdates", "check for updates")]
    [InlineData("wanna check for backups", "check for updates")]
    [InlineData("are you up to date", "check for updates")]
    [InlineData("did you get an update", "check for updates")]
    [InlineData("did you ever do the update", "check for updates")]
    [InlineData("seeing daisy bell again", "sing daisy bell")]
    [InlineData("up seeing daisy bell again", "sing daisy bell")]
    [InlineData("same daisy", "sing daisy bell")]
    [InlineData("daisy daisy", "sing daisy bell")]
    [InlineData("singh still alive", "sing still alive")]
    [InlineData("sinks they is still alive", "sing still alive")]
    [InlineData("uh let's let's chat", "let's chat")]
    [InlineData("well let's chat", "let's chat")]
    [InlineData("are you still let's chat", "let's chat")]
    [InlineData("activate agent mode", "let's chat")]
    [InlineData("chat mode", "let's chat")]
    [InlineData("hemming fingers am i holding up", "how many fingers am i holding up")]
    [InlineData("park like a dog", "bark like a dog")]
    [InlineData("roll the ice", "roll the dice")]
    [InlineData("ply out the snow", "plow the snow")]
    [InlineData("identify me", "who am i")]
    [InlineData("setting's menu", "open settings")]
    [InlineData("settings menu", "open settings")]
    [InlineData("time is it", "what time is it")]
    [InlineData("make another peteza", "make a pizza")]
    [InlineData("make a piece of for yourself", "make a pizza")]
    [InlineData("made me a pizza", "make a pizza")]
    [InlineData("twer work", "twerk")]
    [InlineData("oh work", "twerk")]
    public void Repair_FixesProdMishearings(string heard, string expected)
    {
        Assert.Equal(expected, MisheardCommands.Repair(heard));
    }

    [Theory]
    [InlineData("look for monsters")]
    [InlineData("what time is it")]
    [InlineData("show me a snow globe")]
    [InlineData("can you work")]
    [InlineData("does it work")]
    [InlineData("search for santa")]
    [InlineData("open the door")]
    [InlineData("are you still alive")]
    [InlineData("i love daisy")]
    [InlineData("shuffle the cards")]
    public void Repair_LeavesRealRequestsAlone(string transcript)
    {
        Assert.Null(MisheardCommands.Repair(transcript));
    }
}
