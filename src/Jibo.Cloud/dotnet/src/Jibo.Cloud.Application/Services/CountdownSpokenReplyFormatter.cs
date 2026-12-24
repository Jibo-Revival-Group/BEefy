using System.Globalization;

namespace Jibo.Cloud.Application.Services;

public static class CountdownSpokenReplyFormatter
{
    public static string Format(string label, int daysUntil)
    {
        if (string.IsNullOrWhiteSpace(label))
            return "I didn't catch what you're asking about. Try asking how long until Christmas.";

        return daysUntil switch
        {
            0 => $"{label} is today.",
            1 => $"{label} is in 1 day.",
            _ => $"{label} is in {daysUntil} days."
        };
    }

    /// <summary>The clock skill's own lines for a one-day holiday (its Holiday*.mim files), for a date still to come.</summary>
    public static string[] HolidayLines(string canonicalName, DateOnly today, DateOnly date)
    {
        var name = JiboHolidayGreeting.ToRobotHoliday(canonicalName) ?? canonicalName;
        var days = date.DayNumber - today.DayNumber;
        var day = days < 7 ? date.DayOfWeek.ToString()
            : $"{date.ToString("MMMM d", CultureInfo.InvariantCulture)}{Ordinal(date.Day)}{(date.Year == today.Year ? "" : " " + date.Year)}";
        return days switch
        {
            0 =>
            [
                $"<anim name='Greetings_04' nonBlocking='true'/> <ssa cat='happy'/> It's today! <break size='0.3'/> Today is {name}.",
                $"Actually, {name} is today. <break size='0.5'/> What a coincidence. <anim name='Goodbye_01' nonBlocking='true'/> <ssa cat='happy'/>",
                "<anim name='Question_03'> Funny you should ask.</anim> <break size='0.4'/> It's today. <anim name='Goodbye_03' nonBlocking='true'/> <ssa cat='happy'/>"
            ],
            1 =>
            [
                $"<anim name='Happy_02' nonBlocking='true'/> <ssa cat='happy'/> It's tomorrow! <break size='0.5'/> {name} is just a day away.",
                $"{name} is tomorrow. <break size='0.7'/> Happy {name} eve.<anim name='Happy_02' nonBlocking='true'/> <ssa cat='happy'/>",
                $"Tomorrow is {name}. You're just in time. <break size='0.7'/> <anim name='Greetings_05' nonBlocking='true'/> <ssa cat='happy'/>",
                $"<anim name='Greetings_06' nonBlocking='true'/> <ssa cat='happy'/> It's tomorrow. <break size='0.5'/> Better get your {name} pants ready."
            ],
            < 7 =>
            [
                $"{name} is coming up really soon. <break size='.3'/> <anim name='Question_02'> It's on {day}.</anim>",
                $"{name} is on {day}. <break size='.7'/> <anim name='Yep_03' layers='body'> Get ready.</anim>"
            ],
            < 14 =>
            [
                $"{name} is just around the corner. <break size='.4'/> <anim name='Yep_01' layers='body'> It's {day}. </anim>",
                $"{name} is {day}. <break size='.6'/> <anim name='Greetings_02' nonBlocking='true'/> Just around the corner.",
                $"{name} is just a few days away. <break size='.5'/> <anim name='Greetings_02' nonBlocking='true'/> {day} to be exact."
            ],
            <= 60 =>
            [
                $"{name} is coming up on {day}.",
                $"<anim name='Youre_Welcome_02' nonBlocking='true'/> You don't have to wait long. <break size='0.3'/> It's on {day}.",
                $"<anim name='Greetings_01' nonBlocking='true'/> Coming up pretty soon. <break size='0.3'/> It's on {day}."
            ],
            _ =>
            [
                $"{name} isn't until {day}. <break size='.5'/> <anim name='Goodbye_03'> You still have a while to wait. </anim>",
                $"{name} is on {day}. <break size='0.7'/> <anim name='Goodbye_01'> You still have some time. </anim>",
                $"{name} is on {day}. <break size='0.5'/> <anim name='Greetings_02' nonBlocking='true'/> You have some time to get ready."
            ]
        };
    }

    private static string Ordinal(int day) => (day % 10, day / 10) switch { (_, 1) => "th", (1, _) => "st", (2, _) => "nd", (3, _) => "rd", _ => "th" };

    public static string FormatUnresolvedTarget()
        => "I didn't catch what you're asking about. Try asking how long until Christmas.";
}
