using Jibo.Cloud.Application.Abstractions;
using Jibo.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private async Task<JiboInteractionDecision> BuildChatFallbackDecisionAsync(
        JiboExperienceCatalog catalog,
        string transcript,
        string lowered,
        string? chitchatEmotion,
        string? preferredName,
        CancellationToken cancellationToken,
        TurnContext? turn = null)
    {
        var emotionDecision = ChitchatStateMachine.TryBuildChatEmotionDecision(
            lowered,
            catalog,
            randomizer,
            chitchatEmotion,
            preferredName);
        if (emotionDecision is not null) return emotionDecision;

        // Home Assistant's Assist tries first (locks, media, states, lists, custom sentences); robots that
        // can't answer (unpaired, older relay or integration) are skipped for an hour.
        string? haSpeech = null;
        // Assist's built-in time answer ignores the place ("what time is it in london" -> home time).
        if (turn is not null && homeAssistantCommandService is not null &&
            !string.IsNullOrWhiteSpace(transcript) && !IsTimeElsewhereQuestion(lowered) &&
            await homeAssistantCommandService.DispatchConversationAsync(turn, transcript, cancellationToken) is
                { IsOk: true, Speech: { Length: > 0 } assistSpeech })
            haSpeech = assistSpeech;

        var isQuestion = TranscriptHeuristics.IsLikelyQuestion(transcript);
        // Assist's "nothing matched" answers ("Not any", "0") to a question it only matched loosely
        // ("who is the president" -> a which-query) wait until the knowledge search has had its turn.
        var haNoMatch = haSpeech is not null && isQuestion && IsAssistNoMatchAnswer(haSpeech);
        if (haSpeech is not null && !haNoMatch)
            return new JiboInteractionDecision("ha_conversation", haSpeech);
        var haFallback = haNoMatch ? new JiboInteractionDecision("ha_conversation", haSpeech!) : null;

        // The knowledge search has no map of what's near the robot; TomTom's POI search does. Spoken plainly, no "According to";
        // checked before the question test, since "find me a pharmacy nearby" is a command.
        if (NearbyPlaceQuestion.Match(TranscriptTextNormalizer.NormalizeLooseText(transcript)) is { Success: true } nearby)
        {
            var place = nearby.Groups["place"].Value;
            if (nearbyPlaceProvider?.IsConfigured != true)
                return new JiboInteractionDecision("nearby_place",
                    $"I can't look up places near you yet, so I don't know where the closest {place} is.");
            return new JiboInteractionDecision("nearby_place", turn is not null && TryResolveWeatherCoordinates(turn) is { } here
                ? await nearbyPlaceProvider.FindClosestAsync(place, here.Latitude, here.Longitude, cancellationToken) ??
                  $"I couldn't find any {place} near here."
                : $"I'm not sure where I am, so I can't find the closest {place}.");
        }

        if (imageSearchProvider is not null && ShowMeThing.Match(lowered) is { Success: true } thing && thing.Groups["subject"].Value != "a trick")
            return await BuildImageSearchDecisionAsync(thing.Groups["subject"].Value, cancellationToken);

        if (!isQuestion)
            return ChitchatStateMachine.BuildNotUnderstoodDecision(transcript);

        var isWhoWhatLookup = WikipediaLookupParser.TryParse(transcript, out var lookupSubject);
        // "what's the speed of sound", "who is the president": a description, not a name, which Wikipedia's title
        // search matches to an album or the office; the knowledge search answers those, Wikipedia is the recheck.
        var searchFirst = lookupSubject?.StartsWith("the ", StringComparison.Ordinal) == true;
        var skipKnowledgeSearch = SkillListenOwnership.IsNonQuestionKnowledgeQuery(lowered);
        var willSearch =
            !skipKnowledgeSearch &&
            (isWhoWhatLookup ||
             (knowledgeSearchService?.IsConfigured == true));

        if (willSearch)
            await EnsureSearchThinkingPreludeAsync(cancellationToken);

        // The sources run one after another and Nimbus gives up ~8 s after the thinking prelude ("something went
        // wrong"), so they share one deadline; once it passes the rest are skipped and Jibo says he found nothing.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(KnowledgeSearchBudget);
        try
        {
            // Zane's order for general questions: Wikidata, then Wolfram, then Wikipedia. Wikidata only claims questions
            // its patterns match; spoken as Wikipedia, Wikidata's home.
            if (!skipKnowledgeSearch && wikidataFactProvider is not null &&
                await wikidataFactProvider.AnswerAsync(transcript, budget.Token) is { Length: > 0 } fact)
                return ChitchatStateMachine.BuildKnowledgeSearchResponseDecision(
                    KnowledgeSearchSpokenReplyFormatter.FormatReply(fact, SearchBackendKind.Wikipedia));

            var wikipediaLookup = skipKnowledgeSearch || searchFirst
                ? null
                : await TryLookupWikipediaAsync(transcript, budget.Token);
            if (IsWikipediaFound(wikipediaLookup))
                return BuildWikipediaFoundDecision(wikipediaLookup!);

            var searchDecision = skipKnowledgeSearch
                ? null
                : await TryBuildKnowledgeSearchDecisionAsync(transcript, turn, budget.Token);
            if (IsKnowledgeSearchFound(searchDecision))
                return searchDecision!;

            // Music facts Wikidata misses; MusicBrainz only claims questions its own patterns match.
            if (!skipKnowledgeSearch && musicBrainzFactProvider is not null &&
                await musicBrainzFactProvider.AnswerAsync(transcript, budget.Token) is { Length: > 0 } music)
                return ChitchatStateMachine.BuildKnowledgeSearchResponseDecision(
                    KnowledgeSearchSpokenReplyFormatter.FormatReply(music, SearchBackendKind.MusicBrainz));
            // Last resort, like Wolfram: Wikipedia's full-text search for any question, however it starts.
            if (!skipKnowledgeSearch && wikipediaSummaryProvider is not null &&
                await wikipediaSummaryProvider.SearchAnswerAsync(transcript, budget.Token) is { Length: > 0 } article)
                return ChitchatStateMachine.BuildKnowledgeSearchResponseDecision(
                    KnowledgeSearchSpokenReplyFormatter.FormatReply(article, SearchBackendKind.Wikipedia));

            if (isWhoWhatLookup)
            {
                var wikipediaRecheck = await TryLookupWikipediaAsync(
                    transcript,
                    budget.Token,
                    bypassCache: true);
                if (IsWikipediaFound(wikipediaRecheck))
                    return BuildWikipediaFoundDecision(wikipediaRecheck!);
                if (haFallback is not null) return haFallback;

                if (IsKnowledgeSearchUnavailable(searchDecision) ||
                    wikipediaRecheck?.Outcome == WikipediaSummaryOutcome.Unavailable ||
                    (searchDecision is null && wikipediaLookup?.Outcome == WikipediaSummaryOutcome.Unavailable))
                    return ChitchatStateMachine.BuildKnowledgeSearchUnavailableDecision();

                return ChitchatStateMachine.BuildKnowledgeSearchNotFoundDecision(transcript);
            }

            if (haFallback is not null) return haFallback;
            if (searchDecision is not null)
                return searchDecision;

            return ChitchatStateMachine.BuildChatErrorResponseDecision(
                BuildGenericReply(catalog, transcript, lowered),
                transcript);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Knowledge search ran past its {BudgetSeconds} s budget; skipping the remaining sources.",
                KnowledgeSearchBudget.TotalSeconds);
            return haFallback ?? ChitchatStateMachine.BuildKnowledgeSearchNotFoundDecision(transcript);
        }
    }

    private static readonly TimeSpan KnowledgeSearchBudget = TimeSpan.FromSeconds(6.5);

    private static readonly System.Text.RegularExpressions.Regex NearbyPlaceQuestion = new(
        @"^(?:where(?:'s| s| is| are)|what(?:'s| s| is)|find(?: me)?|is there) (?:the |a |an )?(?:(?:nearest|closest) (?<place>.+)|(?<place>.+?) (?:near me|near here|nearby|around here))$");

    private static bool IsAssistNoMatchAnswer(string speech) =>
        speech.Trim().TrimEnd('.').ToLowerInvariant() is "0" or "not any";

    private async Task EnsureSearchThinkingPreludeAsync(CancellationToken cancellationToken)
    {
        if (turnProgressPublisher is null) return;

        // Flush EOS + non-final LISTEN (skillID=answer) so the robot remaps to Nimbus and
        // starts Thinking_Eye_Loop_01, then begin HTTP search. Never send an interim SKILL_ACTION.
        await turnProgressPublisher.PublishSearchThinkingPreludeAsync(cancellationToken);
    }

    private async Task<WikipediaSummaryResult?> TryLookupWikipediaAsync(
        string transcript,
        CancellationToken cancellationToken,
        bool bypassCache = false)
    {
        if (wikipediaSummaryProvider is null) return null;
        if (!WikipediaLookupParser.TryParse(transcript, out var subject) ||
            string.IsNullOrWhiteSpace(subject))
            return null;

        try
        {
            return await wikipediaSummaryProvider.GetSummaryAsync(subject, cancellationToken, bypassCache);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return WikipediaSummaryResult.Unavailable();
        }
    }

    private async Task<JiboInteractionDecision?> TryBuildKnowledgeSearchDecisionAsync(
        string transcript,
        TurnContext? turn,
        CancellationToken cancellationToken)
    {
        if (knowledgeSearchService is null || !knowledgeSearchService.IsConfigured)
            return null;

        var query = NormalizeCommandPhrase(transcript).Trim();
        if (string.IsNullOrWhiteSpace(query)) return null;
        if (SkillListenOwnership.IsNonQuestionKnowledgeQuery(query)) return null;

        KnowledgeSearchResult? result;
        try
        {
            var coordinates = turn is null ? null : TryResolveWeatherCoordinates(turn);
            var latLong = coordinates is { } c
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{c.Latitude},{c.Longitude}")
                : null;
            result = await knowledgeSearchService.SearchAsync(query, latLong, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return ChitchatStateMachine.BuildKnowledgeSearchUnavailableDecision();
        }

        if (result is null)
            return ChitchatStateMachine.BuildKnowledgeSearchUnavailableDecision();

        return result.Outcome switch
        {
            KnowledgeSearchOutcome.Found when !string.IsNullOrWhiteSpace(result.AnswerText) =>
                ChitchatStateMachine.BuildKnowledgeSearchResponseDecision(
                    KnowledgeSearchSpokenReplyFormatter.FormatReply(result.AnswerText, result.BackendKind)),
            KnowledgeSearchOutcome.Unavailable =>
                ChitchatStateMachine.BuildKnowledgeSearchUnavailableDecision(),
            _ => ChitchatStateMachine.BuildKnowledgeSearchNotFoundDecision(transcript)
        };
    }

    private static bool IsWikipediaFound(WikipediaSummaryResult? result) =>
        result?.Outcome == WikipediaSummaryOutcome.Found &&
        !string.IsNullOrWhiteSpace(result.Summary);

    private static JiboInteractionDecision BuildWikipediaFoundDecision(WikipediaSummaryResult result) =>
        ChitchatStateMachine.BuildKnowledgeSearchResponseDecision(
            KnowledgeSearchSpokenReplyFormatter.FormatReply(result.Summary!, SearchBackendKind.Wikipedia));

    private static bool IsKnowledgeSearchFound(JiboInteractionDecision? decision) =>
        decision is not null &&
        string.Equals(decision.IntentName, "knowledge_search", StringComparison.OrdinalIgnoreCase);

    private static bool IsKnowledgeSearchUnavailable(JiboInteractionDecision? decision) =>
        decision is not null &&
        string.Equals(decision.IntentName, "knowledge_search_unavailable", StringComparison.OrdinalIgnoreCase);
}
