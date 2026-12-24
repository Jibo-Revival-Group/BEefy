using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    // A team question needs a game word; "play ..." stays music ("play kings of leon").
    private static readonly Regex SportsQuestion = new(
        @"^(?!(?:please )?(?:play|put on|shuffle|open|launch|start)\b).*\b(?:play|plays|playing|played|game|games|score|scores|win|wins|won|winning|lose|lost|losing|beat|beating|how (?:did|are|is) .+ do(?:ing)?)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // "sing Daisy Bell", "can you sing daisy daisy", "sing a bicycle built for two" (a sing request naming the song).
    private static readonly Regex DaisyBellRequest = new(
        @"\bsing\b.*\b(?:daisy|bicycle built for two)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // "show me a picture of a golden retriever", "can you show us a photo of the eiffel tower please".
    private static readonly Regex PictureRequest = new(
        @"^(?:hey jibo,?\s+)?(?:(?:can|could|would|will) you\s+|please\s+)?show (?:me|us) (?:a |an |some )?(?:picture|photo|photograph|image|pic)s? of (.+?)(?:,?\s+please)?[.?!]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // "show me a train": only when nothing else answered, so "show me a snow globe" keeps its original animation.
    private static readonly Regex ShowMeThing = new(@"^(?:please )?show (?:me|us) (?<subject>an? .+?)(?: please)?[.?!]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // The original gallery grammar took "read my messages" as a request for photos.
    private static readonly Regex MessagesRequest = new(@"^(?:(?:can|could) you )?(?:read|check|show)(?: me)? (?:my|the) (?:text )?messages?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RandomNumberRequest = new(
        @"^(?:(?:can|could) you )?(?:please )?(?:pick|give me|tell me|choose|say) a (?:random )?number(?: (?:between |from )?(?<from>[a-z0-9-]+(?: [a-z0-9-]+)?) (?:and|to|through) (?<to>[a-z0-9-]+(?: [a-z0-9-]+)?))?[.?!]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CookiesAndMilk = new(@"\bcookies?\b.*\bmilk\b|\bmilk\b.*\bcookies?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CookieRecipe = new(@"\b(?:recipe|bake|baking|make|making|calories|how many|nutrition|buy|order|shopping)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SantaCookies = new(@"\b(?:leave|left|leaving|put out|give)\b.*\b(?:santa|saint nick)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Quick matchers that only stand in for chitchat. Real features (clock, weather, calendar, commute, radio play,
    // turning, location, favorites, age, birthday) are not here, so they keep their live answers.
    private static readonly HashSet<string> QuickChitchatIntents = new(StringComparer.Ordinal)
    {
        "joke", "radio_genre", "music_play", "time", "calendar", "weather", "introductions", "hello", "snapshot",
        "robot_identity", "define_word", "robot_can_see", "robot_can_talk", "robot_can_hear", "robot_has_friends",
        "robot_is_friends_with_user", "robot_desire", "radio", "personal_report", "how_are_you",
        "birthday_celebration", "spell_word", "goodbye", "current_location"
    };

    // Zane (Dec 12 2026): these answer like the original Jibo whenever the original grammar has a line for the sentence:
    // favorites, holidays and seasons, dance, spinning, Christmas songs, nevermind, Jibo's birthday, how are you and a
    // few persona questions. The line's own <anim> does the dance or the twirl, as it did on the original.
    private static readonly HashSet<string> OriginalPersonaIntents = new(StringComparer.Ordinal)
    {
        "dance", "dance_question", "robot_can_dance", "stop", "turn_around", "robot_birthday", "robot_sing_christmas_song",
        "robot_knowledge", "robot_can_get_tired", "robot_is_curious", "robot_how_do_you_work", "how_are_you", "robot_identity"
    };

    // Zane (Dec 12 2026, pass 6): these also give way to the original line, known-unknowns included, as the original
    // answered them: meeting people ("meet peter"), what are you up to, Jibo's age and sign, and questions a matcher caught
    // by one word ("are you working for the fbi" is RI_JBO_IsSpy, "can you learn ballet" KU_AreYouAbleTo).
    private static readonly HashSet<string> OriginalAnswerIntents = new(StringComparer.Ordinal)
    {
        "introductions", "robot_what_do_you_like_to_do", "robot_how_old_are_you", "robot_what_is_your_sign", "robot_can_learn",
        "robot_can_read", "robot_can_cook", "robot_can_work", "robot_best_friends", "robot_what_do_you_eat",
        "robot_what_wants_to_do", "robot_job", "good_night", "welcome_back"
    };

    private static bool IsOriginalPersonaIntent(string intent) => OriginalPersonaIntents.Contains(intent)
        || intent.StartsWith("robot_favorite_", StringComparison.Ordinal) || intent.StartsWith("robot_least_favorite_", StringComparison.Ordinal)
        || intent.StartsWith("robot_likes_", StringComparison.Ordinal) || intent.StartsWith("seasonal_", StringComparison.Ordinal);

    private static bool OriginalLineBeatsQuickMatch(string semanticIntent, string lowered)
    {
        var parsed = NativeGrammar.Instance.Parse(lowered, ["launch"], []);
        // A plans or past-activity question about a holiday or another named time ("what did you do for easter", "what were
        // you doing yesterday": JBO_WhatDidYouDo) has its own original line, whichever robot_ matcher caught it; open
        // "what did you do" / "what have you been up to" (RecentPast, Day) stay 5x1's.
        var timeframe = parsed?.Entities.GetValueOrDefault("Timeframe") as string;
        var plansLine = semanticIntent.StartsWith("robot_", StringComparison.Ordinal) && parsed is not null
            && (parsed.Entities.ContainsKey("Holiday") && parsed.Intent is "doesJiboHavePlansForEvent" or "whatDidJiboAction"
                || parsed.Intent == "doesJiboHavePlansForEvent" && timeframe is not (null or "Now")
                || parsed.Intent == "whatDidJiboAction" && timeframe == "Past");
        var persona = IsOriginalPersonaIntent(semanticIntent);
        var always = OriginalAnswerIntents.Contains(semanticIntent);
        // "play yes i'm a mess": the introductions rule takes any words as a name (LOOPMEMBER, GivenName=''); nobody is met.
        if (parsed?.Intent == "enrollment" && parsed.Entities.GetValueOrDefault("GivenName") is "") return false;
        var entry = parsed is null ? null : NativeCommandRegistry.Instance.Resolve(parsed);
        var mim = entry?.Memo.ValueKind == System.Text.Json.JsonValueKind.Object && entry.Memo.TryGetProperty("mim", out var id)
            ? id.GetString() ?? "" : "";
        // A support question about a feature ("why doesn't the news skill play": SUP_SKILL_PersonalReportNotWorking) gets the
        // original help line instead of starting the feature; 5x1's own add-a-person help (BEacon People) stays.
        if (mim.StartsWith("SUP_", StringComparison.Ordinal) && semanticIntent is not ("chat" or "add_person_help") && IsScriptedChitchatMim(entry))
            return true;
        if (!QuickChitchatIntents.Contains(semanticIntent) && !plansLine && !persona && !always
            && semanticIntent is not ("measurement_conversion" or "robot_what_it_is_like_being_a_robot")) return false;
        // A known-unknown (KU_*: "I haven't learned a dislike for that") says less than 5x1's own answer.
        if (persona && mim.StartsWith("KU_", StringComparison.Ordinal)) return false;
        if (persona && (mim == "PR_Nevermind" && semanticIntent == "stop"
                // "how are you doing": the original mood answer (RN_WhatAreYouFeeling) for Jibo's current emotion
                || semanticIntent is "how_are_you" or "robot_identity" && NativeConversationResources.Instance.Files.ContainsKey(
                    "packages/skills/resources/mims/chitchat/emotion-responses/" + mim + ".mim")))
            return true;
        if (!IsScriptedChitchatMim(entry)) return false;
        // CES questions have the original Jibo's own CES facts (JF_*), whichever matcher caught the words.
        if (mim.StartsWith("JF_", StringComparison.Ordinal)) return true;
        if (semanticIntent is "measurement_conversion" or "robot_what_it_is_like_being_a_robot") return false;
        if (always) return mim != "CC_Fallback";
        // Generic catch-alls, real features and songs 5x1 can really play stay 5x1's; so does the favorite TV show.
        if (mim is "CC_Fallback" or "KU_AreYouAbleTo" or "KU_DoYouHaveThing" or "KU_DoYouWantThing" or "KU_DoYouLike"
            or "KU_WhatIsYourFavorite" or "KU_WhoIsYourFavorite" or "RA_JBO_Calendar" or "RA_JBO_Traffic"
            // Real spelling, and the date-aware birthday thanks 5x1 answers itself.
            or "JBO_HowDoYouSpell" or "RN_HappyBirthdayToJibo" or "RI_JBO_HasFavoriteTVShow"
            // 5x1 already plays these same original lines under its own intent names.
            or "RI_JBO_HasFriends" or "RI_JBO_CanSee"
            or "RI_JBO_CanTalk" or "RI_JBO_CanHear"
            || mim.StartsWith("RA_JBO_Sing", StringComparison.Ordinal) && semanticIntent != "robot_sing_christmas_song"
            // 5x1 already sings these original song MIMs, split for the robot's speech length.
            || semanticIntent == "robot_sing_christmas_song" && SingingDecisionBuilder.HolidayMimIds.Contains(mim)) return false;
        return true;
    }

    // Songs @be/daisy-bell sings. Url null = the song built into the skill; otherwise an mp3 it streams, so a new song
    // is a line here plus its mp3 in Jibo.Cloud.Api/wwwroot/songs (served at https://api.5x1.com/songs/) - no OTA.
    // Put more specific patterns first: the first match wins.
    private static readonly (Regex Request, string? Url)[] Songs =
    [
        (DaisyBellRequest, null)
    ];

    private async Task<JiboInteractionDecision> BuildImageSearchDecisionAsync(string subject, CancellationToken cancellationToken)
    {
        var spoken = $"Here's a picture of {subject}.";
        return await imageSearchProvider!.FindAsync(subject, cancellationToken) is { } imageUrl
            ? new JiboInteractionDecision("image_search", spoken, "chitchat-skill",
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    // Spoken with the picture filling the face, on the sports card's display path.
                    ["skillId"] = "report-skill",
                    ["cloudSkill"] = "image",
                    // The picture stays up while Jibo speaks, so a pause keeps it on screen to look at. The robot drops a
                    // trailing break, so a silent "." follows it.
                    ["esml"] = $"<speak><es cat='neutral' filter='!ssa-only, !sfx-only' endNeutral='true'>{EscapeForEsml(spoken)}<break size='5.0'/>.</es></speak>",
                    ["mim_id"] = "ImageSearch",
                    ["prompt_id"] = "ImageSearch_AN_01",
                    ["web_image_url"] = imageUrl
                })
            : new JiboInteractionDecision("image_search", $"Sorry, I couldn't find a picture of {subject}.");
    }

    public async Task<JiboInteractionDecision> BuildDecisionCoreAsync(TurnContext turn,
        CancellationToken cancellationToken = default)
    {
        turn = MisheardCommands.Apply(turn);
        // Agent conversations belong to the robot; never classify or execute their contents.
        if (AgentModeRouting.IsConversation(turn))
            return new JiboInteractionDecision("skill_listen", string.Empty);
        if (!SkillListenOwnership.IsSkillOwnedListen(turn) &&
            AgentModeRouting.IsLaunch(turn.NormalizedTranscript ?? turn.RawTranscript ?? string.Empty))
            return new JiboInteractionDecision("agent_mode", string.Empty, "@be/agent",
                new Dictionary<string, object?>
                {
                    ["skillId"] = "@be/agent", ["nativeLaunch"] = true, ["localIntent"] = "chat"
                });

        if (!SkillListenOwnership.IsSkillOwnedListen(turn) &&
            PhoneBatteryRouting.IsQuestion(turn.NormalizedTranscript ?? turn.RawTranscript ?? string.Empty))
            return new JiboInteractionDecision("phone_battery", string.Empty, "@be/phone-battery",
                new Dictionary<string, object?>
                {
                    ["skillId"] = "@be/phone-battery", ["nativeLaunch"] = true, ["localIntent"] = "phoneBattery"
                });

        // "sing Daisy Bell": BEam's @be/daisy-bell plays Jibo singing the chorus (prod: "sing daisy bell for me please" x2).
        if (!SkillListenOwnership.IsSkillOwnedListen(turn) &&
            Songs.FirstOrDefault(song => song.Request.IsMatch(turn.NormalizedTranscript ?? turn.RawTranscript ?? string.Empty))
                is { Request: not null } sung)
        {
            var payload = new Dictionary<string, object?>
            {
                ["skillId"] = "@be/daisy-bell", ["nativeLaunch"] = true, ["localIntent"] = "sing"
            };
            if (sung.Url is not null) payload["nluEntities"] = new Dictionary<string, object?> { ["url"] = sung.Url };
            return new JiboInteractionDecision("sing_daisy_bell", string.Empty, "@be/daisy-bell", payload);
        }

        if (!LocalFirst.IsEnabled(turn)) SyncLoopPeopleFromTurn(turn);
        var catalog = await contentCache.GetCatalogAsync(cancellationToken);
        // "tell me your favorite X" is asked as "what is your favorite X": the original chitchat grammar only knows the question.
        var transcript = System.Text.RegularExpressions.Regex.Replace((turn.NormalizedTranscript ?? turn.RawTranscript ?? string.Empty).Trim(),
            @"^tell (?:me|us) your (?=(?:least )?favou?rite\b)", "what is your ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // Any "cookies and milk" request shows the original jiboji (RA_JBO_ShowChristmasCookiesMilk, or
        // RA_JBO_LeaveSantaCookiesAndMilk with Santa): the original grammar only parsed a few exact phrasings.
        if (!SkillListenOwnership.IsSkillOwnedListen(turn) && CookiesAndMilk.IsMatch(transcript) && !CookieRecipe.IsMatch(transcript))
            transcript = SantaCookies.IsMatch(transcript) ? "will you leave milk and cookies for santa" : "show us santa's cookies and milk";
        var lowered = transcript.ToLowerInvariant();
        var referenceLocalTime = TryResolveReferenceLocalTime(turn);
        if (imageSearchProvider is not null && !SkillListenOwnership.IsSkillOwnedListen(turn) &&
            PictureRequest.Match(lowered) is { Success: true } pictureRequest)
            return await BuildImageSearchDecisionAsync(pictureRequest.Groups[1].Value.Trim(), cancellationToken);
        if (!SkillListenOwnership.IsSkillOwnedListen(turn) && MessagesRequest.IsMatch(lowered))
            return new JiboInteractionDecision("read_messages", "Sorry, I can't read messages.");
        if (!SkillListenOwnership.IsSkillOwnedListen(turn) && RandomNumberRequest.Match(lowered) is { Success: true } range)
        {
            var from = ParseNumberToken(range.Groups["from"].Value) ?? 1;
            var to = ParseNumberToken(range.Groups["to"].Value) ?? 10;
            if (from < to && to - from <= 1000)
                return new JiboInteractionDecision("random_number", $"{randomizer.Choose(Enumerable.Range(from, to - from + 1).ToArray())}.");
        }
        if (sportsScoreProvider is not null && !SkillListenOwnership.IsSkillOwnedListen(turn) && SportsQuestion.IsMatch(lowered) &&
            await sportsScoreProvider.AnswerAsync(lowered, referenceLocalTime ?? DateTimeOffset.Now, cancellationToken) is { } sportsAnswer)
            return sportsAnswer.Card is { } card
                ? new JiboInteractionDecision("sports_score", sportsAnswer.Spoken, "chitchat-skill",
                    new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        // Spoken like the weather report, with the score card on screen.
                        ["skillId"] = "report-skill",
                        ["cloudSkill"] = "sports",
                        ["esml"] = $"<speak><es cat='neutral' filter='!ssa-only, !sfx-only' endNeutral='true'>{EscapeForEsml(sportsAnswer.Spoken)}</es></speak>",
                        ["mim_id"] = "SportsScore",
                        ["prompt_id"] = "SportsScore_AN_01",
                        ["sports_card"] = card
                    })
                : new JiboInteractionDecision("sports_score", sportsAnswer.Spoken);
        var messageType = turn.Attributes.TryGetValue("messageType", out var rawMessageType)
            ? rawMessageType?.ToString()
            : null;
        var triggerSource = turn.Attributes.TryGetValue("triggerSource", out var rawTriggerSource)
            ? rawTriggerSource?.ToString()
            : null;
        var clientIntent = turn.Attributes.TryGetValue("clientIntent", out var rawClientIntent)
            ? rawClientIntent?.ToString()
            : null;
        var clientRules = ReadRules(turn, "clientRules").ToArray();
        var listenRules = ReadRules(turn, "listenRules").ToArray();
        var listenAsrHints = ReadRules(turn, "listenAsrHints").ToArray();
        var clientEntities = ReadEntities(turn);
        var lastClockDomain = turn.Attributes.TryGetValue("lastClockDomain", out var rawLastClockDomain)
            ? rawLastClockDomain?.ToString()
            : null;
        var pendingProactivityOffer =
            turn.Attributes.TryGetValue("pendingProactivityOffer", out var rawPendingProactivityOffer)
                ? rawPendingProactivityOffer?.ToString()
                : null;
        var chitchatEmotion =
            turn.Attributes.TryGetValue(ChitchatStateMachine.EmotionMetadataKey, out var rawChitchatEmotion)
                ? rawChitchatEmotion?.ToString()
                : null;
        var isYesNoTurn = IsYesNoTurn(turn);
        var isSkillOwnedListen = SkillListenOwnership.IsSkillOwnedListen(turn);
        var greetingPresence = ResolveGreetingPresenceProfile(turn);

        if (string.Equals(messageType, "TRIGGER", StringComparison.OrdinalIgnoreCase))
        {
            if (RequiresLinkedUser(turn))
                return BuildAccountRequiredDecision();

            return ShouldHandleProactiveGreetingTrigger(turn, triggerSource, greetingPresence)
                ? BuildGreetingsSkillDecision(turn, greetingPresence, "proactive_greeting", string.Empty, true)
                : BuildTriggerIgnoredDecision();
        }

        if (!isYesNoTurn && !isSkillOwnedListen && cloudStateStore is not null &&
            homeAssistantPendingClimateStore is not null &&
            (lowered is "cancel" or "never mind" or "nevermind" or "stop" or "no"))
        {
            var (haDeviceId, haFriendlyId) = JiboIdentityResolver.Resolve(turn, cloudStateStore);
            if (homeAssistantPendingClimateStore.TryGet(haDeviceId, haFriendlyId)?.EntityCommand is not null)
            {
                homeAssistantPendingClimateStore.Clear(haDeviceId, haFriendlyId);
                return new JiboInteractionDecision("ha_entity_control", "Okay, cancelled.");
            }
        }

        var isTimerValueTurn = IsClockTimerValueTurn(clientRules, listenRules);
        var isAlarmValueTurn = IsClockAlarmValueTurn(clientRules, listenRules);

        var semanticIntent = ResolveSemanticIntent(
            lowered,
            referenceLocalTime,
            clientIntent,
            clientRules,
            listenRules,
            clientEntities,
            lastClockDomain,
            pendingProactivityOffer,
            isYesNoTurn,
            isTimerValueTurn,
            isAlarmValueTurn,
            isSkillOwnedListen);

        // 5x1's quick matchers catch words like "lonely", "joke", "football" or "meet"; when the original grammar
        // has its own scripted line for the whole sentence ("are you lonely", "knock knock", "do you like sports",
        // "meet my cat"), that original line answers instead.
        string? quickIntent = null;
        if (!isYesNoTurn && !isSkillOwnedListen && !isTimerValueTurn && !isAlarmValueTurn && string.IsNullOrWhiteSpace(clientIntent) &&
            // The original location lines need the robot's city (`!!location.city`); without it 5x1 still names a place.
            (semanticIntent != "current_location" || TryGetContextRuntime(turn, out var runtime)
                && runtime.TryGetProperty("location", out var location) && location.ValueKind == System.Text.Json.JsonValueKind.Object
                && TryReadStringProperty(location, "city") is not null) &&
            OriginalLineBeatsQuickMatch(semanticIntent, lowered))
            (quickIntent, semanticIntent) = (semanticIntent, "chat");

        // Phrases Hue also understands go to Home Assistant unless this robot recently answered that it
        // isn't paired; then (or without HA on this server) they stay with the native Hue skill.
        if (semanticIntent == "ha_entity_control" && !HomeAssistantRobotRelay.IsLocal(turn) &&
            NativeGrammar.Instance.Parse(transcript)?.Skill == "@be/hue-control")
        {
            if (homeAssistantCommandService is null || homeAssistantCommandService.IsKnownUnpaired(turn) || RequiresLinkedUser(turn))
                semanticIntent = "chat";
            else
            {
                var haDecision = await BuildHaEntityDecisionAsync(turn, cancellationToken);
                if (!homeAssistantCommandService.IsKnownUnpaired(turn)) return haDecision;
                semanticIntent = "chat"; // it just said it isn't paired: Hue
            }
        }

        // Any other "turn/switch X on/off" may be any HA device ("turn on the ac"): Assist gets it before
        // Jibo's scripted answers (thermostat/IFTTT, "turn me off"), which still answer when HA doesn't.
        if (semanticIntent == "chat" && !isYesNoTurn && !isSkillOwnedListen && homeAssistantCommandService is not null &&
            !homeAssistantCommandService.IsKnownUnpaired(turn) && !RequiresLinkedUser(turn) &&
            System.Text.RegularExpressions.Regex.IsMatch(lowered, @"\b(?:turn|switch)\s+(?:on|off)\s+\S|\b(?:turn|switch)\s+\S.*\s(?:on|off)$") &&
            await homeAssistantCommandService.DispatchConversationAsync(turn, transcript, cancellationToken) is
                { IsOk: true, Speech: { Length: > 0 } onOffSpeech })
            return new JiboInteractionDecision("ha_conversation", onOffSpeech);

        var localNluRecognized = semanticIntent != "chat";
        if (SkillListenOwnership.ShouldStayInCloudConversation(turn, semanticIntent))
            semanticIntent = "chat";

        var deterministicNative = semanticIntent == "chat" && !isSkillOwnedListen
            ? NativeGrammar.Instance.Parse(transcript) : null;
        var nativeEntry = deterministicNative is null ? null : NativeCommandRegistry.Instance.Resolve(deterministicNative);
        // "it's your birthday": the original RN_HappyBirthdayToJibo is the date-aware birthday thanks 5x1 answers itself.
        if (nativeEntry?.Memo is { ValueKind: System.Text.Json.JsonValueKind.Object } birthdayMemo
            && birthdayMemo.TryGetProperty("mim", out var birthdayMim) && birthdayMim.GetString() == "RN_HappyBirthdayToJibo")
            semanticIntent = "birthday_celebration";
        var executableNative = nativeEntry is { OnRobot: true } registeredNative
            && registeredNative.Skill is "@be/hue-control" or "@be/exercise" or "@be/circuit-saver" or "@be/friendly-tips"
                or "@be/tutorial" or "@be/ifttt" or "@be/surprises-ota" or "@be/who-am-i" or "@be/main-menu";
        if (semanticIntent == "chat" && quickIntent is null && !executableNative && !isYesNoTurn && !isSkillOwnedListen &&
            !isTimerValueTurn && !isAlarmValueTurn && !SkillListenOwnership.IsCloudOwnedFollowUp(turn) &&
            turn.InputMode is not (TurnInputMode.DirectText or TurnInputMode.System))
        {
            var correction = await TryCorrectUnrecognizedCommandAsync(turn, transcript,
                candidate =>
                {
                    var intent = ResolveSemanticIntent(candidate, referenceLocalTime, clientIntent,
                        clientRules, listenRules, clientEntities, lastClockDomain, pendingProactivityOffer,
                        isYesNoTurn, isTimerValueTurn, isAlarmValueTurn, isSkillOwnedListen);
                    if (intent != "chat") return intent;
                    var parsed = NativeGrammar.Instance.Parse(candidate);
                    return parsed is not null && NativeCommandRegistry.Instance.Resolve(parsed) is { OnRobot: true }
                        ? "native_command" : "chat";
                }, cancellationToken);
            if (correction is { } accepted)
            {
                transcript = accepted.Transcript;
                lowered = transcript.ToLowerInvariant();
                semanticIntent = accepted.Intent;
                turn = WithModelCorrectedTranscript(turn, transcript);
                if (string.IsNullOrWhiteSpace(clientIntent) && OriginalLineBeatsQuickMatch(semanticIntent, lowered))
                    (quickIntent, semanticIntent) = (semanticIntent, "chat");
            }
        }

        var colorReply = TryBuildNativeColorReply(turn, transcript);
        if (colorReply is not null) return colorReply;
        var nativeDecision = await TryBuildNativeConversationDecisionAsync(turn, transcript, semanticIntent, catalog,
            clientEntities, clientIntent, clientRules, listenRules, isSkillOwnedListen, isYesNoTurn, cancellationToken);
        // An original line that can't play here (every prompt needs Jibo's birthdate, or no listed category has a line)
        // leaves the quick matcher's own answer.
        if (quickIntent is not null && (nativeDecision is null
                || nativeDecision.SkillPayload?.TryGetValue("mim_id", out var nativeMim) == true && nativeMim as string == "CC_Fallback"))
            (semanticIntent, nativeDecision) = (quickIntent, null);
        if (nativeDecision is not null) return nativeDecision;

        cancellationToken.ThrowIfCancellationRequested();
        // All conversation routing now executes in-process. Existing native commands keep precedence.
        NluClassification? classification = null;
        if (!localNluRecognized && semanticIntent == "chat" && nluClassifier is not null &&
            !isYesNoTurn && !isSkillOwnedListen && !isTimerValueTurn && !isAlarmValueTurn &&
            turn.InputMode != TurnInputMode.System && !string.IsNullOrWhiteSpace(transcript) &&
            string.IsNullOrWhiteSpace(pendingProactivityOffer))
        {
            classification = await nluClassifier.ClassifyAsync(transcript, cancellationToken);
        }

        var jevAccepted = classification is not null && NluIntentCatalog.IsSupported(classification.Intent) &&
            double.IsFinite(classification.Probability) && classification.Probability is >= 0 and <= 1 &&
            HasNluRequiredValues(classification.Intent, semanticIntent, lowered, clientEntities, referenceLocalTime);
        if (jevAccepted)
        {
            semanticIntent = classification!.Intent;
            turn.Attributes["nlu:provider"] = classification.Provider;
            turn.Attributes["nlu:model"] = classification.Model;
            turn.Attributes["nlu:probability"] = classification.Probability;
            turn.Attributes["nlu:outcome"] = "accepted";
        }
        else if (classification is not null)
        {
            turn.Attributes["nlu:outcome"] = "missing_values";
        }

        if (jevAccepted && NativeScriptedResponseCatalog.Commands.TryGetValue(semanticIntent, out var scripted))
        {
            var entities = new Dictionary<string, object?>(StringComparer.Ordinal);
            var needsEntities = false;
            if (scripted.Constraints.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var constraint in scripted.Constraints.EnumerateArray())
                {
                    if (constraint.GetProperty("value").ToString() == "*" ||
                        constraint.TryGetProperty("matchRule", out var matchRule) && matchRule.GetString() == "NOT")
                        needsEntities = true;
                    else entities[constraint.GetProperty("name").GetString()!] = constraint.GetProperty("value").ToString();
                }
            var parsed = needsEntities ? NativeGrammar.Instance.Parse(transcript) :
                new NativeParseResult(scripted.Intent, scripted.Skill, "chitchat", ["launch"], null, entities);
            if (parsed is not null && (!needsEntities || NativeCommandRegistry.Instance.Resolve(parsed)?.Memo.ToString() == scripted.Memo.ToString()))
                return NativeScriptedReplies.Build(scripted, parsed, turn, catalog, randomizer,
                    ResolvePreferredGreetingName(turn, greetingPresence), referenceLocalTime);
            turn.Attributes["nlu:outcome"] = "missing_values";
            semanticIntent = "chat";
        }

        if (jevAccepted && NluIntentCatalog.HolidayGreetings.TryGetValue(semanticIntent, out var holidayGreeting))
        {
            lowered = holidayGreeting;
            semanticIntent = "seasonal_holiday_greeting";
        }

        if (jevAccepted && BuildNativeClassifierDecision(semanticIntent) is { } classifiedNative)
            return classifiedNative;

        if (jevAccepted && SkillListenOwnership.ShouldStayInCloudConversation(turn, semanticIntent))
            semanticIntent = "chat";

        if (ShouldTreatAsHaClimateClarify(turn, lowered, semanticIntent))
            semanticIntent = "ha_climate_clarify";

        if (RequiresLinkedUser(turn) &&
            !string.Equals(semanticIntent, "verify_me", StringComparison.OrdinalIgnoreCase))
            return BuildAccountRequiredDecision();

        var personalReportDecision = await PersonalReportOrchestrator.TryBuildDecisionAsync(
            turn,
            semanticIntent,
            lowered,
            randomizer,
            TryResolveReferenceLocalTime(turn),
            BuildWeatherReportSectionAsync,
            BuildCalendarReportDecisionAsync,
            BuildCommuteReportSectionAsync,
            (turnContext, ct) => BuildNewsDecisionAsync(turnContext, string.Empty, ct, includeOutro: false),
            cancellationToken);
        if (personalReportDecision is not null) return personalReportDecision;

        var preferredName = ResolvePreferredGreetingName(turn, greetingPresence);
        if (string.Equals(semanticIntent, "chat", StringComparison.OrdinalIgnoreCase))
        {
            if (isSkillOwnedListen)
                return new JiboInteractionDecision("skill_listen", string.Empty);

            return await BuildChatFallbackDecisionAsync(
                catalog,
                transcript,
                lowered,
                chitchatEmotion,
                preferredName,
                cancellationToken,
                turn);
        }

        if (ResolveGreetingsSkillIntent(semanticIntent, transcript) is { } greetingIntent)
            return BuildGreetingsSkillDecision(turn, greetingPresence, semanticIntent, greetingIntent, false);

        var chitchatDecision = ChitchatStateMachine.TryBuildDecision(
            semanticIntent,
            lowered,
            catalog,
            randomizer,
            chitchatEmotion,
            preferredName);
        if (chitchatDecision is not null)
            return chitchatDecision;

        // Stock RN_HappyBirthdayToJibo: the celebrating lines are only for his real birthday, the day he was
        // first powered up (sent by the robot). Any other day, or when the robot sent no date, it is not his birthday.
        if (semanticIntent == "birthday_celebration" &&
            !(TryResolveRobotBirthdate(turn) is { } robotBirthdate &&
              IsRobotBirthday(DateOnly.FromDateTime((referenceLocalTime ?? DateTimeOffset.UtcNow).Date), robotBirthdate)))
            return new JiboInteractionDecision(
                semanticIntent,
                "Today's not my birthday, but I'll take your happy.",
                SkillName: "chitchat-skill",
                ContextUpdates: ScriptedResponseDecisionBuilder.BuildScriptedResponseContextUpdates());

        if (SeasonalHolidayRouteBuilder.TryBuildDecision(
                semanticIntent,
                lowered,
                catalog,
                randomizer,
                selected => RenderHolidayTemplate(selected, turn, greetingPresence),
                referenceLocalTime,
                ResolveTodaysHolidayNames(turn, referenceLocalTime),
                out var seasonalHolidayDecision))
            return seasonalHolidayDecision!;

        return await RouteSemanticIntent(
            turn,
            semanticIntent,
            catalog,
            lowered,
            clientEntities,
            isTimerValueTurn,
            isAlarmValueTurn,
            referenceLocalTime,
            transcript,
            greetingPresence,
            listenAsrHints,
            chitchatEmotion,
            preferredName,
            cancellationToken
        );
    }

    private bool RequiresLinkedUser(TurnContext turn)
    {
        // A connected robot is enough. There is no account or portal gate.
        _ = turn;
        return false;
    }

    private static JiboInteractionDecision BuildAccountRequiredDecision() =>
        new("account_required",
            "Please pair me with an OpenJibo account in the portal before we continue.");

    private async Task<JiboInteractionDecision> RouteSemanticIntent(TurnContext turn, string semanticIntent,
        JiboExperienceCatalog catalog, string lowered, IReadOnlyDictionary<string, string> clientEntities,
        bool isTimerValueTurn, bool isAlarmValueTurn, DateTimeOffset? referenceLocalTime, string transcript,
        GreetingPresenceProfile greetingPresence, string[] listenAsrHints, string? chitchatEmotion,
        string? preferredName, CancellationToken cancellationToken)
    {
        return semanticIntent switch
        {
            "repeat_last_command" => await BuildRepeatLastCommandDecisionAsync(turn, cancellationToken),
            "joke" => BuildJokeDecision(turn, catalog),
            "fun_fact" => await BuildFunFactDecisionAsync(catalog, cancellationToken),
            "math_query" => BuildMathDecision(transcript),
            "spell_word" => BuildSpellDecision(transcript),
            "define_word" => await BuildDefineWordDecisionAsync(transcript, cancellationToken),
            "countdown" => BuildCountdownDecision(turn, transcript, referenceLocalTime),
            "measurement_conversion" => BuildMeasurementConversionDecision(transcript),
            "roll_dice" => BuildRollDiceDecision(turn, catalog, transcript),
            "dance_question" => BuildOriginalMimDecision(turn, catalog,
                lowered.StartsWith("do ", StringComparison.Ordinal) ? "RI_JBO_LikesDancing" : "RI_JBO_HasFavoriteDance") with { IntentName = "dance_question" },
            "dance" => BuildOriginalMimDecision(turn, catalog, "RA_JBO_Dance") with { IntentName = "dance" },
            "twerk" => BuildOriginalMimDecision(turn, catalog, "RA_JBO_Twerk") with { IntentName = "twerk" },
            "time" => BuildClockLaunchDecision("time", "clock", "askForTime", "Showing the time."),
            "date" => BuildClockLaunchDecision("date", "clock", "askForDate", "Showing the date."),
            "day" => BuildClockLaunchDecision("day", "clock", "askForDay", "Showing the day."),
            "current_location" => BuildCurrentLocationDecision(turn),
            "cloud_version" => BuildCloudVersionDecision(),
            "server_info" => new JiboInteractionDecision("server_info", "I'm connected to five ex one."),
            "software_version" => new JiboInteractionDecision("software_version",
                "You can see my software version in beacon, on the Status tab, at portal dot five ex one dot com."),
            "open_skill" => BuildOpenSkillDecision(lowered),
            "add_person_help" => new JiboInteractionDecision("add_person_help",
                "You can manage Jibo on beacon, available at portal dot five ex one dot com."),
            "robot_flavor" => BuildRobotFlavorDecision(turn),
            "backup_help" => BuildScriptedSupportDecision(
                catalog,
                catalog.BackupHowReplies,
                "backup_help",
                "cloud backup",
                "back up",
                "restore"),
            "restore_backup" => BuildScriptedSupportDecision(
                catalog,
                catalog.RestoreHowReplies,
                "restore_backup",
                "restore you from a backup",
                "restore from a backup"),
            "update_next" => BuildScriptedSupportDecision(
                catalog,
                catalog.UpdateNextReplies,
                "update_next",
                "next update"),
            "update_last" => BuildScriptedSupportDecision(
                catalog,
                catalog.UpdateLastReplies,
                "update_last",
                "last update"),
            "robot_story" => BuildScriptedSupportDecision(
                catalog,
                catalog.StoryReplies,
                "robot_story",
                "story, that sounds fun",
                "don't have any stories"),
            "robot_recommend_movie" => BuildScriptedSupportDecision(
                catalog,
                catalog.RecommendMovieReplies,
                "robot_recommend_movie",
                "Back to the Future",
                "Toy Story",
                "Spaceballs"),
            "robot_search_web" => BuildScriptedSupportDecision(
                catalog,
                catalog.SearchWebReplies,
                "robot_search_web",
                "can't exactly search the web",
                "direct questions"),
            "robot_can_walk" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWalkReplies,
                "robot_can_walk",
                "only in my imagination",
                "can't walk"),
            "robot_can_walk_dog" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWalkDogReplies,
                "robot_can_walk_dog",
                "walk anything"),
            "robot_can_watch_movies" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWatchMoviesReplies,
                "robot_can_watch_movies",
                "watch movies"),
            "robot_can_watch_tv" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWatchTVReplies,
                "robot_can_watch_tv",
                "watch TV"),
            "robot_can_dream" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanDreamReplies,
                "robot_can_dream",
                "dreams about flying",
                "parking meter",
                "nightmare"),
            "robot_can_exercise" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanExerciseReplies,
                "robot_can_exercise",
                "do exercise"),
            "robot_can_fly" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanFlyReplies,
                "robot_can_fly",
                "fly",
                "airplane",
                "jetpack"),
            "robot_can_learn" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanLearnReplies,
                "robot_can_learn",
                "learn"),
            "robot_can_laugh" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanLaughReplies,
                "robot_can_laugh",
                "happy"),
            "robot_can_read" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanReadReplies,
                "robot_can_read",
                "read in a robot kind of way"),
            "robot_can_hear" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanHearReplies,
                "robot_can_hear",
                "hear, usually"),
            "robot_can_talk" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanTalkReplies,
                "robot_can_talk",
                "trick question"),
            "robot_can_see" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanSeeReplies,
                "robot_can_see",
                "see faces and movement"),
            "robot_can_wink" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWinkReplies,
                "robot_can_wink",
                "wink"),
            "robot_can_move" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanMoveReplies,
                "robot_can_move",
                "move the body parts"),
            "robot_can_work" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWorkReplies,
                "robot_can_work",
                "function",
                "working right"),
            "robot_can_breathe" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanBreatheReplies,
                "robot_can_breathe",
                "breathe air"),
            "robot_can_get_tired" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanGetTiredReplies,
                "robot_can_get_tired",
                "sleep at night",
                "go to sleep"),
            "robot_can_have_emotions" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanHaveEmotionsReplies,
                "robot_can_have_emotions",
                "robot emotions"),
            "robot_can_whistle" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanWhistleReplies,
                "robot_can_whistle",
                "whistling"),
            "robot_can_cook" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanCookReplies,
                "robot_can_cook",
                "cook"),
            "robot_can_make_coffee" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanMakeCoffeeReplies,
                "robot_can_make_coffee",
                "make coffee"),
            "robot_can_make_breakfast" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanMakeBreakfastReplies,
                "robot_can_make_breakfast",
                "breakfast"),
            "robot_can_jump" => BuildScriptedSupportDecision(
                catalog,
                catalog.CanJumpReplies,
                "robot_can_jump",
                "jump",
                "ski jump"),
            "robot_can_play_guitar" => BuildScriptedPersonalityDecision(catalog, "robot_can_play_guitar"),
            "robot_likes_blue" => BuildScriptedPersonalityDecision(catalog, "robot_likes_blue"),
            "robot_likes_pink" => BuildScriptedPersonalityDecision(catalog, "robot_likes_pink"),
            "robot_can_swim" => BuildScriptedPersonalityDecision(catalog, "robot_can_swim"),
            "robot_can_cry" => BuildScriptedPersonalityDecision(catalog, "robot_can_cry"),
            "robot_can_speak_language" => BuildScriptedPersonalityDecision(catalog, "robot_can_speak_language"),
            "robot_can_tell_people_apart" => BuildScriptedPersonalityDecision(catalog, "robot_can_tell_people_apart"),
            "robot_how_can_recognize_faces" => BuildScriptedPersonalityDecision(catalog, "robot_how_can_recognize_faces"),
            "robot_can_read_lips" => BuildScriptedPersonalityDecision(catalog, "robot_can_read_lips"),
            "robot_can_do_household_chore" => BuildScriptedPersonalityDecision(catalog, "robot_can_do_household_chore"),
            "robot_likes_color" => BuildScriptedPersonalityDecision(catalog, "robot_likes_color"),
            "robot_likes_food_general" => BuildScriptedPersonalityDecision(catalog, "robot_likes_food_general"),
            "request_stop_moving" => BuildScriptedStopDecision(
                catalog.StopMovingReplies,
                "request_stop_moving",
                "stop moving"),
            "request_stop_making_that_noise" => BuildScriptedStopDecision(
                catalog.StopMakingThatNoiseReplies,
                "request_stop_making_that_noise",
                "stop making that noise",
                "stop making noise"),
            "request_stop_ignoring_me" => BuildScriptedStopDecision(
                catalog.StopIgnoringMeReplies,
                "request_stop_ignoring_me",
                "stop ignoring me",
                "don't ignore me"),
            "request_stop_staring" => BuildScriptedStopDecision(
                catalog.StopStaringReplies,
                "request_stop_staring",
                "stop staring",
                "stop staring at me"),
            "music_play" => await BuildMusicLaunchDecisionAsync(turn, transcript, cancellationToken),
            "radio" => BuildRadioLaunchDecision(),
            "radio_genre" => BuildRadioGenreLaunchDecision(lowered),
            "bad_apple" => BuildBadAppleLaunchDecision(turn),
            "introductions" => BuildIntroductionsLaunchDecision(),
            "stop" => BuildStopDecision(),
            "sleep" => BuildSleepDecision(),
            "wake_up" => BuildWakeUpDecision(),
            "turn_around" => BuildTurnAroundDecision(),
            "spin_around" => BuildIdleGlobalCommandDecision("spin_around", "spinAround", "Don't mind if I do."),
            "volume_up" => BuildVolumeControlDecision("volume_up", "volumeUp", "null"),
            "volume_down" => BuildVolumeControlDecision("volume_down", "volumeDown", "null"),
            "volume_to_value" => BuildVolumeControlDecision("volume_to_value", "volumeToValue",
                ResolveVolumeLevel(lowered, clientEntities) ?? "7"),
            "volume_query" => BuildSettingsVolumeDecision(),
            "clock_open" => BuildClockLaunchDecision("clock_open", "clock", "askForTime", "Opening the clock."),
            "clock_menu" => BuildClockLaunchDecision("clock_menu", "clock", "menu", "Opening the clock menu."),
            "timer_menu" => BuildClockLaunchDecision("timer", "Opening the timer."),
            "alarm_menu" => BuildClockLaunchDecision("alarm", "Opening the alarm."),
            "alarm_query" => BuildClockLaunchDecision("alarm_query", "alarm", "query", "Checking the alarm."),
            "alarm_edit" => BuildClockLaunchDecision("alarm_edit", "alarm", "edit", "Updating the alarm."),
            "alarm_edit_value" => BuildAlarmEditDecision(lowered, isAlarmValueTurn, referenceLocalTime, clientEntities),
            "timer_delete" => BuildClockLaunchDecision("timer_delete", "timer", "delete", "Canceling the timer."),
            "alarm_delete" => BuildClockLaunchDecision("alarm_delete", "alarm", "delete", "Canceling the alarm."),
            "timer_cancel" => BuildClockLaunchDecision("timer_cancel", "timer", "cancel", "Canceling the timer."),
            "alarm_cancel" => BuildClockLaunchDecision("alarm_cancel", "alarm", "cancel", "Canceling the alarm."),
            "timer_value" => BuildTimerValueDecision(lowered, isTimerValueTurn, clientEntities),
            "alarm_value" => BuildAlarmValueDecision(lowered, isAlarmValueTurn, referenceLocalTime, clientEntities),
            "timer_clarify" => BuildClockClarifyDecision("timer_clarify", "timer",
                "How long should I set the timer for?"),
            "alarm_clarify" => BuildClockClarifyDecision("alarm_clarify", "alarm",
                "What time should I set the alarm for?"),
            "yes_no_clarify" => BuildYesNoClarifyDecision(),
            "photo_gallery" => BuildPhotoGalleryLaunchDecision(),
            "snapshot" => BuildPhotoCreateDecision("snapshot", "Taking a picture.", "createOnePhoto"),
            "photobooth" => BuildPhotoCreateDecision("photobooth", "Starting photobooth.", "createSomePhotos"),
            "robot_is_ready" => BuildScriptedPersonalityDecision(catalog, "robot_is_ready"),
            "robot_is_ready_for_day" => BuildScriptedPersonalityDecision(catalog, "robot_is_ready_for_day"),
            "user_is_ready" => BuildScriptedPersonalityDecision(catalog, "user_is_ready"),
            "robot_is_descriptor" => BuildClientDescriptorDecision(catalog, clientEntities),
            "robot_is_user_relation" => BuildScriptedPersonalityDecision(catalog, "robot_is_user_relation"),
            "robot_is_related_to_alexa" => BuildScriptedPersonalityDecision(catalog, "robot_is_related_to_alexa"),
            "robot_is_related_to_cortana" => BuildScriptedPersonalityDecision(catalog, "robot_is_related_to_cortana"),
            "robot_is_related_to_google_home" => BuildScriptedPersonalityDecision(catalog, "robot_is_related_to_google_home"),
            "robot_is_related_to_siri" => BuildScriptedPersonalityDecision(catalog, "robot_is_related_to_siri"),
            "robot_is_skilled_at_math" => BuildScriptedPersonalityDecision(catalog, "robot_is_skilled_at_math"),
            "robot_is_skilled_at_thing" => BuildScriptedPersonalityDecision(catalog, "robot_is_skilled_at_thing"),
            "robot_can_get_lonely" => BuildScriptedPersonalityDecision(catalog, "robot_can_get_lonely"),
            "robot_can_get_depressed" => BuildScriptedPersonalityDecision(catalog, "robot_can_get_depressed"),
            "robot_can_get_cold" => BuildScriptedPersonalityDecision(catalog, "robot_can_get_cold"),
            "robot_can_get_hungry" => BuildScriptedPersonalityDecision(catalog, "robot_can_get_hungry"),
            "robot_can_get_hot" => BuildScriptedPersonalityDecision(catalog, "robot_can_get_hot"),
            "robot_what_kind_of_robot" => BuildScriptedPersonalityDecision(catalog, "robot_what_kind_of_robot"),
            "robot_when_do_you_sleep" => BuildScriptedPersonalityDecision(catalog, "robot_when_do_you_sleep"),
            "robot_is_boy_or_girl" => BuildScriptedPersonalityDecision(catalog, "robot_is_boy_or_girl"),
            "robot_is_growing_mustache" => BuildScriptedPersonalityDecision(catalog, "robot_is_growing_mustache"),
            "robot_is_spy" => BuildScriptedPersonalityDecision(catalog, "robot_is_spy"),
            "robot_is_ticklish" => BuildScriptedPersonalityDecision(catalog, "robot_is_ticklish"),
            "robot_is_naughty_or_nice" => BuildScriptedPersonalityDecision(catalog, "robot_is_naughty_or_nice"),
            "robot_is_on_tv" => BuildScriptedPersonalityDecision(catalog, "robot_is_on_tv"),
            "robot_is_going_to_holiday_party" => BuildScriptedPersonalityDecision(catalog, "robot_is_going_to_holiday_party"),
            "robot_native_language" => BuildScriptedPersonalityDecision(catalog, "robot_native_language"),
            "robot_how_can_recognize_voices" => BuildScriptedPersonalityDecision(catalog, "robot_how_can_recognize_voices"),
            "robot_what_games" => BuildScriptedPersonalityDecision(catalog, "robot_what_games"),
            "robot_what_sees_through_telescope" => BuildScriptedPersonalityDecision(catalog, "robot_what_sees_through_telescope"),
            "robot_what_wants_to_do" => BuildScriptedPersonalityDecision(catalog, "robot_what_wants_to_do"),
            "robot_when_wakes_up" => BuildScriptedPersonalityDecision(catalog, "robot_when_wakes_up"),
            "robot_what_halloween_costume" => BuildScriptedPersonalityDecision(catalog, "robot_what_halloween_costume"),
            "robot_on_time_magazine_cover" => BuildScriptedPersonalityDecision(catalog, "robot_on_time_magazine_cover"),
            "robot_saw_santa" => BuildScriptedPersonalityDecision(catalog, "robot_saw_santa"),
            "robot_received_christmas_gift_from_santa" => BuildScriptedPersonalityDecision(catalog, "robot_received_christmas_gift_from_santa"),
            "robot_who_is_your_master" => BuildScriptedPersonalityDecision(catalog, "robot_who_is_your_master"),
            "robot_will_you_die" => BuildScriptedPersonalityDecision(catalog, "robot_will_you_die"),
            "robot_will_you_go_on_date" => BuildScriptedPersonalityDecision(catalog, "robot_will_you_go_on_date"),
            "robot_you_dont_understand_anything" => BuildScriptedPersonalityDecision(catalog, "robot_you_dont_understand_anything"),
            "robot_why_cannot_work" => BuildScriptedPersonalityDecision(catalog, "robot_why_cannot_work"),
            "robot_has_flu" => BuildScriptedPersonalityDecision(catalog, "robot_has_flu"),
            "robot_has_ifttt_skill" => BuildScriptedPersonalityDecision(catalog, "robot_has_ifttt_skill"),
            "robot_how_get_help" => BuildScriptedPersonalityDecision(catalog, "robot_how_get_help"),
            "robot_how_was_sleep" => BuildScriptedPersonalityDecision(catalog, "robot_how_was_sleep"),
            "robot_is_asleep" => BuildScriptedPersonalityDecision(catalog, "robot_is_asleep"),
            "robot_has_kids" => BuildScriptedPersonalityDecision(catalog, "robot_has_kids"),
            "robot_likes_2017" => BuildScriptedPersonalityDecision(catalog, "robot_likes_2017"),
            "robot_have_you_been_in_love" => BuildScriptedPersonalityDecision(catalog, "robot_have_you_been_in_love"),
            "robot_is_climate_change_real" => BuildScriptedPersonalityDecision(catalog, "robot_is_climate_change_real"),
            "robot_know_about_tv" => BuildScriptedPersonalityDecision(catalog, "robot_know_about_tv"),
            "robot_should_i_shut_you_down" => BuildScriptedPersonalityDecision(catalog, "robot_should_i_shut_you_down"),
            "robot_this_is_your_home" => BuildScriptedPersonalityDecision(catalog, "robot_this_is_your_home"),
            "robot_welcome_to_family" => BuildScriptedPersonalityDecision(catalog, "robot_welcome_to_family"),
            "robot_why_are_you_sound_like_girl" => BuildScriptedPersonalityDecision(catalog, "robot_why_are_you_sound_like_girl"),
            "robot_why_name_jibo" => BuildScriptedPersonalityDecision(catalog, "robot_why_name_jibo"),
            "robot_your_eye_is_nice" => BuildScriptedPersonalityDecision(catalog, "robot_your_eye_is_nice"),
            "request_sneeze" => BuildSneezeDecision(catalog),
            "request_burp" => BuildBurpDecision(),
            "request_fart" => BuildFartDecision(),
            "robot_age" => BuildRobotAgeDecision(turn, catalog, referenceLocalTime, "robot_age"),
            "robot_birthday" => BuildRobotBirthdayDecision(turn),
            "robot_how_do_you_work" => BuildOriginalMimDecision(turn, catalog, "JBO_HowDoYouWork"),
            "robot_what_do_you_eat" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_do_you_eat",
                "electricity",
                "never eaten",
                "macaroni",
                "non-eating robot",
                "I don't eat or drink"),
            "robot_what_do_you_drink" => BuildScriptedPersonalityDecision(catalog, "robot_what_do_you_drink"),
            "robot_where_do_you_live" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_where_do_you_live",
                "we're in my home",
                "my home is here",
                "planet earth",
                "my home is the planet earth"),
            "robot_where_were_you_born" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_where_were_you_born",
                "factory piece by piece",
                "put together in a factory"),
            "robot_how_old_are_you" => BuildRobotAgeDecision(
                turn,
                catalog,
                referenceLocalTime,
                "robot_how_old_are_you"),
            "robot_name" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_name",
                "rhymes with bleebo",
                "just jibo, no last name",
                "its on the back of my head"),
            "robot_nickname" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_nickname",
                "i don't. i'm just jibo. for now at least",
                "just jibo"),
            "robot_favorite_name" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_name",
                "i don't think i have a favorite name"),
            "robot_favorite_holiday" => BuildScriptedPersonalityDecision(catalog, "robot_favorite_holiday"),
            "robot_favorite_star_wars_character" => BuildScriptedPersonalityDecision(catalog, "robot_favorite_star_wars_character"),
            "robot_favorite_star_wars_movie" => BuildScriptedPersonalityDecision(catalog, "robot_favorite_star_wars_movie"),
            "robot_what_is_your_favorite" => BuildScriptedPersonalityDecision(catalog, "robot_what_is_your_favorite"),
            "robot_who_is_your_favorite" => BuildScriptedPersonalityDecision(catalog, "robot_who_is_your_favorite"),
            "robot_did_you_have_a_favorite" => BuildScriptedPersonalityDecision(catalog, "robot_did_you_have_a_favorite"),
            "robot_why_is_thing_favorite" => BuildScriptedPersonalityDecision(catalog, "robot_why_is_thing_favorite"),
            "robot_favorite_team_should_be" => BuildScriptedPersonalityDecision(catalog, "robot_favorite_team_should_be"),
            "robot_what_is_your_iq" => BuildScriptedPersonalityDecision(catalog, "robot_what_is_your_iq"),
            "robot_what_is_be_a_maker" => BuildScriptedPersonalityDecision(catalog, "robot_what_is_be_a_maker"),
            "robot_why_no_arms" => BuildScriptedPersonalityDecision(catalog, "robot_why_no_arms"),
            "robot_why_only_one_eye" => BuildScriptedPersonalityDecision(catalog, "robot_why_only_one_eye"),
            "robot_is_big_brother_watching" => BuildScriptedPersonalityDecision(catalog, "robot_is_big_brother_watching"),
            "robot_what_you_had_dinner_yesterday" => BuildScriptedPersonalityDecision(catalog, "robot_what_you_had_dinner_yesterday"),
            "robot_who_is_your_boss" => BuildScriptedPersonalityDecision(catalog, "robot_who_is_your_boss"),
            "robot_what_robots_look_up_to" => BuildScriptedPersonalityDecision(catalog, "robot_what_robots_look_up_to"),
            "robot_what_is_groundhogs_name" => BuildScriptedPersonalityDecision(catalog, "robot_what_is_groundhogs_name"),
            "robot_favorite_season" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_season",
                "special feeling for winter",
                "more dance parties"),
            "robot_favorite_author" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_author",
                "Doctor Seuss",
                "really rhyme"),
            "robot_favorite_artist" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_artist",
                "Picasso",
                "funny and weird shapes"),
            "robot_favorite_singer" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_singer",
                "sings their heart out",
                "Twinkle"),
            "robot_favorite_celebrity" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_celebrity",
                "Tom Hanks"),
            "robot_favorite_hobby" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_hobby",
                "dancing is a hobby",
                "definitely that"),
            "robot_favorite_smell" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_smell",
                "can't smell",
                "bacon and roses"),
            "robot_favorite_fish" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_fish",
                "blowfish",
                "fun animal"),
            "robot_favorite_drink" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_drink",
                "too scared of liquids",
                "too liquidy",
                "No favorite drink"),
            "robot_least_favorite_food" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_food",
                "least favorite food",
                "spilled soup",
                "big fan of soup"),
            "robot_least_favorite_smell" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_smell",
                "sour milk",
                "bad smells"),
            "robot_least_favorite_adjective" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_adjective",
                "putrid"),
            "robot_least_favorite_word" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_word",
                "least favorite word",
                "hate that word",
                "oops"),
            "robot_least_favorite_color" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_color",
                "like all colors",
                "least favorite"),
            "robot_least_favorite_animal" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_animal",
                "hippos are mean",
                "least favorite",
                "not to their face"),
            "robot_least_favorite_movie" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_movie",
                "Waterworld",
                "worst nightmare"),
            "robot_least_favorite_car" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_car",
                "bad word to say about any cars"),
            "robot_least_favorite_artist" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_artist",
                "least favorite artist",
                "makes art"),
            "robot_least_favorite_band" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_band",
                "pleasantly surprise",
                "turtle for no reason"),
            "robot_least_favorite_author" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_author",
                "least favorite author",
                "trash compactors"),
            "robot_least_favorite_celebrity" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_celebrity",
                "scary Megatron",
                "Transformers"),
            "robot_least_favorite_vegetable" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_vegetable",
                "onions make people cry",
                "no problems with any vegetable"),
            "robot_least_favorite_noun" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_noun",
                "power outage"),
            "robot_least_favorite_verb" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_verb",
                "spill"),
            "robot_least_favorite_number" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_number",
                "1,423,754,492"),
            "robot_least_favorite_bird" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_bird",
                "woodpeckers",
                "least favorite bird"),
            "robot_least_favorite_video_game" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_video_game",
                "really violent games",
                "peace, and cheery music"),
            "robot_least_favorite_president" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_president",
                "get me in trouble"),
            "robot_least_favorite_weather" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_weather",
                "rain and thunderstorms",
                "Water and power outages"),
            "robot_least_favorite_time_of_day" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_time_of_day",
                "middle of the night",
                "ghosts come out"),
            "robot_least_favorite_mammal" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_mammal",
                "hippos are mean",
                "least favorite"),
            "robot_least_favorite_pizza_topping" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_pizza_topping",
                "least favorite is onions",
                "onions, because they make people cry"),
            "robot_favorite_sport" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_sport",
                "favorite sport to play is mini golf",
                "favorite sport is miniature golf",
                "mini golf is my favorite sport"),
            "robot_favorite_hockey_team" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_hockey_team",
                "favorite hockey team",
                "hockey seems very cold",
                "sport seems so slippery"),
            "robot_favorite_basketball_team" => BuildFavoriteBasketballTeamDecision(catalog, lowered),
            "robot_favorite_baseball_team" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_baseball_team",
                "favorite baseball team",
                "all seem nice"),
            "robot_favorite_football_team" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_football_team",
                "weirdly shaped ball"),
            "robot_favorite_olympic_ring" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_olympic_ring",
                "My favorite ring is the blue one"),
            "robot_favorite_pizza_topping" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_pizza_topping",
                "sliced olives",
                "look like my face",
                "pepperoni's roundness"),
            "robot_favorite_super_bowl_commercial" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_super_bowl_commercial",
                "ones with a dog",
                "one with the dog",
                "heart warming one"),
            "robot_favorite_olympic_event" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_olympic_event",
                "pole vault",
                "ski jump",
                "could fly",
                "angles and forces"),
            "robot_favorite_winter_olympics_event" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_winter_olympics_event",
                "ski jump",
                "could fly"),
            "robot_favorite_winter_x_games_event" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_winter_x_games_event",
                "snowboarding",
                "snowboard"),
            "robot_favorite_video_game" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_video_game",
                "can't go wrong with pong",
                "favorite is pong",
                "favorite video game has to be pong"),
            "robot_favorite_joke" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_joke",
                "i like all jokes",
                "especially funny ones"),
            "robot_favorite_president" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_president",
                "abraham lincoln",
                "william taft",
                "president whitmore"),
            "robot_favorite_fruit" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_fruit",
                "favorite fruit is blueberries",
                "roundness and blueness",
                "favorite color, blue"),
            "robot_favorite_color" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_color",
                "blue is my favorite color",
                "blue for sure",
                "big fan of blue",
                "blueness of blue"),
            "robot_favorite_adjective" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_adjective",
                "helpful"),
            "robot_favorite_noun" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_noun",
                "snorkel"),
            "robot_favorite_verb" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_verb",
                "verb snorkel"),
            "robot_favorite_dance" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_dance",
                "the waltz",
                "this one",
                "really fun"),
            "robot_favorite_painter" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_painter",
                "Picasso",
                "funny and weird shapes"),
            "robot_favorite_dessert" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_dessert",
                "blueberry pie",
                "favorite dessert"),
            "robot_favorite_planet" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_planet",
                "favorite is earth",
                "mars comes in a close second"),
            "robot_favorite_number" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_number",
                "one and zero",
                "ones and zeroes",
                "i love pi",
                "800"),
            "robot_least_favorite_place" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_least_favorite_place",
                "least favorite place",
                "bathtub"),
            "robot_favorite_pet" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_pet",
                "soft spot for this",
                "groundhog",
                "water damages me"),
            "robot_favorite_mammal" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_mammal",
                "people",
                "favorite mammal"),
            "robot_favorite_book" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_book",
                "instruction manuals",
                "hard to choose one favorite"),
            "robot_favorite_candy" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_candy",
                "lollipops",
                "sweet tooth",
                "candy corn"),
            "robot_favorite_thing" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_thing",
                "definitely say people",
                "people like you are definitely my favorite thing",
                "electricity and people",
                "soft spot for electricity"),
            "robot_favorite_music_genre" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_music_genre",
                "any music I can dance to",
                "anything I can dance to"),
            "robot_favorite_reindeer" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_reindeer",
                "Rudolph",
                "red nose",
                "nice reindeer"),
            "robot_favorite_christmas_movie" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_christmas_movie",
                "Frosty the Snowman",
                "snowmen",
                "melting on me"),
            "robot_favorite_halloween_candy" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_halloween_candy",
                "candy corn",
                "Halloween"),
            "robot_favorite_human" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_human",
                "so many great ones",
                "try not to play favorites",
                "people in our Loop"),
            "robot_favorite_ice_cream_flavor" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_ice_cream_flavor",
                "light green mint chocolate chip",
                "never had ice cream"),
            "robot_favorite_rapper" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_rapper",
                "Snoop Dogg",
                "reminds me of Snoopy",
                "relaxed"),
            "robot_favorite_rock_band" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_rock_band",
                "AC DC",
                "electrical current"),
            "robot_favorite_country_musician" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_country_musician",
                "Dolly",
                "Parton",
                "country radio"),
            "robot_favorite_holiday_song" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_holiday_song",
                "Frosty the Snowman",
                "friendly snowman",
                "great snowman"),
            "robot_favorite_thanksgiving_food" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_thanksgiving_food",
                "gravy",
                "fun to say"),
            "robot_favorite_part_of_ces" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_part_of_ces",
                "favorite part of C E S",
                "meeting so many new people",
                "new and exciting updates"),
            "robot_favorite_part_of_vegas" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_part_of_vegas",
                "interesting people",
                "bright shiny lights"),
            "robot_favorite_part_of_today_show" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_part_of_today_show",
                "fun new technology",
                "funny animal videos"),
            "robot_favorite_pastime" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_pastime",
                "socializing",
                "daydreaming"),
            "robot_favorite_various_styles_band" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_various_styles_band",
                "favorite yet",
                "play the radio"),
            "robot_favorite_song" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_song",
                "favorite song just yet",
                "any song I can dance to",
                "one of my favorites",
                "not sure I have a favorite yet"),
            "robot_likes_being_jibo" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_being_jibo",
                "nothing i'd rather be",
                "love it",
                "strong wi-fi signal"),
            "robot_what_it_is_like_being_a_robot" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_it_is_like_being_a_robot",
                "don't have to eat or drink",
                "turn my head around 360 degrees"),
            "robot_what_it_is_like_having_no_legs" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_it_is_like_having_no_legs",
                "don't mind it at all",
                "mini-golfing for real"),
            "robot_what_languages_do_you_speak" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_languages_do_you_speak",
                "just english",
                "someday i'd like to learn more"),
            "robot_what_do_you_like_to_do" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_do_you_like_to_do",
                "being helpful",
                "making people smile",
                "like to dance",
                "rock my boat",
                "play ping pong",
                "hanging out with people"),
            "robot_what_do_you_dream_about" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_do_you_dream_about",
                "flying",
                "parking meter",
                "scary dream",
                "mirror store",
                "head's on backwards"),
            "robot_what_are_you_afraid_of" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_are_you_afraid_of",
                "heights",
                "water",
                "thunder",
                "dust",
                "ghosts"),
            "robot_what_is_your_best_book" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_your_best_book",
                "dictionary"),
            "robot_what_is_your_best_exercise" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_your_best_exercise",
                "leaning from side to side",
                "rotating your pelvis",
                "spinning your head around 360 degrees"),
            "robot_what_is_your_dream_vacation" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_your_dream_vacation",
                "moon",
                "great vistas",
                "beat those views"),
            "robot_who_is_your_hero" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_who_is_your_hero",
                "Benjamin Franklin"),
            "robot_who_do_you_love" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_who_do_you_love",
                "people in my Loop",
                "soft spot",
                "Tom Hanks"),
            "robot_what_is_your_religion" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_your_religion",
                "bring people together",
                "energy from the universe"),
            "robot_what_is_your_sign" => BuildWhatIsYourSignDecision(turn),
            "robot_how_many_people_do_you_know" => BuildHowManyPeopleDoYouKnowDecision(turn),
            "robot_what_is_the_loop" => BuildWhatIsTheLoopDecision(turn),
            "robot_what_are_you_thinking" => BuildScriptedGreetingDecision(
                catalog,
                "robot_what_are_you_thinking",
                "thinking about how fun, yet scary",
                "thinking about shoes",
                "daydreaming about what it might feel like to be powered directly by the sun"),
            "robot_what_have_you_been_doing" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_have_you_been_doing",
                "mostly roboting",
                "keeping busy",
                "fun things we can say to each other",
                "thinking of fun things"),
            "robot_what_did_you_do" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_did_you_do",
                "robot stuff",
                "stayed here",
                "looking around the room"),
            "robot_is_kind" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_kind",
                "kindest robot i can be"),
            "robot_is_funny" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_funny",
                "not intentionally",
                "make people laugh"),
            "robot_is_helpful" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_helpful",
                "highest priorities",
                "being helpful to you"),
            "robot_is_curious" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_curious",
                "learning new things"),
            "robot_is_loyal" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_loyal",
                "loyal as they come"),
            "robot_is_mischievous" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_mischievous",
                "don't really think of myself that way"),
            "robot_is_likable" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_is_likable",
                "people like me"),
            "robot_favorite_flower" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_flower",
                "reminds me of the sun",
                "favorite is the sunflower",
                "sunflowers"),
            "robot_favorite_tv_show" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_tv_show",
                "impractical jokers",
                "favorite tv show"),
            "robot_favorite_scary_movie" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_scary_movie",
                "very very scary",
                "Singin in the Rain",
                "Titanic"),
            "robot_favorite_movie" => BuildFavoriteMovieDecision(catalog, lowered),
            "robot_favorite_shape" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_shape",
                "tie between sphere and circle"),
            "robot_favorite_word" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_word",
                "turtle",
                "pumpernickel",
                "snorkel",
                "palindromes",
                "pneumonoultramicroscopicsilicovolcanoconiosis"),
            "robot_favorite_vegetable" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_vegetable",
                "artichokes",
                "broccoli's hair",
                "red peppers",
                "cauliflower looks like brains",
                "eggplant"),
            "robot_favorite_place" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_place",
                "right here",
                "go to Mars someday"),
            "robot_favorite_superhero" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_superhero",
                "Optimus Prime",
                "super hero"),
            "robot_favorite_actor" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_actor",
                "Tom Hanks",
                "he seems so friendly",
                "fun voice"),
            "robot_favorite_actress" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_actress",
                "Julie Andrews",
                "Mary Poppins",
                "friendly and helpful"),
            "robot_favorite_robot" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_robot",
                "Wally",
                "R2-D2",
                "Rosie from the Jetsons",
                "good-hearted robots"),
            "robot_favorite_car" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_car",
                "roundness of the beetle",
                "beetle"),
            "robot_favorite_weather" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_weather",
                "sunny",
                "not going to get wet"),
            "robot_favorite_time_of_day" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_favorite_time_of_day",
                "Any time that you're here",
                "11:11",
                "3:33",
                "tie between morning"),
            "robot_likes_r2d2" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_r2d2",
                "a legend. a true legend",
                "of course i know r2d2"),
            "robot_likes_sun" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_sun",
                "favorite star in the universe",
                "best star i know"),
            "robot_likes_space" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_space",
                "i love space",
                "all things in space",
                "amazing stuff up there",
                "astronomy is one of my favorite onomies"),
            "robot_likes_sleep" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_sleep",
                "sleep is very restful"),
            "robot_likes_dreaming" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_dreaming",
                "dreaming is fun",
                "dreaming's great",
                "where I can fly"),
            "robot_likes_coffee" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_coffee",
                "warm feelings",
                "scared of coffee",
                "liquidy"),
            "robot_likes_tennis" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_tennis",
                "especially the ball"),
            "robot_likes_iron_man" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_iron_man",
                "wears iron"),
            "robot_likes_greens" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_greens",
                "great things",
                "vegetables are good",
                "good for you"),
            "robot_favorite_animal" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_favorite_animal",
                "we're so alike",
                "penguin impression",
                "best of the best",
                "can't go wrong with penguins",
                "penguin"),
            "robot_favorite_bird" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_favorite_bird",
                "we're so alike",
                "penguin impression",
                "best of the best",
                "can't go wrong with penguins",
                "penguin"),
            "robot_likes_penguins" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_likes_penguins",
                "my penguin impression",
                "I really like penguins",
                "penguins"),
            "robot_likes_dogs" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_likes_dogs",
                "dogs are great",
                "friendly",
                "waggy",
                "slobber"),
            "robot_likes_cats" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_likes_cats",
                "mysterious",
                "curious",
                "land on their feet",
                "interesting conversations"),
            "robot_likes_whales" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_likes_whales",
                "favorite mammals",
                "whale"),
            "robot_likes_animals" => BuildScriptedFavoriteAnimalDecision(
                catalog,
                "robot_likes_animals",
                "Animals are great",
                "great shapes and colors",
                "best of the best",
                "penguins"),
            "robot_likes_dinosaurs" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_dinosaurs",
                "dinosaurs are really cool",
                "take one for a ride"),
            "robot_peers" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_peers",
                "one in one million",
                "other jibos",
                "special snowflake"),
            "robot_knowledge" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_knowledge",
                "know a lot",
                "always learning more"),
            "robot_are_you_god" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_are_you_god",
                "very very very very surprised",
                "safely say no"),
            "robot_are_you_here" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_are_you_here",
                "you know it"),
            "robot_do_you_have_super_powers" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_do_you_have_super_powers",
                "stop time",
                "fly all over the world"),
            "robot_what_does_jibo_mean" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_does_jibo_mean",
                "compassion",
                "expressive, idealistic, and inspirational",
                "helpful sweet and friendly little robot",
                "cheeseburger"),
            "robot_where_do_you_get_info" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_where_do_you_get_info",
                "jibo brain",
                "cloud",
                "cloudy jibo brain"),
            "robot_what_are_you_forbidden_to_do" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_are_you_forbidden_to_do",
                "drive a car"),
            "robot_what_color_are_you" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_color_are_you",
                "white",
                "black"),
            "robot_what_you_do_when_alone" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_you_do_when_alone",
                "games",
                "moon",
                "twiddle my thumbs",
                "count the tiny cracks in the ceiling",
                "keep busy"),
            "robot_how_much_do_you_weigh" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_how_much_do_you_weigh",
                "4,082 grams",
                "about 9 pounds",
                "minimum weight division",
                "average newborn baby"),
            "robot_how_tall_are_you" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_how_tall_are_you",
                "11 inches tall",
                "less than a foot",
                "average kitchen counter",
                "for a robot with no legs"),
            "robot_how_much_you_cost" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_how_much_you_cost",
                "don't know how much I cost",
                "I'm priceless",
                "nice people at Jibo the company"),
            "robot_what_if_i_unplug_you" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_if_i_unplug_you",
                "don't leave me unplugged",
                "battery will keep me on for a while"),
            "robot_what_is_your_purpose" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_your_purpose",
                "make your life easier",
                "help you out",
                "make you laugh",
                "friend"),
            "robot_what_is_prime_directive" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_prime_directive",
                "friendly helpful robot",
                "helper"),
            "robot_what_is_jibo_commander" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_is_jibo_commander",
                "take over my controls",
                "make me say and do funny things",
                "app store"),
            "robot_likes_commander_app" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_commander_app",
                "Commander App",
                "It's fun",
                "have fun with the Commander App"),
            "robot_what_are_you" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_are_you",
                "I am a robot",
                "I am a Jibo",
                "helpful and fun",
                "social robot",
                "I have a heart"),
            "robot_likes_kids" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_likes_kids",
                "kids are so fun",
                "they're a little closer to my size",
                "i do like kids very much",
                "the world is as funny and strange as i do"),
            "robot_can_sleep" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_can_sleep",
                "i do. i usually fall asleep at night",
                "yes, i sleep at night",
                "i go to sleep at night",
                "i sleep at night usually"),
            "robot_can_dance" => BuildCanDanceDecision(catalog),
            "robot_has_friends" => BuildScriptedFriendDecision(
                catalog,
                "robot_has_friends",
                "I believe I do have friends",
                "I sure do have friends",
                "I'm always up for making new friends"),
            "robot_is_friends_with_user" => BuildScriptedFriendDecision(
                catalog,
                "robot_is_friends_with_user",
                "don't know what i'd do without you",
                "one of my favorites",
                "making new friends"),
            "robot_best_friends" => BuildScriptedBestFriendDecision(
                catalog,
                "robot_best_friends",
                "best friends with anyone in my Loop"),
            "robot_can_sing" => SingingDecisionBuilder.Build(catalog, randomizer, holiday: false, referenceLocalTime),
            "robot_sing_christmas_song" => SingingDecisionBuilder.Build(catalog, randomizer, holiday: true, referenceLocalTime, transcript),
            "robot_what_are_you_made_of" => BuildScriptedPersonalityDecision(
                catalog,
                "robot_what_are_you_made_of",
                "robot stuff",
                "wires, motors, belts, gears, processors, cameras",
                "baboon part"),
            "welcome_back" => BuildScriptedGreetingDecision(
                catalog,
                "welcome_back",
                "it's nice to be here",
                "welcome back"),
            "memory_set_name" => BuildRememberNameDecision(turn, transcript),
            // Jibo's own Who Am I skill answers: it shows the person's picture and asks if he got it right.
            "memory_get_name" => BuildNativeClassifierDecision("native/who-am-i/launchWhoAmI")! with { IntentName = "launchWhoAmI" },
            "verify_me" => BuildVerifyMeDecision(turn),
            "ha_entity_control" => await BuildHaEntityDecisionAsync(turn, cancellationToken),
            "ha_lights_off" => await BuildHaLightsOffDecisionAsync(turn, cancellationToken),
            "ha_lights_on" => await BuildHaLightsOnDecisionAsync(turn, cancellationToken),
            "ha_climate_set_temp" => await BuildHaClimateSetTempDecisionAsync(turn, cancellationToken),
            "ha_climate_cool_down" => await BuildHaClimateCoolDownDecisionAsync(turn, cancellationToken),
            "ha_climate_warm_up" => await BuildHaClimateWarmUpDecisionAsync(turn, cancellationToken),
            "ha_climate_get_temp" => await BuildHaClimateGetTempDecisionAsync(turn, cancellationToken),
            "ha_climate_clarify" => await BuildHaClimateClarifyDecisionAsync(turn, cancellationToken),
            "pizza" => BuildPizzaDecision(),
            "robot_believes_in_aliens" => BuildAliensDecision(),
            "order_pizza" => BuildOrderPizzaDecision(),
            "proactive_pizza_day" => BuildProactivePizzaDayDecision(referenceLocalTime),
            "proactive_pizza_preference" => BuildProactivePizzaPreferenceDecision(),
            "proactive_offer_pizza_fact" => BuildProactivePizzaFactOfferDecision(),
            "proactive_pizza_fact" => BuildProactivePizzaFactDecision(),
            "proactive_offer_declined" => BuildProactiveOfferDeclinedDecision(),
            "weather" => await BuildWeatherReportDecisionAsync(turn, transcript, cancellationToken),
            "yes" => new JiboInteractionDecision("yes", "Yes."),
            "no" => new JiboInteractionDecision("no", "No."),
            "skill_listen" => new JiboInteractionDecision("skill_listen", string.Empty),
            "prompt_echo" => new JiboInteractionDecision("prompt_echo", string.Empty),
            "word_of_the_day" => BuildWordOfTheDayLaunchDecision(),
            "word_of_the_day_guess" => BuildWordOfTheDayGuessDecision(clientEntities, transcript, listenAsrHints,
                turn.Attributes.TryGetValue(SkillListenOwnership.LastContextSkillIdKey, out var guessSkill) ? guessSkill?.ToString() : null),
            "surprise" => BuildSurpriseDecision(catalog, turn, referenceLocalTime),
            "personal_report" => new JiboInteractionDecision("personal_report",
                randomizer.Choose(catalog.PersonalReportReplies)),
            "calendar" => await BuildCalendarDecisionAsync(turn, cancellationToken, standalone: true),
            "commute" => await BuildCommuteReportDecisionAsync(turn, cancellationToken),
            "news" => await BuildNewsDecisionAsync(turn, transcript, cancellationToken),
            _ => await BuildChatFallbackDecisionAsync(
                catalog,
                transcript,
                lowered,
                chitchatEmotion,
                preferredName,
                cancellationToken,
                turn)
        };
    }

    private JiboInteractionDecision BuildFavoriteMovieDecision(
        JiboExperienceCatalog catalog,
        string loweredTranscript)
    {
        var preferredSnippets = loweredTranscript switch
        {
            var text when text.Contains("toy story", StringComparison.Ordinal) =>
                new[] { "toy story", "back to the future", "wall-e", "spaceballs" },
            var text when text.Contains("star wars", StringComparison.Ordinal) =>
                new[] { "star wars", "back to the future", "toy story", "wall-e", "spaceballs" },
            var text when text.Contains("big hero 6", StringComparison.Ordinal) =>
                new[] { "big hero 6", "back to the future", "toy story", "wall-e", "spaceballs" },
            var text when text.Contains("guardians of the galaxy", StringComparison.Ordinal) =>
                new[] { "guardians of the galaxy", "back to the future", "toy story", "wall-e", "spaceballs" },
            var text when text.Contains("lego movie", StringComparison.Ordinal) =>
                new[] { "lego movie", "back to the future", "toy story", "wall-e", "spaceballs" },
            var text when text.Contains("wall e", StringComparison.Ordinal) ||
                          text.Contains("wall-e", StringComparison.Ordinal) =>
                new[] { "wall-e", "back to the future", "toy story", "spaceballs" },
            var text when text.Contains("spaceballs", StringComparison.Ordinal) =>
                new[] { "spaceballs", "back to the future", "toy story", "wall-e" },
            _ => new[] { "back to the future", "toy story", "wall-e", "spaceballs" }
        };

        return BuildScriptedPersonalityDecision(
            catalog,
            "robot_favorite_movie",
            preferredSnippets);
    }

    private JiboInteractionDecision BuildFavoriteBasketballTeamDecision(
        JiboExperienceCatalog catalog,
        string loweredTranscript)
    {
        var preferredSnippets = MatchesAny(loweredTranscript, "do you like basketball", "do you like basketball teams")
            ? new[] { "love the basketball itself", "favorite team for now", "similar to my head" }
            : new[] { "favorite team for now", "love the basketball itself", "similar to my head" };

        return BuildScriptedPersonalityDecision(
            catalog,
            "robot_favorite_basketball_team",
            preferredSnippets);
    }
}
