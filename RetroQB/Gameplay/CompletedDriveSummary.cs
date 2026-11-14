namespace RetroQB.Gameplay;

public sealed record CompletedDriveSummary(string TeamName, string Outcome, int Plays, float Yards, int Points, string Next)
{
    public string ContinueAction { get; init; } = "Continue";

    public static CompletedDriveSummary? From(FullMatchSession session)
    {
        var last = session.Drive.LastResult;
        if (last?.DriveEnded != true) return null;
        var m = session.Match;
        var pending = m.PendingPossession;
        string? kickoffReceiver = session.Timed.KickoffReceiverId;
        string nextTeam = pending?.TeamId ?? m.PossessionId;
        string next = session.Timed.Finished ? "Final"
            : kickoffReceiver != null ? $"Kickoff to {m.Team(kickoffReceiver).Definition.Name}"
            : session.Clock.Phase == ClockPhase.PeriodBreak ? $"{session.Status} | {m.Team(nextTeam).Definition.Name} ball"
            : pending != null ? $"{m.Team(nextTeam).Definition.Name} ball at the {BallSpot(m, pending)}"
            : $"{m.Team(nextTeam).Definition.Name} ball";
        string action = kickoffReceiver != null ? kickoffReceiver == m.User.Definition.Id ? "Set up the return" : "Set up the kickoff"
            : nextTeam == m.User.Definition.Id ? "Call your first play" : "Set your defense";

        if (last.Event.KickReturn is { } kick)
        {
            var team = KickResultTeam(m, last);
            return new(team.Definition.Name, DescribeKickReturn(last.Event.Reason, kick), 1, kick.ReturnYards, last.Points, next)
            { ContinueAction = action };
        }

        var plays = m.History.Reverse().Skip(1)
            .TakeWhile(p => !p.DriveEnded && p.Event.OffenseId == last.Event.OffenseId).Prepend(last).ToArray();
        string outcome = last.TurnoverOnDowns ? "TURNOVER ON DOWNS" : last.Event.Reason switch
        {
            PlayEndReason.Kickoff => "KICKOFF", PlayEndReason.Punt => "PUNT", PlayEndReason.Interception => "INTERCEPTED",
            PlayEndReason.FieldGoalMissed => "FIELD GOAL MISSED", PlayEndReason.FieldGoalGood => "FIELD GOAL GOOD",
            PlayEndReason.FieldGoalBlocked => "FIELD GOAL BLOCKED",
            PlayEndReason.Touchdown => "TOUCHDOWN", PlayEndReason.Safety => "SAFETY", _ => "DRIVE OVER"
        };
        return new(m.Team(last.Event.OffenseId).Definition.Name, outcome, plays.Length, plays.Sum(p => p.Gain),
            plays.Where(p => p.ScoringTeamId == last.Event.OffenseId).Sum(p => p.Points), next)
        { ContinueAction = action };
    }

    internal static string DescribeKickReturn(PlayEndReason reason, KickReturnResult kick)
    {
        string kickType = reason == PlayEndReason.Kickoff ? "Kickoff" : "Punt";
        if (kick.Blocked) return "Punt blocked";
        if (kick.Touchback) return $"{kickType} touchback";
        if (kick.Safety) return $"Safety on the {kickType.ToLowerInvariant()} return";
        if (kick.ReturnYards < 0) return $"{-kick.ReturnYards}-yard loss on the {kickType.ToLowerInvariant()} return";
        string suffix = kick.Touchdown ? " TD" : "";
        return $"{kick.ReturnYards}-yard {kickType.ToLowerInvariant()} return{suffix}";
    }

    internal static TeamMatchState KickResultTeam(MatchState match, PlayResolution result)
        => result.ScoringTeamId is { } scorer ? match.Team(scorer) : match.Other(result.Event.OffenseId);

    private static string BallSpot(MatchState match, NextPossession pending)
    {
        float yard = pending.Series.OwnYardLine;
        if (yard == 50) return "50";
        var territory = yard < 50 ? match.Team(pending.TeamId) : match.Other(pending.TeamId);
        return $"{territory.Definition.Name} {Math.Min(yard, 100 - yard):0}";
    }
}
