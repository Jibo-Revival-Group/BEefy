using Jibo.Cloud.Application.Services;

namespace Jibo.Cloud.Tests.Application;

public sealed class WeightedPromptTests
{
    [Fact]
    public void ChooseWeighted_FollowsTheOriginalPromptWeights()
    {
        IJiboRandomizer randomizer = new DefaultJiboRandomizer();
        var rare = Enumerable.Range(0, 4000).Count(_ => randomizer.ChooseWeighted(["often", "rare"], line => line == "rare" ? 0.1 : 3) == "rare");

        Assert.InRange(rare, 40, 260); // 1 in 31, where an even pick gives 2000
    }
}
