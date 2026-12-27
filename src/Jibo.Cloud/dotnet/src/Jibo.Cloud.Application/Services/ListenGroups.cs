using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Domain.Models;
using Jibo.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Application.Services;

/// <summary>
/// Robots behind one IP that heard the same "Hey Jibo" share one transcription and end-of-speech moment.
/// The same IP does not prove the same room, so text only goes to robots whose own audio holds the same speech.
/// </summary>
public sealed partial class ListenGroups(
    ListenGroupingOptions options,
    IListenGroupAudio audio,
    ISttStrategySelector sttStrategySelector,
    ILogger<ListenGroups> logger)
{
    // Longer than any hotphrase listen, so a turn never loses its group halfway.
    private static readonly TimeSpan Retention = TimeSpan.FromSeconds(60);
    // A shared transcription slower than this is abandoned and each robot transcribes its own audio.
    internal TimeSpan ShareTimeout { get; init; } = TimeSpan.FromSeconds(4);

    private readonly Lock _gate = new();
    private readonly List<Member> _members = [];
    private readonly int[] _windowsMs = options.WindowsMs ?? ListenGroupingOptions.DefaultWindowsMs;

    // shortcut: IPv4 homes only, group by /64 prefix if a robot ever connects over IPv6.
    internal void Join(string? remoteIp, CloudSession session, DateTimeOffset startUtc)
    {
        var transId = session.TurnState.TransId;
        // The robot's MAC ends every transId; tokens rotate hourly, so they cannot tell a reconnect from a second robot.
        if (string.IsNullOrEmpty(remoteIp) || transId is null || !RobotSuffix().IsMatch(transId)) return;
        var robot = transId[^12..].ToLowerInvariant();

        lock (_gate)
        {
            _members.RemoveAll(member => startUtc - member.StartUtc > Retention);
            if (_members.Any(member => ReferenceEquals(member.Session, session) && member.TransId == transId)) return;
            // The same robot starting again (reconnect) replaces its earlier start instead of counting twice.
            _members.RemoveAll(member => member.RemoteIp == remoteIp && member.Robot == robot);
            _members.Add(new Member(remoteIp, robot, session, transId, startUtc));
        }
    }

    /// <summary>True once another robot of the group ended the turn and its transcription is ready for this robot.</summary>
    internal bool HasSharedResult(CloudSession session)
    {
        lock (_gate)
            return Find(session) is { Left: false, Group: { } group } me && me.Round < group.Round &&
                   group.Result is { IsCompletedSuccessfully: true } done && done.Result?.For.Contains(me) == true;
    }

    /// <summary>
    /// The group's transcription, or null when this robot must transcribe its own audio. A robot asking again (its
    /// turn waited for more words) starts a new round with the audio received since.
    /// </summary>
    internal async Task<SttResult?> TranscribeAsync(CloudSession session, CancellationToken cancellationToken)
    {
        Member? me;
        Task<Shared?> result;
        lock (_gate)
        {
            me = Find(session);
            if (me is null || me.Left) return null;
            var group = me.Group ??= FormGroup(me);
            if (group.Members.Count(static member => !member.Left) < options.MinimumRobots) return null;
            if (me.Round == group.Round)
            {
                group.Round++;
                var members = group.Members.Where(static member => !member.Left).ToArray();
                group.Result = Task.Run(() => ShareAsync(members), CancellationToken.None);
            }

            me.Round = group.Round;
            result = group.Result!;
        }

        Shared? shared = null;
        try { shared = await result.WaitAsync(ShareTimeout, cancellationToken); }
        catch (TimeoutException) { }

        if (shared is not null && shared.For.Contains(me)) return shared.Stt;
        lock (_gate) me.Left = true;
        return null;
    }

    /// <summary>
    /// Splits starts (sorted, in ms) into groups: a start joins when ANY window covers it, measured from the group's
    /// 1st, 2nd, ... robot; otherwise it opens the next group. Returns the size of each group in order.
    /// </summary>
    internal static List<int> GroupSizes(IReadOnlyList<double> startsMs, IReadOnlyList<int> windowsMs)
    {
        var sizes = new List<int>();
        for (var first = 0; first < startsMs.Count;)
        {
            var next = first + 1;
            while (next < startsMs.Count && windowsMs.Take(next - first)
                       .Where((window, i) => startsMs[next] - startsMs[first + i] <= window).Any()) next++;
            sizes.Add(next - first);
            first = next;
        }

        return sizes;
    }

    private Member? Find(CloudSession session) => _members.Find(member =>
        ReferenceEquals(member.Session, session) && member.TransId == session.TurnState.TransId);

    // Decided from start times when the first robot finishes, so the order sockets were served in cannot change it.
    private Group FormGroup(Member me)
    {
        var nearby = _members.Where(member => member.RemoteIp == me.RemoteIp).OrderBy(member => member.StartUtc).ToArray();
        var starts = nearby.Select(member => (member.StartUtc - nearby[0].StartUtc).TotalMilliseconds).ToArray();
        var first = 0;
        foreach (var size in GroupSizes(starts, _windowsMs))
        {
            var members = nearby[first..(first += size)];
            if (!members.Contains(me)) continue;
            var group = new Group([.. members.Where(static member => member.Group is null)]);
            foreach (var member in group.Members) member.Group = group;
            return group;
        }

        return new Group([me]);
    }

    private async Task<Shared?> ShareAsync(Member[] members)
    {
        try
        {
            // Same copy as ProtocolToTurnContextMapper: the sockets keep appending and may clear meanwhile.
            var heard = members
                .Where(static member => member.Session.TurnState.TransId == member.TransId)
                .Select(static member => (Member: member, Frames: member.Session.TurnState.BufferedAudioFrames.ToArray()
                    .Where(static frame => frame is not null).ToArray()))
                .Where(static item => item.Frames.Length > 0)
                .ToArray();
            if (heard.Length < options.MinimumRobots ||
                audio.Choose([.. heard.Select(static item => item.Frames)], options.MinimumRobots) is not { } choice)
            {
                logger.LogInformation("Listen group not shared robots={Robots} withAudio={WithAudio}", members.Length, heard.Length);
                return null;
            }

            var (source, frames) = heard[choice.Source];
            var state = source.Session.TurnState;
            // Only what speech recognition reads: nothing else of the source robot's turn may reach the others.
            var turn = new TurnContext
            {
                SessionId = source.Session.SessionId,
                Attributes = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["bufferedAudioFrames"] = frames,
                    ["bufferedAudioBytes"] = frames.Sum(static frame => frame.Length),
                    ["listenRules"] = state.ListenRules,
                    ["listenAsrHints"] = state.ListenAsrHints,
                    ["audioTranscriptHint"] = state.AudioTranscriptHint
                }
            };
            // The source's live stream has already heard the words, so finishing it costs no second pass.
            if (state.IncrementalSttSession is IRemoteIncrementalSttSession live)
                turn.Attributes["remoteIncrementalSttSession"] = live;

            using var timeout = new CancellationTokenSource(ShareTimeout);
            var strategy = await sttStrategySelector.SelectAsync(turn, timeout.Token);
            var stt = await strategy.TranscribeAsync(turn, timeout.Token);
            logger.LogInformation("Listen group shared robots={Robots} sameSpeech={SameSpeech} heardWords={HeardWords}",
                members.Length, choice.Same.Count, !string.IsNullOrWhiteSpace(stt.Text));
            return string.IsNullOrWhiteSpace(stt.Text)
                ? null
                : new Shared(stt, [.. choice.Same.Select(index => heard[index].Member)]);
        }
        catch (Exception exception)
        {
            // Includes the source robot disconnecting (its live stream is disposed): everyone uses their own audio.
            logger.LogWarning(exception, "Listen group transcription failed; each robot uses its own audio");
            return null;
        }
    }

    [GeneratedRegex("-[0-9a-fA-F]{12}$")]
    private static partial Regex RobotSuffix();

    private sealed class Member(string remoteIp, string robot, CloudSession session, string transId, DateTimeOffset startUtc)
    {
        public string RemoteIp { get; } = remoteIp;
        public string Robot { get; } = robot;
        public CloudSession Session { get; } = session;
        public string TransId { get; } = transId;
        public DateTimeOffset StartUtc { get; } = startUtc;
        public Group? Group { get; set; }
        /// <summary>Last round this robot asked for.</summary>
        public int Round { get; set; }
        /// <summary>Not the same speech, or the shared result failed: this robot goes on alone.</summary>
        public bool Left { get; set; }
    }

    private sealed class Group(IReadOnlyList<Member> members)
    {
        public IReadOnlyList<Member> Members { get; } = members;
        public int Round { get; set; }
        public Task<Shared?>? Result { get; set; }
    }

    private sealed record Shared(SttResult Stt, HashSet<Member> For);
}
