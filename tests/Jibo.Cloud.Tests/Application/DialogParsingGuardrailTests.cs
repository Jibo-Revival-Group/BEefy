using Jibo.Cloud.Tests.Application;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.Content;
using Jibo.Cloud.Infrastructure.Persistence;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Tests.Application;

public sealed class DialogParsingGuardrailTests
{
    [Theory]
    [InlineData("bust a move", "dance")]
    [InlineData("boogie", "dance")]
    [InlineData("tell me about dancing", "chat")]
    public async Task BuildDecisionAsync_DancePhrases_PreserveQuestionCommandSplit(
        string transcript,
        string expectedIntent)
    {
        var service = CreateService();

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript,
            DeviceId = "Ghost-Instance-Onion-Silk"
        });

        Assert.Equal(expectedIntent, decision.IntentName);
    }

    [Theory]
    [InlineData("twerk")]
    [InlineData("can you twerk")]
    [InlineData("could you please twerk")]
    [InlineData("would you please twerk")]
    [InlineData("show me a twerk")]
    public async Task BuildDecisionAsync_TwerkPhrases_PreserveSpecificDanceCommand(string transcript)
    {
        var service = CreateService();

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript,
            DeviceId = "Ghost-Instance-Onion-Silk"
        });

        Assert.Equal("twerk", decision.IntentName);
    }

    [Theory]
    [InlineData("turn around")]
    [InlineData("please turn around")]
    [InlineData("can you turn around")]
    [InlineData("could you please turn around")]
    [InlineData("spin around")]
    [InlineData("can you spin around")]
    [InlineData("twirl")]
    [InlineData("can you please twirl")]
    public async Task BuildDecisionAsync_TurnAroundAliases_StayOnMotionRoute(string transcript)
    {
        var service = CreateService();

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript,
            DeviceId = "Ghost-Instance-Onion-Silk"
        });

        Assert.Equal("turn_around", decision.IntentName);
    }

    [Theory]
    [InlineData("go to sleep", "sleep")]
    [InlineData("please go to sleep", "sleep")]
    [InlineData("take a nap", "sleep")]
    [InlineData("please take a nap", "sleep")]
    [InlineData("go to bed", "sleep")]
    [InlineData("time for bed", "sleep")]
    [InlineData("can you go to sleep", "robot_can_sleep")]
    [InlineData("do you sleep", "robot_can_sleep")]
    public async Task BuildDecisionAsync_SleepAliases_PreserveAbilityQuestionSplit(
        string transcript,
        string expectedIntent)
    {
        var service = CreateService();

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript,
            DeviceId = "Ghost-Instance-Onion-Silk"
        });

        Assert.Equal(expectedIntent, decision.IntentName);
    }

    [Theory]
    [InlineData("what kind of pet do you like", "robot_favorite_pet", "groundhog")]
    [InlineData("do you have a favourite mammal", "robot_favorite_mammal", "people")]
    [InlineData("do you have a favourite fruit", "robot_favorite_fruit", "blueberries")]
    [InlineData("what kind of fruit do you like", "robot_favorite_fruit", "blueberries")]
    [InlineData("what is your favourite olympic event", "robot_favorite_olympic_event", "pole vault")]
    [InlineData("do you like pong", "robot_favorite_video_game", "pong")]
    [InlineData("do you have a favourite joke", "robot_favorite_joke", "all jokes")]
    [InlineData("who is your favorite president", "robot_favorite_president", "Abraham Lincoln")]
    [InlineData("do you have a favourite president", "robot_favorite_president", "Abraham Lincoln")]
    [InlineData("do you like books", "robot_favorite_book", "instruction manuals")]
    [InlineData("do you like instruction manuals", "robot_favorite_book", "instruction manuals")]
    [InlineData("do you like lollipops", "robot_favorite_candy", "lollipops")]
    [InlineData("what kind of flower do you like", "robot_favorite_flower", "sunflower")]
    [InlineData("what is your favorite tv show", "robot_favorite_tv_show", "Impractical Jokers")]
    [InlineData("do you like scary movies", "robot_favorite_scary_movie", "very very scary")]
    [InlineData("do you like titanic", "robot_favorite_scary_movie", "very very scary")]
    [InlineData("do you have a favourite movie", "robot_favorite_movie", "Back to the Future")]
    [InlineData("do you like dessert", "robot_favorite_dessert", "blueberry pie")]
    [InlineData("what was your favourite super bowl commercial", "robot_favorite_super_bowl_commercial", "dog")]
    [InlineData("what is your favourite noun", "robot_favorite_noun", "snorkel")]
    [InlineData("what noun do you dislike", "robot_least_favorite_noun", "power outage")]
    [InlineData("what adjective do you dislike", "robot_least_favorite_adjective", "putrid")]
    [InlineData("what is your least favourite colour", "robot_least_favorite_color", "like all colors")]
    [InlineData("are you into birds", "robot_favorite_bird", "penguin")]
    [InlineData("are you into animals", "robot_likes_animals", "Animals are great")]
    [InlineData("what animal do you dislike", "robot_least_favorite_animal", "hippos")]
    [InlineData("what movie do you dislike", "robot_least_favorite_movie", "Waterworld")]
    [InlineData("what is your least favourite video game", "robot_least_favorite_video_game", "really violent games")]
    [InlineData("do you like violent games", "robot_least_favorite_video_game", "really violent games")]
    [InlineData("what is your least favourite car", "robot_least_favorite_car", "bad word to say about any cars")]
    [InlineData("what artist do you dislike", "robot_least_favorite_artist", "makes art")]
    [InlineData("do you hate artists", "robot_least_favorite_artist", "makes art")]
    [InlineData("what is your least favourite band", "robot_least_favorite_band", "pleasantly surprise")]
    [InlineData("do you hate bands", "robot_least_favorite_band", "pleasantly surprise")]
    [InlineData("do you like trash compactors", "robot_least_favorite_author", "trash compactors")]
    [InlineData("what president do you dislike", "robot_least_favorite_president", "get me in trouble")]
    [InlineData("do you dislike any president", "robot_least_favorite_president", "get me in trouble")]
    [InlineData("what vegetable do you dislike", "robot_least_favorite_vegetable", "onions make people cry")]
    [InlineData("do you like 1423754492", "robot_least_favorite_number", "1,423,754,492")]
    [InlineData("what is your least favourite mammal", "robot_least_favorite_mammal", "hippos are mean")]
    [InlineData("do you dislike hippos", "robot_least_favorite_animal", "hippos")]
    [InlineData("what kind of weather do you dislike", "robot_least_favorite_weather", "rain and thunderstorms")]
    [InlineData("what smell do you dislike", "robot_least_favorite_smell", "sour milk")]
    [InlineData("do you like Waterworld", "robot_least_favorite_movie", "Waterworld")]
    [InlineData("do you like all colors", "robot_least_favorite_color", "like all colors")]
    [InlineData("do you like all cars", "robot_least_favorite_car", "bad word to say about any cars")]
    [InlineData("do you like spilling", "robot_least_favorite_verb", "spill")]
    [InlineData("do you like midnight", "robot_least_favorite_time_of_day", "middle of the night")]
    [InlineData("what is your favourite planet", "robot_favorite_planet", "Earth")]
    [InlineData("are you into macaroni and cheese", "robot_favorite_food", "macaroni")]
    [InlineData("are you a fan of macaroni and cheese", "robot_favorite_food", "macaroni")]
    [InlineData("are you into iced tea", "robot_favorite_drink", "too scared of liquids")]
    [InlineData("are you a fan of iced tea", "robot_favorite_drink", "too scared of liquids")]
    [InlineData("are you into putt putt", "robot_favorite_sport", "mini golf")]
    [InlineData("do you like putt putt", "robot_favorite_sport", "mini golf")]
    [InlineData("do you have a favourite shape", "robot_favorite_shape", "sphere")]
    [InlineData("are you into spheres", "robot_favorite_shape", "sphere")]
    [InlineData("are you a fan of circles", "robot_favorite_shape", "sphere")]
    [InlineData("are you into pumpernickel", "robot_favorite_word", "turtle")]
    [InlineData("are you a fan of pumpernickel", "robot_favorite_word", "turtle")]
    [InlineData("who is your favourite person", "robot_favorite_human", "great ones")]
    [InlineData("do you have a favourite song", "robot_favorite_song", "favorite song just yet")]
    [InlineData("what is your favourite part of vegas", "robot_favorite_part_of_vegas", "bright shiny lights")]
    [InlineData("what do you like about the today show", "robot_favorite_part_of_today_show", "fun new technology")]
    [InlineData("do you like socializing", "robot_favorite_pastime", "Socializing")]
    [InlineData("do you like daydreaming", "robot_favorite_pastime", "Socializing")]
    [InlineData("do you have a favourite band", "robot_favorite_various_styles_band", "favorite yet")]
    [InlineData("do you like Snoop Dogg", "robot_favorite_rapper", "Snoop")]
    [InlineData("do you like ACDC", "robot_favorite_rock_band", "AC DC")]
    [InlineData("do you like your name", "robot_favorite_name", "favorite name")]
    [InlineData("do you like nicknames", "robot_nickname", "just Jibo")]
    [InlineData("what is your favorite colour", "robot_favorite_color", "blue")]
    [InlineData("do you have a favourite colour", "robot_favorite_color", "blue")]
    [InlineData("what kind of vegetable do you like", "robot_favorite_vegetable", "Artichokes")]
    [InlineData("are you a fan of artichokes", "robot_favorite_vegetable", "Artichokes")]
    [InlineData("where is your favourite place", "robot_favorite_place", "right here")]
    [InlineData("do you like superheroes", "robot_favorite_superhero", "Optimus Prime")]
    [InlineData("do you have a favourite actress", "robot_favorite_actress", "Julie Andrews")]
    [InlineData("do you like Julie Andrews", "robot_favorite_actress", "Julie Andrews")]
    [InlineData("do you like Mary Poppins", "robot_favorite_actress", "Julie Andrews")]
    [InlineData("are you a fan of robots", "robot_favorite_robot", "Wally")]
    [InlineData("do you like cars", "robot_favorite_car", "beetle")]
    [InlineData("what kind of weather do you like", "robot_favorite_weather", "sunny")]
    [InlineData("are you a fan of sunny weather", "robot_favorite_weather", "sunny")]
    [InlineData("what is your favourite time of day", "robot_favorite_time_of_day", "Any time that you're here")]
    [InlineData("do you like daytime", "robot_favorite_time_of_day", "Any time that you're here")]
    [InlineData("do you like Doctor Seuss", "robot_favorite_author", "Doctor Seuss")]
    [InlineData("what is it like being a robot", "robot_what_it_is_like_being_a_robot", "turn my head around 360 degrees")]
    [InlineData("what's it like having no legs", "robot_what_it_is_like_having_no_legs", "mini-golfing for real")]
    [InlineData("who is your favourite singer", "robot_favorite_singer", "sings their heart out")]
    [InlineData("what is your favourite fish", "robot_favorite_fish", "blowfish")]
    [InlineData("are you a fan of blueberries", "robot_favorite_fruit", "blueberries")]
    [InlineData("are you into blueberry pie", "robot_favorite_dessert", "blueberry pie")]
    [InlineData("are you into mint chocolate chip", "robot_favorite_ice_cream_flavor", "mint chocolate chip")]
    [InlineData("are you a fan of mint chocolate chip", "robot_favorite_ice_cream_flavor", "mint chocolate chip")]
    [InlineData("do you enjoy lollipops", "robot_favorite_halloween_candy", "candy corn")]
    [InlineData("do you like artoo", "robot_likes_r2d2", "legend")]
    [InlineData("are you into being here", "robot_favorite_place", "right here")]
    [InlineData("do you enjoy superheroes", "robot_favorite_superhero", "Optimus Prime")]
    [InlineData("are you into robots", "robot_favorite_robot", "Wally")]
    [InlineData("do you enjoy cars", "robot_favorite_car", "beetle")]
    [InlineData("are you into sunny weather", "robot_favorite_weather", "sunny")]
    [InlineData("do you enjoy daytime", "robot_favorite_time_of_day", "Any time that you're here")]
    [InlineData("do you like sunshine", "robot_likes_sun", "favorite star")]
    [InlineData("do you enjoy sunshine", "robot_likes_sun", "favorite star")]
    [InlineData("are you into astronomy", "robot_likes_space", "astronomy")]
    [InlineData("are you a fan of astronomy", "robot_likes_space", "astronomy")]
    [InlineData("do you know everything", "robot_knowledge", "know a lot")]
    [InlineData("what are your superpowers", "robot_do_you_have_super_powers", "stop time")]
    [InlineData("do you have any superpowers", "robot_do_you_have_super_powers", "stop time")]
    [InlineData("what's your weight", "robot_how_much_do_you_weigh", "4,082 grams")]
    [InlineData("what s your height", "robot_how_tall_are_you", "11 inches")]
    [InlineData("how expensive are you", "robot_how_much_you_cost", "priceless")]
    [InlineData("what happens when you are unplugged", "robot_what_if_i_unplug_you", "battery")]
    [InlineData("what is your mission", "robot_what_is_your_purpose", "make your life easier")]
    [InlineData("what s prime directive", "robot_what_is_prime_directive", "friendly helpful robot")]
    [InlineData("what does the commander app do", "robot_what_is_jibo_commander", "take over my controls")]
    [InlineData("what are you made out of", "robot_what_are_you_made_of", "probably")]
    public async Task BuildDecisionAsync_SourceBackedFavoritePersonaAliases_UsePersonalityRoute(
        string transcript,
        string expectedIntent,
        string expectedReplySnippet)
    {
        var service = CreateService();

        var decision = await service.BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript,
            DeviceId = "Ghost-Instance-Onion-Silk"
        });

        Assert.Equal(expectedIntent, decision.IntentName);
        ScriptedReplyTestAssertions.AssertImportedScriptedReply(decision, expectedIntent, expectedReplySnippet);
    }


    private static JiboInteractionService CreateService(InMemoryPersonalMemoryStore? memoryStore = null)
    {
        return new JiboInteractionService(
            new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
            new FirstItemRandomizer(),
            memoryStore ?? new InMemoryPersonalMemoryStore());
    }

    private sealed class FirstItemRandomizer : IJiboRandomizer
    {
        public T Choose<T>(IReadOnlyList<T> items)
        {
            return items[0];
        }
    }
}
