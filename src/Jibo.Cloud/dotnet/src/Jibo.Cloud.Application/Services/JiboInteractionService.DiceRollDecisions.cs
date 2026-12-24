using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private JiboInteractionDecision BuildRollDiceDecision(TurnContext turn, JiboExperienceCatalog catalog, string transcript)
    {
        if (!RollDiceCommandParser.TryParse(transcript, out var query) ||
            !RollDiceCommandParser.IsValidSideCount(query.Sides))
        {
            return new JiboInteractionDecision(
                "roll_dice",
                DiceRollSpokenReplyFormatter.FormatInvalidSides());
        }

        // Ordinary dice are Jibo's own, with their animation and remarks ("the dice" are two); other dice are 5x1's.
        if (query.Sides == 6)
            return BuildOriginalMimDecision(turn, catalog, Regex.IsMatch(transcript, @"\b(?:the|your|some) dice\b", RegexOptions.IgnoreCase)
                ? "RA_JBO_RollTwoDice" : "RA_JBO_RollOneDie") with { IntentName = "roll_dice" };

        return new JiboInteractionDecision(
            "roll_dice",
            DiceRollSpokenReplyFormatter.Format(query.Sides, DiceRoller.Roll(randomizer, query.Sides)));
    }
}
