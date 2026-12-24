using Jibo.Cloud.Domain.Models;
using Jibo.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private async Task<JiboInteractionDecision> BuildHaLightsOffDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        return await BuildHaLightsDecisionAsync(
            turn,
            HomeAssistantLightCommandParser.LightAction.Off,
            "ha_lights_off",
            cancellationToken);
    }

    private async Task<JiboInteractionDecision> BuildHaLightsOnDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        return await BuildHaLightsDecisionAsync(
            turn,
            HomeAssistantLightCommandParser.LightAction.On,
            "ha_lights_on",
            cancellationToken);
    }

    private async Task<JiboInteractionDecision> BuildHaLightsDecisionAsync(
        TurnContext turn,
        HomeAssistantLightCommandParser.LightAction expectedAction,
        string intentName,
        CancellationToken cancellationToken)
    {
        if (cloudStateStore is null)
            return new JiboInteractionDecision(
                intentName,
                "Home Assistant control is not available on this server right now.");

        var (deviceId, friendlyId) = JiboIdentityResolver.Resolve(turn, cloudStateStore);
        if (homeAssistantCommandService is null)
            return new JiboInteractionDecision(intentName,
                "Home Assistant control is not available on this server right now.");

        var transcript = turn.NormalizedTranscript ?? turn.RawTranscript;
        HomeAssistantLightCommandParser.TryParse(transcript, out var lightCommand);
        var isNamed = lightCommand.Scope == HomeAssistantLightCommandParser.LightScope.Named &&
                      !string.IsNullOrWhiteSpace(lightCommand.TargetName);

        homeAssistantPendingClimateStore?.Clear(deviceId, friendlyId);

        var result = await homeAssistantCommandService.DispatchLightCommandAsync(
            turn,
            intentName,
            waitForResult: true,
            cancellationToken);

        if (result is null)
            return new JiboInteractionDecision(
                intentName,
                "I couldn't reach Home Assistant just now.");

        if (result.NeedsClarification && result.Candidates is { Count: > 0 } && homeAssistantPendingClimateStore is not null)
        {
            var entityCommand = new HomeAssistantEntityCommandParser.EntityCommand("light",
                expectedAction == HomeAssistantLightCommandParser.LightAction.On ? "turn_on" : "turn_off",
                "named", lightCommand.TargetName);
            homeAssistantPendingClimateStore.Set(friendlyId ?? deviceId ?? string.Empty,
                new HomeAssistantPendingClimateStore.PendingClimateAction(entityCommand.Action, result.Candidates,
                    EntityCommand: entityCommand));
            return new JiboInteractionDecision(intentName,
                $"Which one: {HomeAssistantEntityNameMatcher.FormatCandidateList(result.Candidates)}?");
        }

        if (result.IsNotFound && !isNamed)
            return new JiboInteractionDecision(intentName,
                result.Message == "missing_area"
                    ? "Assign me to an Area in Home Assistant so I can control my room's lights."
                    : "I couldn't find any lights in my Home Assistant Area.");

        if (result.IsNotFound)
        {
            var heard = string.IsNullOrWhiteSpace(result.HeardName)
                ? lightCommand.TargetName
                : result.HeardName;
            return new JiboInteractionDecision(
                intentName,
                $"There is no light named {heard}.");
        }

        if (!result.IsOk)
            return new JiboInteractionDecision(
                intentName,
                result.Message switch
                {
                    "pairing_required" => "My Home Assistant pairing is missing on this robot. Please pair me using the Yes or No prompt.",
                    "auth_failed" => "Home Assistant rejected my command. Please check my pairing and the server clocks.",
                    "timeout" => "Home Assistant didn't confirm the light command in time.",
                    "disconnected" => "I couldn't reach Home Assistant just now.",
                    _ => "I couldn't control the lights right now."
                });

        if (!isNamed)
            return new JiboInteractionDecision(intentName,
                expectedAction == HomeAssistantLightCommandParser.LightAction.On
                    ? "Okay, turning on the lights."
                    : "Okay, turning off the lights.");

        var matchedLabel = string.IsNullOrWhiteSpace(result.MatchedName)
            ? HomeAssistantLightCommandParser.FormatTargetForSpeech(lightCommand.TargetName)
            : result.MatchedName;
        var reply = expectedAction == HomeAssistantLightCommandParser.LightAction.On
            ? $"Okay, turning on {matchedLabel}."
            : $"Okay, turning off {matchedLabel}.";
        return new JiboInteractionDecision(intentName, reply);
    }

    private Task<JiboInteractionDecision> BuildHaClimateSetTempDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        return BuildHaClimateDecisionAsync(turn, "ha_climate_set_temp", cancellationToken);
    }

    private Task<JiboInteractionDecision> BuildHaClimateCoolDownDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        return BuildHaClimateDecisionAsync(turn, "ha_climate_cool_down", cancellationToken);
    }

    private Task<JiboInteractionDecision> BuildHaClimateWarmUpDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        return BuildHaClimateDecisionAsync(turn, "ha_climate_warm_up", cancellationToken);
    }

    private Task<JiboInteractionDecision> BuildHaClimateGetTempDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        return BuildHaClimateDecisionAsync(turn, "ha_climate_get_temp", cancellationToken);
    }

    private async Task<JiboInteractionDecision> BuildHaClimateDecisionAsync(
        TurnContext turn,
        string intentName,
        CancellationToken cancellationToken)
    {
        var transcript = turn.NormalizedTranscript ?? turn.RawTranscript;
        if (cloudStateStore is null)
            return await OrOriginalLineAsync("Home Assistant control is not available on this server right now.");

        var (deviceId, friendlyId) = JiboIdentityResolver.Resolve(turn, cloudStateStore);
        HomeAssistantClimateCommandParser.TryParse(transcript, out var climateCommand);

        if (climateCommand.Scope == HomeAssistantClimateCommandParser.ClimateScope.Named &&
            climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.SetTemperature &&
            climateCommand.Temperature is not null)
        {
            homeAssistantPendingClimateStore?.Clear(deviceId, friendlyId);
            var tempLabel =
                HomeAssistantClimateCommandParser.FormatTemperatureForSpeech(climateCommand.Temperature.Value);
            var targetLabel = HomeAssistantClimateCommandParser.FormatTargetForSpeech(climateCommand.TargetName);
            return new JiboInteractionDecision(
                intentName,
                $"Okay, setting the {targetLabel} to {tempLabel}.");
        }

        if (homeAssistantCommandService is null)
            return BuildOptimisticClimateDecision(intentName, climateCommand);

        homeAssistantPendingClimateStore?.Clear(deviceId, friendlyId);

        var result = await homeAssistantCommandService.DispatchClimateCommandAsync(
            turn,
            intentName,
            waitForResult: true,
            cancellationToken);

        if (result is null)
            return await OrOriginalLineAsync("I couldn't reach Home Assistant just now.");

        if (result.NeedsClarification &&
            result.Candidates is { Count: > 0 } &&
            homeAssistantPendingClimateStore is not null)
        {
            var action = climateCommand.Action switch
            {
                HomeAssistantClimateCommandParser.ClimateAction.CoolDown => "cool_down",
                HomeAssistantClimateCommandParser.ClimateAction.WarmUp => "warm_up",
                HomeAssistantClimateCommandParser.ClimateAction.GetTemperature => "get_temperature",
                _ => "set_temperature"
            };
            homeAssistantPendingClimateStore.Set(
                friendlyId ?? deviceId ?? "ha-local",
                new HomeAssistantPendingClimateStore.PendingClimateAction(
                    action,
                    result.Candidates.ToArray(),
                    climateCommand.Temperature?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    action is "cool_down" or "warm_up" ? "2" : null));

            var list = HomeAssistantEntityNameMatcher.FormatCandidateList(result.Candidates);
            return new JiboInteractionDecision(
                intentName,
                $"Which thermostat should I use, {list}?");
        }

        if (result.IsNotFound)
            return await OrOriginalLineAsync("I couldn't find a thermostat near me.");

        if (!result.IsOk)
            return new JiboInteractionDecision(
                intentName,
                climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.GetTemperature
                    ? "I couldn't read the temperature right now."
                    : "I couldn't adjust the temperature right now.");

        if (climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.GetTemperature)
            return BuildGetTemperatureDecision(intentName, climateCommand, result);

        return BuildOptimisticClimateDecision(intentName, climateCommand);

        // "I'm cold" with no thermostat to turn up is just talk: Jibo's own answer, not a Home Assistant error.
        async Task<JiboInteractionDecision> OrOriginalLineAsync(string problem)
        {
            var parsed = NativeGrammar.Instance.Parse((transcript ?? "").ToLowerInvariant(), ["launch"], []);
            var entry = parsed is null ? null : NativeCommandRegistry.Instance.Resolve(parsed);
            return intentName is "ha_climate_cool_down" or "ha_climate_warm_up" && IsScriptedChitchatMim(entry) &&
                   !entry!.Memo.GetProperty("mim").GetString()!.StartsWith("RA_", StringComparison.Ordinal) // requests ("turn up the heat")
                ? NativeScriptedReplies.Build(entry, parsed!, turn, await contentCache.GetCatalogAsync(cancellationToken), randomizer,
                    ResolvePreferredGreetingName(turn, ResolveGreetingPresenceProfile(turn)), TryResolveReferenceLocalTime(turn))
                : new JiboInteractionDecision(intentName, problem);
        }
    }

    private async Task<JiboInteractionDecision> BuildHaClimateClarifyDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        const string intentName = "ha_climate_clarify";
        if (cloudStateStore is null ||
            homeAssistantCommandService is null ||
            homeAssistantPendingClimateStore is null)
            return new JiboInteractionDecision(
                intentName,
                "Home Assistant control is not available on this server right now.");

        var (deviceId, friendlyId) = JiboIdentityResolver.Resolve(turn, cloudStateStore);
        var pending = homeAssistantPendingClimateStore.TryGet(deviceId, friendlyId);
        if (pending is null)
            return new JiboInteractionDecision(
                intentName,
                "I don't know which thermostat you mean.");

        var transcript = turn.NormalizedTranscript ?? turn.RawTranscript ?? string.Empty;
        if (pending.EntityCommand is not null)
            return await BuildHaEntityClarificationAsync(turn, pending, transcript, deviceId, friendlyId, cancellationToken);
        var match = HomeAssistantEntityNameMatcher.FindClosest(transcript, pending.Candidates);
        if (match is null)
        {
            var list = HomeAssistantEntityNameMatcher.FormatCandidateList(pending.Candidates);
            var heard = transcript.Trim();
            if (string.IsNullOrWhiteSpace(heard))
                heard = "that";
            return new JiboInteractionDecision(
                intentName,
                $"I don't see a thermostat called {heard}. Which one: {list}?");
        }

        var result = await homeAssistantCommandService.DispatchClimateApplyEntityAsync(
            turn,
            match.EntityId,
            pending.Action,
            pending.Temperature,
            pending.Delta,
            cancellationToken);

        homeAssistantPendingClimateStore.Clear(deviceId, friendlyId);

        if (result is null || !result.IsOk)
            return new JiboInteractionDecision(
                intentName,
                pending.Action == "get_temperature"
                    ? "I couldn't read that thermostat right now."
                    : "I couldn't adjust that thermostat right now.");

        var name = string.IsNullOrWhiteSpace(result.MatchedName) ? match.Name : result.MatchedName;
        if (pending.Action == "get_temperature")
            return BuildGetTemperatureDecision(intentName, default, result, matchedNameOverride: name);

        if (pending.Action == "set_temperature" && !string.IsNullOrWhiteSpace(pending.Temperature))
        {
            var tempLabel = HomeAssistantClimateCommandParser.FormatTemperatureForSpeech(
                decimal.Parse(pending.Temperature, System.Globalization.CultureInfo.InvariantCulture));
            return new JiboInteractionDecision(
                intentName,
                $"Okay, setting the {name} to {tempLabel}.");
        }

        if (pending.Action == "cool_down")
            return new JiboInteractionDecision(intentName, $"Okay, I'll cool things down with the {name}.");

        if (pending.Action == "warm_up")
            return new JiboInteractionDecision(intentName, $"Okay, I'll warm things up with the {name}.");

        return new JiboInteractionDecision(intentName, $"Okay, I'll use the {name}.");
    }

    private bool ShouldTreatAsHaClimateClarify(TurnContext turn, string loweredTranscript, string semanticIntent)
    {
        if (homeAssistantPendingClimateStore is null || cloudStateStore is null)
            return false;

        if (string.Equals(semanticIntent, "ha_entity_control", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(semanticIntent, "ha_lights_on", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(semanticIntent, "ha_lights_off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(semanticIntent, "ha_climate_set_temp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(semanticIntent, "ha_climate_cool_down", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(semanticIntent, "ha_climate_warm_up", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(semanticIntent, "ha_climate_get_temp", StringComparison.OrdinalIgnoreCase))
            return false;

        var (deviceId, friendlyId) = JiboIdentityResolver.Resolve(turn, cloudStateStore);
        var pending = homeAssistantPendingClimateStore.TryGet(deviceId, friendlyId);
        if (pending is null) return false;
        if (pending.EntityCommand is not null && semanticIntent != "chat")
        {
            homeAssistantPendingClimateStore.Clear(deviceId, friendlyId);
            return false;
        }

        if (string.IsNullOrWhiteSpace(loweredTranscript)) return false;
        if (TranscriptHeuristics.IsLikelyPromptEchoTranscript(loweredTranscript)) return false;

        return true;
    }

    private static JiboInteractionDecision BuildGetTemperatureDecision(
        string intentName,
        HomeAssistantClimateCommandParser.ClimateCommand climateCommand,
        HomeAssistantCommandResult result,
        string? matchedNameOverride = null)
    {
        if (result.CurrentTemperature is null)
        {
            return new JiboInteractionDecision(
                intentName,
                "I couldn't read the temperature right now.");
        }

        var tempLabel =
            HomeAssistantClimateCommandParser.FormatTemperatureForSpeech(result.CurrentTemperature.Value);
        var matchedName = matchedNameOverride ?? result.MatchedName;

        if (climateCommand.Scope == HomeAssistantClimateCommandParser.ClimateScope.Named ||
            !string.IsNullOrWhiteSpace(matchedNameOverride))
        {
            var targetLabel = string.IsNullOrWhiteSpace(matchedName)
                ? HomeAssistantClimateCommandParser.FormatTargetForSpeech(climateCommand.TargetName)
                : matchedName;
            return new JiboInteractionDecision(
                intentName,
                $"It's {tempLabel} on the {targetLabel}.");
        }

        return new JiboInteractionDecision(
            intentName,
            $"It's {tempLabel} in here.");
    }

    private static JiboInteractionDecision BuildOptimisticClimateDecision(
        string intentName,
        HomeAssistantClimateCommandParser.ClimateCommand climateCommand)
    {
        if (climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.GetTemperature)
        {
            if (climateCommand.Scope == HomeAssistantClimateCommandParser.ClimateScope.Named &&
                !string.IsNullOrWhiteSpace(climateCommand.TargetName))
            {
                var targetLabel = HomeAssistantClimateCommandParser.FormatTargetForSpeech(climateCommand.TargetName);
                return new JiboInteractionDecision(
                    intentName,
                    $"Okay, I'll check the {targetLabel}.");
            }

            return new JiboInteractionDecision(intentName, "Okay, I'll check the temperature.");
        }

        if (climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.SetTemperature &&
            climateCommand.Temperature is not null)
        {
            var tempLabel =
                HomeAssistantClimateCommandParser.FormatTemperatureForSpeech(climateCommand.Temperature.Value);
            if (climateCommand.Scope == HomeAssistantClimateCommandParser.ClimateScope.Named &&
                !string.IsNullOrWhiteSpace(climateCommand.TargetName))
            {
                var targetLabel = HomeAssistantClimateCommandParser.FormatTargetForSpeech(climateCommand.TargetName);
                return new JiboInteractionDecision(
                    intentName,
                    $"Okay, setting the {targetLabel} to {tempLabel}.");
            }

            return new JiboInteractionDecision(
                intentName,
                $"Okay, setting the temperature to {tempLabel}.");
        }

        if (climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.CoolDown)
            return new JiboInteractionDecision(intentName, "Okay, I'll cool things down a bit.");

        if (climateCommand.Action == HomeAssistantClimateCommandParser.ClimateAction.WarmUp)
            return new JiboInteractionDecision(intentName, "Okay, I'll warm things up a bit.");

        return intentName switch
        {
            "ha_climate_cool_down" => new JiboInteractionDecision(intentName, "Okay, I'll cool things down a bit."),
            "ha_climate_warm_up" => new JiboInteractionDecision(intentName, "Okay, I'll warm things up a bit."),
            "ha_climate_get_temp" => new JiboInteractionDecision(intentName, "Okay, I'll check the temperature."),
            _ => new JiboInteractionDecision(intentName, "Okay, I'll adjust the temperature.")
        };
    }
}
