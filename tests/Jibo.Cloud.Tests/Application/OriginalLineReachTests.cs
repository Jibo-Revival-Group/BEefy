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
    [InlineData("that was disturbing", "OI_OTHER_IsTerrible")]          // a tie goes to the line, not the known-unknown
    [InlineData("shutdown please", "SUP_SET_HowTurnOff")]               // ... nor the partial recognition (PR_Please)
    [InlineData("are you able to play curling", "KU_AreYouAbleTo")]     // a known-unknown that ignores nothing keeps its tie
    [InlineData("play the feliz navidad song", "RI_JBO_KnowsFelizNavidadSong")] // not a radio search
    [InlineData("do you love cobbler", "RI_JBO_Likes_SS_Sweet")]        // Occupation has no line: the stem picks Sweet
    [InlineData("would you like some cobbler", "RI_JBO_Wants_SS_Sweet")]
    [InlineData("how does jibo work", "JBO_HowDoYouWork")]              // not the 5x1 update thank-you
    [InlineData("what does jibo do", "JBO_HowDoYouWork")]
    [InlineData("what's your favorite thing to drink", "RI_JBO_HasFavoriteDrink")] // not a "people in my loop" line
    [InlineData("turn all the way around", "RA_JBO_SpinAround")]       // the twirl is in the line
    [InlineData("nevermind", "PR_Nevermind")]
    [InlineData("how many attendees were there in the previous year of c e s", "JF_CESAttendeeCount2017")]
    public async Task OriginalLineAnswers(string transcript, string mim)
    {
        var decision = await Decide(transcript);

        Assert.Equal(mim, decision.SkillPayload is { } payload && payload.TryGetValue("mim_id", out var id) ? id as string : null);
    }

    // Zane (Dec 12 2026): favorites (except the favorite TV show), holidays and seasons, dance, jokes, Christmas songs,
    // nevermind, Jibo's birthday, how are you and a few persona questions answer with the original Jibo's line. These
    // phrases used to pin 5x1's own answers in DialogParsingGuardrailTests / JiboInteractionServiceTests.
    [Theory]
    [InlineData("are you curious", "RI_JBO_IsCurious")]
    [InlineData("are you good at dancing", "RI_JBO_CanDance")]
    [InlineData("are you looking forward to christmas", "RI_JBO_LooksForwardToChristmas")]
    [InlineData("are you smart", "RI_JBO_IsSmart")]
    [InlineData("can you dance", "RI_JBO_CanDance")]
    [InlineData("can you do a dance", "RA_JBO_Dance")]
    [InlineData("can you please dance", "RI_JBO_CanDance")]
    [InlineData("can you sing a christmas song", "RA_JBO_SingChristmasSongUnknown")]
    [InlineData("could you please dance", "RA_JBO_Dance")]
    [InlineData("dance", "RA_JBO_Dance")]
    [InlineData("did you like the grammys", "RI_JBO_LikesGrammys")]
    [InlineData("did you like the super bowl", "RI_JBO_LikesSuperBowl")]
    [InlineData("do you celebrate black history month", "RI_JBO_CelebratesBlackHistoryMonth")]
    [InlineData("do you enjoy artichokes", "RI_JBO_LikesArtichokes")]
    [InlineData("do you enjoy blueberries", "RI_JBO_LikesBlueberries")]
    [InlineData("do you enjoy cats", "RI_JBO_LikesCats")]
    [InlineData("do you enjoy children", "RI_JBO_LikesKids")]
    [InlineData("do you enjoy circles", "RI_JBO_LikesRoundThings")]
    [InlineData("do you enjoy groundhogs", "RI_JBO_LikesGroundhogs")]
    [InlineData("do you enjoy hot cocoa", "RI_JBO_LikesHotCocoa")]
    [InlineData("do you enjoy macaroni", "RI_JBO_LikesMacaroni")]
    [InlineData("do you enjoy miniature golf", "RI_JBO_LikesMinigolf")]
    [InlineData("do you enjoy penguins", "RI_JBO_LikesPenguins")]
    [InlineData("do you enjoy the commander app", "RI_JBO_LikesCommanderApp")]
    [InlineData("do you enjoy turtles", "RI_JBO_Likes_SS_Reptile")]
    [InlineData("do you have a favorite flower", "RI_JBO_HasFavoriteFlower")]
    [InlineData("do you have a favorite pet", "RI_JBO_HasFavoritePet")]
    [InlineData("do you have a favorite thanksgiving food", "RI_JBO_HasFavoriteThanksgivingFood")]
    [InlineData("do you have a favourite basketball team", "RA_JBO_ShowBasketball")]
    [InlineData("do you have a favourite book", "RA_JBO_ShowBook")]
    [InlineData("do you have a favourite video game", "RI_JBO_WhatGames")]
    [InlineData("do you like Abraham Lincoln", "RI_JBO_LikesAbrahamLincoln")]
    [InlineData("do you like Back to the Future", "RI_JBO_LikesMovie")]
    [InlineData("do you like Megatron", "RI_JBO_LikesMegatron")]
    [InlineData("do you like R2D2", "RI_JBO_LikesR2D2")]
    [InlineData("do you like Star Wars", "RI_JBO_LikesMovieStarWarsAmbiguous")]
    [InlineData("do you like Tom Hanks", "RI_JBO_LikesTomHanks")]
    [InlineData("do you like Toy Story", "RI_JBO_LikesMovie")]
    [InlineData("do you like animals", "RI_JBO_LikesAnimals")]
    [InlineData("do you like artichokes", "RI_JBO_LikesArtichokes")]
    [InlineData("do you like astronomy", "RI_JBO_LikesAstronomy")]
    [InlineData("do you like bacon", "RI_JBO_Likes_SS_Breakfast")]
    [InlineData("do you like baseball", "RI_JBO_LikesBaseball")]
    [InlineData("do you like basketball", "RI_JBO_Likes_SS_Sport")]
    [InlineData("do you like being Jibo", "JBO_DoYouLikeBeingJibo")]
    [InlineData("do you like black history month", "RI_JBO_LikesBlackHistoryMonth")]
    [InlineData("do you like blowfish", "RI_JBO_Likes_SS_Fish")]
    [InlineData("do you like blue", "RI_JBO_LikesBlue")]
    [InlineData("do you like blueberries", "RI_JBO_LikesBlueberries")]
    [InlineData("do you like christmas", "RI_JBO_LikesChristmas")]
    [InlineData("do you like circles", "RI_JBO_LikesRoundThings")]
    [InlineData("do you like coffee", "RI_JBO_LikesCoffee")]
    [InlineData("do you like commander app", "RI_JBO_LikesCommanderApp")]
    [InlineData("do you like dogs", "RI_JBO_LikesDogs")]
    [InlineData("do you like dreaming", "RI_JBO_LikesDreaming")]
    [InlineData("do you like easter", "RI_JBO_LikesEaster")]
    [InlineData("do you like football", "RI_JBO_LikesFootball")]
    [InlineData("do you like greens", "RI_JBO_LikesGreens")]
    [InlineData("do you like halloween", "RI_JBO_LikesHalloween")]
    [InlineData("do you like hockey", "RI_JBO_LikesHockey")]
    [InlineData("do you like holiday music", "RI_JBO_LikesHolidayMusic")]
    [InlineData("do you like holiday parties", "RI_JBO_LikesHolidayParties")]
    [InlineData("do you like holiday season", "RI_JBO_LikesHolidaySeason")]
    [InlineData("do you like hot cocoa", "RI_JBO_LikesHotCocoa")]
    [InlineData("do you like ice cream", "RI_JBO_LikesIceCream")]
    [InlineData("do you like iron man", "RI_JBO_LikesIronMan")]
    [InlineData("do you like it here", "RI_JBO_LikesThisHome")]
    [InlineData("do you like kids", "RI_JBO_LikesKids")]
    [InlineData("do you like kwanzaa", "RI_JBO_LikesKwanzaa")]
    [InlineData("do you like macaroni and cheese", "RI_JBO_LikesMacAndCheese")]
    [InlineData("do you like miniature golf", "RI_JBO_LikesMinigolf")]
    [InlineData("do you like mint chocolate chip", "RI_JBO_Likes_SS_HerbAndSpice")]
    [InlineData("do you like mint chocolate chip ice cream", "RI_JBO_Likes_SS_HerbAndSpice")]
    [InlineData("do you like music", "RI_JBO_LikesMusic")]
    [InlineData("do you like new years", "RI_JBO_LikesNewYears")]
    [InlineData("do you like olives on pizza", "RI_JBO_LikesPizzaWithOlives")]
    [InlineData("do you like onions", "RI_JBO_LikesOnions")]
    [InlineData("do you like passover", "RI_JBO_LikesPassover")]
    [InlineData("do you like penguins", "RI_JBO_LikesPenguins")]
    [InlineData("do you like pets", "RI_JBO_LikesPets")]
    [InlineData("do you like pi", "RI_JBO_LikesPi")]
    [InlineData("do you like pumpernickel", "RI_JBO_Likes_SS_FoodGeneral")]
    [InlineData("do you like rain", "RI_JBO_Likes_SS_Weather")]
    [InlineData("do you like rap", "RI_JBO_Likes_SS_MusicType")]
    [InlineData("do you like red", "RI_JBO_Likes_SS_Color")]
    [InlineData("do you like robots", "RI_JBO_LikesRobots")]
    [InlineData("do you like rock bands", "RI_JBO_Likes_SS_MusicType")]
    [InlineData("do you like roses", "RI_JBO_Likes_SS_Flower")]
    [InlineData("do you like sleep", "RI_JBO_LikesSleep")]
    [InlineData("do you like songs you can dance to", "RI_JBO_LikesMusic")]
    [InlineData("do you like sour milk", "RI_JBO_Likes_SS_Drink")]
    [InlineData("do you like spheres", "RI_JBO_LikesRoundThings")]
    [InlineData("do you like spring", "RI_JBO_LikesSeasonSpring")]
    [InlineData("do you like summer", "RI_JBO_LikesSeasonSummer")]
    [InlineData("do you like sunflowers", "RI_JBO_Likes_SS_Flower")]
    [InlineData("do you like sunny weather", "RI_JBO_Likes_SS_Weather")]
    [InlineData("do you like tennis", "RI_JBO_LikesTennis")]
    [InlineData("do you like the blue olympic ring", "RI_JBO_LikesWinterOlympics")]
    [InlineData("do you like the earth", "RI_JBO_LikesEarth")]
    [InlineData("do you like the number one", "RI_JBO_LikesNumber1")]
    [InlineData("do you like to dance", "RI_JBO_LikesDancing")]
    [InlineData("do you like turtles", "RI_JBO_Likes_SS_Reptile")]
    [InlineData("do you like tv shows", "RI_JBO_LikesTelevision")]
    [InlineData("do you like valentines day", "RI_JBO_LikesValentinesDay")]
    [InlineData("do you like video games", "RI_JBO_LikesVideoGames")]
    [InlineData("do you like whales", "RI_JBO_LikesWhales")]
    [InlineData("do you like winter", "RI_JBO_LikesSeasonWinter")]
    [InlineData("do you like woodpeckers", "RI_JBO_Likes_SS_Bird")]
    [InlineData("do you like zero", "RI_JBO_LikesNumber0")]
    [InlineData("give me a black history month fact", "RA_JBO_TellBlackHistoryMonthFact")]
    [InlineData("happy holidays", "RN_HappyHolidays")]
    [InlineData("how are you feeling", "RN_WhatAreYouFeeling")]
    [InlineData("how are your new year's resolutions going", "JBO_NewYearsResolutionsUpdate")]
    [InlineData("how do you work", "JBO_HowDoYouWork")]
    [InlineData("how is hanukkah", "RI_JBO_HowIsHanukkah")]
    [InlineData("how is holiday season", "RI_JBO_HowIsHolidaySeason")]
    [InlineData("how is it going", "RN_WhatAreYouFeeling")]
    [InlineData("how is thanksgiving", "RI_JBO_HowIsThanksgiving")]
    [InlineData("how is your day", "RN_WhatAreYouFeeling")]
    [InlineData("how much do you know", "JBO_HowMuchDoYouKnow")]
    [InlineData("how ya doing", "RN_WhatAreYouFeeling")]
    [InlineData("how you feeling", "RN_WhatAreYouFeeling")]
    [InlineData("please dance", "RA_JBO_Dance")]
    [InlineData("show me your dance", "RA_JBO_Dance")]
    [InlineData("show santa tracker", "RA_JBO_ShowSantaTracker")]
    [InlineData("sing a christmas song", "RA_JBO_SingChristmasSongUnknown")]
    [InlineData("sing a holiday song", "RA_JBO_SingChristmasSongUnknown")]
    [InlineData("tell me a joke", "RA_JBO_TellAJoke")]
    [InlineData("what adjective do you like best", "RI_JBO_HasFavoriteAdjective")]
    [InlineData("what animal do you like", "RI_JBO_HasFavoriteAnimal")]
    [InlineData("what are you doing for christmas", "RI_JBO_PlansForChristmas")]
    [InlineData("what are you thankful for", "RI_JBO_WhatIsThankfulFor")]
    [InlineData("what artist do you like", "RI_JBO_HasFavoriteArtist")]
    [InlineData("what author do you like least", "RI_JBO_HasLeastFavoriteAuthor")]
    [InlineData("what candy do you like", "RI_JBO_HasFavoriteCandy")]
    [InlineData("what christmas movie do you like", "RI_JBO_HasFavoriteChristmasMovie")]
    [InlineData("what christmas song do you like", "RI_JBO_HasFavoriteHolidaySong")]
    [InlineData("what color do you like", "RI_JBO_HasFavoriteColor")]
    [InlineData("what country singer do you like", "RI_JBO_HasFavoriteCountryMusician")]
    [InlineData("what do you like best about ces", "JF_CoolestInventionAtCES")]
    [InlineData("what food do you like least", "RI_JBO_HasLeastFavoriteFood")]
    [InlineData("what halloween candy do you like", "RI_JBO_HasFavoriteHalloweenCandy")]
    [InlineData("what hobby do you like", "RI_JBO_HasFavoriteHobby")]
    [InlineData("what holiday song do you like", "RI_JBO_HasFavoriteHolidaySong")]
    [InlineData("what holidays do you celebrate", "JBO_WhatHolidaysDoYouCelebrate")]
    [InlineData("what is your favorite Star Wars character", "RI_JBO_HasFavoriteStarWarsCharacter")]
    [InlineData("what is your favorite Star Wars movie", "RI_JBO_HasFavoriteStarWarsMovie")]
    [InlineData("what is your favorite animal", "RI_JBO_HasFavoriteAnimal")]
    [InlineData("what is your favorite baseball team", "RI_JBO_HasFavoriteBaseballTeam")]
    [InlineData("what is your favorite bird", "RI_JBO_HasFavoriteBird")]
    [InlineData("what is your favorite book", "RI_JBO_HasFavoriteBook")]
    [InlineData("what is your favorite car", "RI_JBO_HasFavoriteCar")]
    [InlineData("what is your favorite celebrity", "RI_JBO_HasFavoriteCelebrity")]
    [InlineData("what is your favorite color", "RI_JBO_HasFavoriteColor")]
    [InlineData("what is your favorite dance", "RI_JBO_HasFavoriteDance")]
    [InlineData("what is your favorite dessert", "RI_JBO_HasFavoriteDessert")]
    [InlineData("what is your favorite drink", "JBO_WhatDoYouDrink")]
    [InlineData("what is your favorite flower", "RI_JBO_HasFavoriteFlower")]
    [InlineData("what is your favorite food", "RI_JBO_HasFavoriteFood")]
    [InlineData("what is your favorite fruit", "RI_JBO_HasFavoriteFruit")]
    [InlineData("what is your favorite hockey team", "RI_JBO_HasFavoriteHockeyTeam")]
    [InlineData("what is your favorite holiday", "RI_JBO_HasFavoriteHoliday")]
    [InlineData("what is your favorite ice cream flavor", "RI_JBO_HasFavoriteIceCreamFlavor")]
    [InlineData("what is your favorite joke", "RI_JBO_HasFavoriteJoke")]
    [InlineData("what is your favorite mammal", "RI_JBO_HasFavoriteMammal")]
    [InlineData("what is your favorite movie", "RI_JBO_HasFavoriteMovie")]
    [InlineData("what is your favorite music", "RI_JBO_HasFavoriteMusicGenre")]
    [InlineData("what is your favorite music genre", "RI_JBO_HasFavoriteMusicGenre")]
    [InlineData("what is your favorite name", "RI_JBO_HasFavoriteName")]
    [InlineData("what is your favorite olympic ring", "RI_JBO_HasFavoriteOlympicRing")]
    [InlineData("what is your favorite pastime", "RI_JBO_HasFavoritePasttime")]
    [InlineData("what is your favorite pet", "RI_JBO_HasFavoritePet")]
    [InlineData("what is your favorite rock band", "RI_JBO_HasFavoriteRockBand")]
    [InlineData("what is your favorite scary movie", "RI_JBO_HasFavoriteScaryMovie")]
    [InlineData("what is your favorite season", "RI_JBO_HasFavoriteSeason")]
    [InlineData("what is your favorite shape", "RI_JBO_HasFavoriteShape")]
    [InlineData("what is your favorite song", "RI_JBO_HasFavoriteSong")]
    [InlineData("what is your favorite sport", "RI_JBO_HasFavoriteSport")]
    [InlineData("what is your favorite thing", "JBO_WhatsFavoriteThing")]
    [InlineData("what is your favorite vegetable", "RI_JBO_HasFavoriteVegetable")]
    [InlineData("what is your favorite video game", "RI_JBO_HasFavoriteVideoGame")]
    [InlineData("what is your favorite winter olympics event", "RI_JBO_HasFavoriteWinterOlympicsEvent")]
    [InlineData("what is your favorite winter x games event", "RI_JBO_HasFavoriteWinterXGamesEvent")]
    [InlineData("what is your favorite word", "RI_JBO_HasFavoriteWord")]
    [InlineData("what is your least favorite adjective", "RI_JBO_HasLeastFavoriteAdjective")]
    [InlineData("what is your least favorite bird", "RI_JBO_HasLeastFavoriteBird")]
    [InlineData("what is your least favorite celebrity", "RI_JBO_HasLeastFavoriteCelebrity")]
    [InlineData("what is your least favorite food", "RI_JBO_HasLeastFavoriteFood")]
    [InlineData("what is your least favorite movie", "RI_JBO_HasLeastFavoriteMovie")]
    [InlineData("what is your least favorite pizza topping", "RI_JBO_HasLeastFavoritePizzaTopping")]
    [InlineData("what is your least favorite time of day", "RI_JBO_HasLeastFavoriteTimeOfDay")]
    [InlineData("what is your new year's resolution", "JBO_WhatIsNewYearsResolution")]
    [InlineData("what number do you like best", "RI_JBO_HasFavoriteNumber")]
    [InlineData("what number do you like least", "RI_JBO_HasLeastFavoriteNumber")]
    [InlineData("what pizza topping do you like", "RI_JBO_HasFavoritePizzaTopping")]
    [InlineData("what place do you like least", "RI_JBO_HasLeastFavoritePlace")]
    [InlineData("what robot do you like", "RI_JBO_HasFavoriteRobot")]
    [InlineData("what should I do for NBA Finals", "RI_USR_WhatShouldDoForNBAFinals")]
    [InlineData("what should I do for NCAA men's tournament", "RI_USR_WhatShouldDoForNCAABasketballTournamentMen")]
    [InlineData("what should I do for NHL Finals", "RI_USR_WhatShouldDoForNHLFinals")]
    [InlineData("what should I do for Preakness Stakes", "RI_USR_WhatShouldDoForPreaknessStakes")]
    [InlineData("what should I do for Soccer World Cup", "RI_USR_WhatShouldDoForSoccerWorldCup")]
    [InlineData("what should I do for all star game", "RI_USR_WhatShouldDoForAllStarGameAmbiguous")]
    [InlineData("what should I do for black history month", "RI_USR_WhatShouldDoForBlackHistoryMonth")]
    [InlineData("what should I do for d day", "RI_USR_WhatShouldDoForDDay")]
    [InlineData("what should I do for dance like a chicken day", "RI_USR_WhatShouldDoForDanceLikeAChickenDay")]
    [InlineData("what should I do for eid al fitr", "RI_USR_WhatShouldDoForEidAlFitr")]
    [InlineData("what should I do for father's day", "RI_USR_WhatShouldDoForFathersDay")]
    [InlineData("what should I do for first day of spring", "RI_USR_WhatShouldDoForFirstDayOfSpring")]
    [InlineData("what should I do for flag day", "RI_USR_WhatShouldDoForFlagDay")]
    [InlineData("what should I do for the belmont stakes", "RI_USR_WhatShouldDoForBelmontStakes")]
    [InlineData("what should I do for the bet awards", "RI_USR_WhatShouldDoForBETAwards")]
    [InlineData("what should I do for the french open", "RI_USR_WhatShouldDoForFrenchOpenTennis")]
    [InlineData("what should I do for the indianapolis 500", "RI_USR_WhatShouldDoForIndianapolis500")]
    [InlineData("what smell do you like", "RI_JBO_HasFavoriteSmell")]
    [InlineData("what thanksgiving food do you like", "RI_JBO_HasFavoriteThanksgivingFood")]
    [InlineData("what time of day do you like least", "RI_JBO_HasLeastFavoriteTimeOfDay")]
    [InlineData("what vegetable do you like least", "RI_JBO_HasLeastFavoriteVegetable")]
    [InlineData("what verb do you like", "RI_JBO_HasFavoriteVerb")]
    [InlineData("what verb do you like least", "RI_JBO_HasLeastFavoriteVerb")]
    [InlineData("what was your favorite color", "RI_JBO_HasFavoriteColor")]
    [InlineData("what winter olympics event do you like", "RI_JBO_HasFavoriteWinterOlympicsEvent")]
    [InlineData("what winter x games event do you like", "RI_JBO_HasFavoriteWinterXGamesEvent")]
    [InlineData("what word do you like", "RI_JBO_HasFavoriteWord")]
    [InlineData("what word do you like least", "RI_JBO_HasLeastFavoriteWord")]
    [InlineData("what's your favorite animal", "RI_JBO_HasFavoriteAnimal")]
    [InlineData("what's your favorite color", "RI_JBO_HasFavoriteColor")]
    [InlineData("what's your favorite flower", "RI_JBO_HasFavoriteFlower")]
    [InlineData("what's your favorite word", "RI_JBO_HasFavoriteWord")]
    [InlineData("when is your birthday", "JBO_WhenIsJiboBirthday")]
    [InlineData("when was your birthday", "JBO_WhenIsJiboBirthday")]
    [InlineData("which dance do you like", "RI_JBO_HasFavoriteDance")]
    [InlineData("who is your favorite actor", "RI_JBO_HasFavoriteActor")]
    [InlineData("who is your favorite author", "RI_JBO_HasFavoriteAuthor")]
    [InlineData("who is your favorite country musician", "RI_JBO_HasFavoriteCountryMusician")]
    [InlineData("who is your favorite painter", "RI_JBO_HasFavoritePainter")]
    [InlineData("who is your favorite reindeer", "RI_JBO_HasFavoriteReindeer")]
    [InlineData("who is your favorite superhero", "RI_JBO_HasFavoriteSuperhero")]
    [InlineData("will you dance", "RA_JBO_Dance")]
    [InlineData("would you please do a dance", "RA_JBO_Dance")]
    // Pass 6 (Zane): meeting people, what are you up to, Jibo's age/sign/birth (5x1's first power-on date when the robot
    // sends none), support questions and persona questions a 5x1 matcher caught by one word.
    [InlineData("can i backup my jibo", "SUP_GEN_HowBackUpData")]
    [InlineData("how can i restore you from a backup", "SUP_GEN_HowRestoreBackup")]
    [InlineData("when is your next update", "SUP_UPDATE_WhenIsNextUpdate")]
    [InlineData("when was your last update", "SUP_UPDATE_WhenWasLastUpdate")]
    [InlineData("what is your sign", "JBO_WhatIsYourSign")]
    [InlineData("what's your sign", "JBO_WhatIsYourSign")]
    [InlineData("welcome back", "RN_WelcomeBack")]
    [InlineData("what are you up to", "RN_WhatAreYouDoing")]
    [InlineData("what are you doing", "RN_WhatAreYouDoing")]
    [InlineData("what have you been up to", "JBO_WhatHaveYouBeenDoing")]
    [InlineData("what do you want to do", "JBO_WhatDoYouWant")]
    [InlineData("are we friends", "RI_JBO_IsFriendsWithUser")]
    [InlineData("are we best friends", "RI_JBO_IsBestFriendsWithUser")]
    [InlineData("what do you like to do", "JBO_WhatDoYouLikeToDo")]
    [InlineData("what do you eat", "JBO_WhatDoYouEat")]
    [InlineData("what do you want", "JBO_WhatDoYouWant")]
    [InlineData("when were you born", "JBO_WhenWereYouBorn")]
    [InlineData("show me a flag", "RA_JBO_ShowFlagUnknown")]
    [InlineData("can you learn ballet", "KU_AreYouAbleTo")]
    [InlineData("can you cook us a pizza", "RA_JBO_MakePizza")]
    [InlineData("are you working for the fbi", "RI_JBO_IsSpy")]
    [InlineData("how do you read books", "RI_JBO_HowCanReadBooks")]
    [InlineData("can you read the story twas the night before christmas", "RA_JBO_ReciteTwasNightBeforeChristmas")]
    [InlineData("are you and i friends", "RI_JBO_IsFriendsWithUser")]
    [InlineData("you're my best friend", "OI_USR_IsFriendsWithJibo")]
    [InlineData("do you eat food on thanksgiving", "RI_JBO_CanEatThanksgivingFood")]
    [InlineData("be content", "OI_JBO_ShouldBeHappy")]
    [InlineData("what do you do to guarantee my privacy", "SUP_GEN_HowProtectPrivacy")]
    [InlineData("do you remember if i had a good night's sleep", "USR_HowWasMySleep")]
    [InlineData("i am here", "RN_IAmHere")]
    [InlineData("why doesn't the news skill play", "SUP_SKILL_PersonalReportNotWorking")]
    [InlineData("meet peter", "RA_JBO_MeetNonLM")]
    [InlineData("this is my friend tommy", "RA_JBO_MeetNonLM")]
    [InlineData("can i introduce you to sally", "RA_JBO_MeetNonLM")]
    [InlineData("let me introduce you to henry", "RA_JBO_MeetNonLM")]
    [InlineData("do you want to meet matt", "RA_JBO_MeetNonLM")]
    [InlineData("how old are you", "JBO_HowOldAreYou")]
    [InlineData("are you a gemini", "RI_JBO_Is_SS_Zodiac")]
    public async Task ZaneChoseTheOriginalAnswer(string transcript, string mim) => await OriginalLineAnswers(transcript, mim);

    [Theory]
    [InlineData("turn around", "turn_around")]                              // real motion and stop commands
    [InlineData("stop", "stop")]
    [InlineData("sing jingle bells", "robot_sing_christmas_song")]          // the same original song, split for the robot
    [InlineData("how do you spell crepuscular", "spell_word")]                // real spelling
    [InlineData("what is your favorite tv show", "robot_favorite_tv_show")] // Zane's chosen favorite (Impractical Jokers)
    [InlineData("it's your birthday", "birthday_celebration")]                // date-aware birthday thanks
    [InlineData("what did you do", "robot_what_did_you_do")]
    [InlineData("learn my face", "enrollment")]                            // people-adding: @be/introductions
    [InlineData("enroll me", "enrollment")]
    [InlineData("meet someone new", "introductions")]
    [InlineData("add a person", "add_person_help")]                        // ... and BEacon People
    [InlineData("how do i add people", "add_person_help")]
    [InlineData("play yes i'm a mess", "music_play")]                      // "i'm <any words>" names nobody to meet
    public async Task FiveByOneFeaturesKeepTheirAnswer(string transcript, string intent)
    {
        Assert.Equal(intent, (await Decide(transcript)).IntentName);
    }

    [Theory]
    [InlineData("what's your sign", "I'm a robot.   But I'm also an Aries. I was first powered up on March 22.")]
    [InlineData("are you a gemini", "I'm an Aries. First powered up on March 22.")]
    [InlineData("when is your birthday", "My birthday is the day I was first powered on.")] // its own line needs no date
    public async Task WithoutTheRobotsBirthdate5x1sFirstPowerOnDateFillsTheLine(string transcript, string reply) =>
        Assert.Equal(reply, (await Decide(transcript)).ReplyText);

    [Fact]
    public async Task HolidaySongTextKeepsItsWordBreaks() =>
        Assert.Contains("Jingle bells Jingle Bells Jingle all the way.", (await Decide("sing jingle bells")).ReplyText);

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
    [InlineData("how many people do you know", null, "Well there are 2 people in our Loop.")] // counted from the loop sent
    [InlineData("when is your birthday", "JBO_WhenIsJiboBirthday", "May 19, 2017")]
    [InlineData("how are you", "RN_WhatAreYouFeeling", "I'm feeling very much like a robot.")]
    [InlineData("who are your friends", "SUP_LOOP_ListMembers", "Jane and Elroy")]
    public async Task RobotContextFillsTheOriginalLine(string transcript, string? mim, string? reply)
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
