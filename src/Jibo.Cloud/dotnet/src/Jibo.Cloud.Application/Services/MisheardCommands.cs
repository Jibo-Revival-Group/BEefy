using System.Text.RegularExpressions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

/// <summary>
/// Whole-utterance repairs for commands the speech recognizer mishears or cuts off, taken from
/// prod transcripts where the person repeated the command right after (e.g. "twark" then "twerk",
/// "place no halation" then "play the song snow halation"). Deterministic, so it works while the
/// Jev classifier is unavailable. Only for Hey Jibo turns; skill-owned listens keep what was heard.
/// </summary>
public static class MisheardCommands
{
    private const string TwerkSounds =
        "twerk|twark|twerek|twick|twic|tweck|tark|turk|torp|tweerk|twirk|twke|twurk|work|to work|twer work|oh work|her work|twirk\\w*|twerq\\w*";

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        // twerk: "twark", "to work", "can you to work", "can you turk"
        // "can you work" is a real question with its own answer, so a lead only goes with the twerk-only sounds.
        (Rx($@"^(?<lead>(?:can|could|will|would) you (?:please )?|do (?:a|the) )(?:{TwerkSounds})$".Replace("|work|", "|")), "${lead}twerk"),
        (Rx($@"^(?:{TwerkSounds})$"), "twerk"),
        // play: "place no halation", "blay sky fall by adele", "lay a song", "pleadel sky fall"
        (Rx(@"^(?:place|blay|plate) (?<rest>.+)$"), "play ${rest}"),
        (Rx(@"^lay (?<rest>(?:a|some|the|me|my|music) ?.*)$"), "play ${rest}"),
        (Rx(@"^pleadel (?<rest>.+)$"), "play adele ${rest}"),
        (Rx(@"^make (?:some )?music$"), "play some music"),
        // "shuffle my music" was chitchat; send it where "play some music" goes (the robot plays the owner's Plex there when linked).
        (Rx(@"^shuffle (?:(?:my|some|all|the|of) )*(?:music|songs)$"), "play some music"),
        // time: "the time is it", "but time is it", "where time is it", "why is the time", "was the time"
        (Rx(@"^(?:(?:the|but|where|was|what) )?time is(?: it)?$"), "what time is it"),
        (Rx(@"^(?:(?:why|where|was) is the time(?: \w+)?|was the time)$"), "what time is it"),
        // pizza: "make a peter", "eat a peter", "make another peteza", "make a piece of for yourself", "made me a pizza"
        (Rx(@"^(?:make|made|eat)(?: me| us)? (?:a|another|one more) (?:peter|pita|pet\w*za|piece of(?: for yourself)?|pizza)$"), "make a pizza"),
        // snow globe: "b a snow globe", "be a snow gulb", "become a snow globe", "bs no globe", "turn into a snow blow"
        (Rx(@"^(?:b|be|bee|via|i did via) (?:a )?snow(?: g\w*)?(?: please| then)?$"), "be a snow globe"),
        (Rx(@"^(?:c |see )?(?:become|turn into|b at|be at) (?:a )?snow(?: g\w*| blow)?(?: please| then)?$|^(?:bs|b is|be is) no globe$|^snow globe$"), "be a snow globe"),
        // 2001: "open the pond bay doors", "open the podbe doors hal", "closed the bombay doors"
        (Rx(@"^(?:open|close|closed) (?:the )?(?:po\w* |pa\w* )?(?:bay|bombay|podbe|pod bay) doors?(?: hal| for me)?$"), "open the pod bay doors"),
        // monsters: "search for monsters" is always followed by "look for monsters"
        (Rx(@"^(?:search|book|hook|looking|check) for monsters$"), "look for monsters"),
        // updates: "check burrup dates", "check for abdates", "wanna check for backups", "are you up to date"
        (Rx(@"^(?:(?:do you )?wanna )?check (?:for )?(?:burrup dates|abdates|up dates|backups)$"), "check for updates"),
        (Rx(@"^(?:are you up to date|did you (?:ever do|get) (?:the|an|your) update|did you get upgraded)$"), "check for updates"),
        // songs: "seeing daisy bell again", "same daisy", "singh still alive", "sinks they is still alive"
        (Rx(@"^(?:up )?(?:seeing|sing|same) daisy(?: bell)?(?: again)?$|^daisy daisy$"), "sing daisy bell"),
        (Rx(@"^(?:singh|sing|sings|sinks they is|sinks|singing) still alive$"), "sing still alive"),
        // chat: "uh let's let's chat", "well let's chat", "are you still let's chat", "activate agent mode"
        (Rx(@"^(?:well |are you still )?let's (?:let's |cha let's )?chat$|^activate agent(?: mode)?$|^chat mode$"), "let's chat"),
        // fingers: "hemming fingers am i holding up"
        (Rx(@"^\w+ fingers am i holding up$"), "how many fingers am i holding up"),
        (Rx(@"^park like a (?<animal>\w+)$"), "bark like a ${animal}"),
        (Rx(@"^roll the ice$"), "roll the dice"),
        (Rx(@"^ply out the snow$"), "plow the snow"),
        (Rx(@"^(?:look on me and )?identify me$"), "who am i"),
        (Rx(@"^(?:open )?(?:the )?setting'?s menu$"), "open settings"),
        // coin: "flipper coin", "answer tales"
        (Rx(@"^flipper coin$"), "flip a coin"),
        (Rx(@"^answer (?:tails?|tales)$"), "heads or tails"),
        // talk to google/alexa: "talk to goog", "talk to googall assist", "yes we'll talk to alexe"
        (Rx(@"^(?:(?:yes|okay|ok) )?(?:(?:we'll|we ll|let's|lets|let s) )?talk to goog\w*(?: assist\w*)?$"), "talk to google"),
        (Rx(@"^(?:(?:yes|okay|ok) )?(?:(?:we'll|we ll|let's|lets|let s) )?talk to alex\w*$"), "talk to alexa"),
        // halloween: "happy hollowayne", "happy howowen", "happy hollo wean"
        (Rx(@"^happy (?:hollo|howo|hallo|holla)\w*(?: wean| ween)?$"), "happy halloween"),
        // weather heard as "whether"
        (Rx(@"^(?:whether|the whether)$"), "weather"),
        (Rx(@"^(?:what's |what is |how's )?the temperature outside$"), "what's the temperature outside"),
        // asking for the skills list opens the menu that lists them
        (Rx(@"^(?:show me|open|what are) (?:your|my|the|all) skills$|^(?:what skills do you have|open skills)$"), "open the menu"),
        (Rx(@"^show me your skill(?: list)?$|^show me the menu$|^go home$"), "open the menu"),
        // "play my report" was a song search
        (Rx(@"^(?:(?:can|could) you )?(?:play|read|read me|give me|tell me) my (?:(?:personal|daily|morning) )?(?:report|briefing)$"), "personal report"),
        // "what time is it supposed to rain" told the time
        (Rx(@"^(?:what time|when) (?:is it (?:supposed|going) to|is it gonna|will it) (?<what>rain|snow)(?<rest> .+)?$"), "is it going to ${what}${rest}"),
        // The original grammar sent umbrella questions to the weather, but its rule only matched "do i we need umbrella".
        (Rx(@"^(?:do|will|should) (?:i|we) (?:need|want|need to bring|need to take|bring|take|grab) (?:an |my |our )?umbrellas?(?<rest> today| tonight| tomorrow)?$"), "is it going to rain${rest}"),
        (Rx(@"^(?:what's|what is) the temp(?:erature)?(?: right now| now| today)?$|^how (?:cold|hot|warm) is it (?:outside|out|today)(?: right now| today)?$"),
            "what's the temperature outside"),
        (Rx(@"^is your (?:software|system) up to date$"), "check for updates"),
        // An alarm some time from now is a timer; the alarm parser only takes clock times.
        (Rx(@"^set (?:an |the )?alarm (?:in|for) (?<time>.+ (?:second|minute|hour)s?)(?: from now)?$"), "set a timer for ${time}"),
        (Rx(@"^(?:(?:can|could) you )?(?:turn|set) (?:up )?(?:the|your) volume (?:up )?to (?:the )?(?:max|maximum|full)$"), "set volume to ten"),
        (Rx(@"^toss (?:the|a) coin$"), "flip a coin"),
        (Rx(@"^roll (?:a d|ad|d) (?<sides>[a-z]+)$"), "roll a ${sides} sided die"),
        // The search takes the question itself.
        (Rx(@"^(?:(?:can|could) you )?(?:search|look up(?: on)?|look on) the (?:internet|web) (?:for )?(?<question>(?:who|what|when|where|why|how)\b.+)$"), "${question}"),
        (Rx(@"^(?:(?:can|could) you )?(?:search|look up(?: on)?|look on) the (?:internet|web) (?:for )?(?<subject>(?!for$).+)$"), "look up ${subject}"),
        // cut off at the end
        (Rx(@"^slee$"), "sleep"),
        (Rx(@"^go to sle\w*$"), "go to sleep"),
        (Rx(@"^(?:give me my |my )?personal rep\w*$"), "personal report"),
        (Rx(@"^what's on my calend\w*$|^what s on my calend\w*$"), "what's on my calendar")
    ];

    /// <summary>The repaired command, or null when <paramref name="transcript"/> is not a known mishearing.</summary>
    public static string? Repair(string? transcript)
    {
        var text = TranscriptTextNormalizer.NormalizeLooseText(transcript);
        text = TranscriptTextNormalizer.StripLeadingPhrases(text, "hey jibo", "hey jebo", "hey jivo", "jibo", "uh", "um");
        if (text.Length == 0 || text.Length > 80) return null;

        foreach (var (pattern, replacement) in Rules)
        {
            var match = pattern.Match(text);
            if (!match.Success) continue;
            var repaired = match.Result(replacement).Trim();
            return repaired == text ? null : repaired;
        }

        return null;
    }

    /// <summary>The same turn with its transcript repaired (the heard text stays in RawTranscript).</summary>
    public static TurnContext Apply(TurnContext turn)
    {
        if (SkillListenOwnership.IsSkillOwnedListen(turn) || AgentModeRouting.IsConversation(turn)) return turn;
        var repaired = Repair(turn.NormalizedTranscript ?? turn.RawTranscript);
        if (repaired is null) return turn;

        turn.Attributes["stt:misheardTranscript"] = turn.NormalizedTranscript ?? turn.RawTranscript;
        return new TurnContext
        {
            TurnId = turn.TurnId,
            SessionId = turn.SessionId,
            TimestampUtc = turn.TimestampUtc,
            InputMode = turn.InputMode,
            SourceKind = turn.SourceKind,
            WakePhrase = turn.WakePhrase,
            RawTranscript = turn.RawTranscript,
            NormalizedTranscript = repaired,
            DeviceId = turn.DeviceId,
            HostName = turn.HostName,
            RequestId = turn.RequestId,
            ProtocolService = turn.ProtocolService,
            ProtocolOperation = turn.ProtocolOperation,
            FirmwareVersion = turn.FirmwareVersion,
            ApplicationVersion = turn.ApplicationVersion,
            Locale = turn.Locale,
            TimeZone = turn.TimeZone,
            IsFollowUpEligible = turn.IsFollowUpEligible,
            Attributes = turn.Attributes
        };
    }

    private static Regex Rx(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));
}
