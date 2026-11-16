using System.Numerics;
using Raylib_cs;
using RetroQB.Gameplay;
using RetroQB.Entities;
using RetroQB.Gameplay.Replay;
using RetroQB.AI;

namespace RetroQB.Rendering;

public sealed class FullMatchRenderer
{
    private readonly FieldRenderer _field = new();
    private readonly TimedScoreboardRenderer _scoreboard = new();
    public void Draw(FullMatchSession session, TimedSeason? season = null, bool returnToMenu = false)
    {
        bool previous = Constants.OffenseDownScreen;
        Constants.OffenseDownScreen = session.Replay.Clip?.MatchContext is { } replay
            ? replay.OffenseId != replay.UserId : session.Drive.PreparedOffenseId != session.Match.User.Definition.Id;
        try { DrawMatch(session, season, returnToMenu); }
        finally { Constants.OffenseDownScreen = previous; }
    }

    private void DrawMatch(FullMatchSession session, TimedSeason? season, bool returnToMenu)
    {
        var d = session.Drive; var m = session.Match; var c = session.Clock;
        var frame = session.Replay.CurrentFrame; var recorded = session.Replay.Clip?.MatchContext;
        var offense = TeamCatalog.Get(recorded?.OffenseId ?? d.PreparedOffenseId);
        var defense = TeamCatalog.Get(recorded?.DefenseId ?? m.Other(d.PreparedOffenseId).Definition.Id);
        bool defending = recorded != null ? recorded.ControlledDefender != null : d.Execution.Control.HumanOnDefense;
        var assignment = recorded?.Assignments ?? d.SelectedDefense;
        Constants.UpdateFieldRect(); Raylib.ClearBackground(Palette.Background);
        var scored = d.LastResult is { Points: > 0 } result ? result : null;
        bool homeCheers = scored?.ScoringTeamId == m.User.Definition.Id;
        float celebration = scored == null ? 0 : Math.Clamp(1 - (float)session.PresentationSeconds / 3, 0, 1);
        var crowd = new CrowdBackdropState(homeCheers ? celebration : .25f, homeCheers ? .25f : celebration, .35f + celebration * .6f,
            homeCheers ? m.User.Definition.Name.ToUpperInvariant() : "", celebration, .5f, .5f,
            (float)session.PresentationSeconds, celebration, .5f, homeCheers, (float)(180 - c.RemainingSeconds));
        _field.DrawField(frame?.LineOfScrimmage ?? d.Plays.LineOfScrimmage, frame?.FirstDownLine ?? d.Plays.FirstDownLine,
            m.User.Definition.Name, m.User.Definition.PrimaryColor, m.Opponent.Definition.Name, m.Opponent.Definition.PrimaryColor, recorded?.Stage ?? m.Stage,
            frame != null ? default : crowd, frame?.Down ?? m.Series.Down, showPlayMarkers: frame != null || session.SpecialTeams == null);
        if (frame != null)
        {
            foreach (var actor in new[] { frame.Quarterback }.Concat(frame.Receivers).Concat(frame.Blockers).Concat(frame.Defenders))
                PixelPlayerRenderer.Draw(Constants.WorldToScreen(actor.Position), actor.Velocity, actor.Glyph, actor.Color, actor.Visual);
            ReplayActorFrame? holder = FindBallHolder(frame);
            float ballHeight = GetBallArcHeight(frame.Ball);
            FootballRenderer.DrawGroundShadow(frame.Ball.Position, frame.Ball.State, ballHeight);
            FootballRenderer.Draw(frame.Ball.Position, frame.Ball.Velocity, frame.Ball.State,
                ballHeight, frame.Ball.AirTime, holder?.Position, holder?.Velocity, holder?.Visual ?? default);
            Vector2 controlled = (frame.ControlledDefender?.Index ?? recorded?.ControlledIndex) is >= 0 and var index && index < frame.Defenders.Count
                ? frame.Defenders[index].Position : frame.Receivers.Where(r => r.Id == frame.Ball.HolderId)
                    .Select(r => r.Position).DefaultIfEmpty(frame.Quarterback.Position).First();
            GameplayHud.ControlRing(controlled, 13);
        }
        else if (session.SpecialTeams is { } teams)
            SpecialTeamsRenderer.Draw(teams, offense.PrimaryColor, defense.PrimaryColor, session.UserReceivingKick, session.HandoffHighlight);
        else if (session.Kick != null)
        {
            FieldGoalRenderer.DrawOnField(session.Kick, d.Plays.LineOfScrimmage, offense.PrimaryColor, defense.PrimaryColor);
            if (session.Kick.Phase == KickPhase.Snap && session.Kick.BlockRush is { } rush)
                SpecialTeamsRenderer.DrawBlocker(rush, defense.PrimaryColor);
        }
        else
        {
            if (!d.Live && d.LastResult == null && defending)
            {
                var rect = Constants.FieldRect;
                Raylib.BeginScissorMode((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                DefensivePlayDiagram.Draw(d.CompiledPlan, assignment, Constants.WorldToScreen, controlledSlot: d.Linebacker.Slot);
                Raylib.EndScissorMode();
            }
            if (!d.Live && d.LastResult == null && !defending)
            {
                var rect = Constants.FieldRect;
                Raylib.BeginScissorMode((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                RetroQB.Gameplay.Controllers.DrawingController.DrawRouteOverlay(d.Actors.Receivers, d.Actors.Blockers, d.Plays);
                Raylib.EndScissorMode();
            }
            foreach (var actor in d.Players) actor.Draw();
            d.Actors.Ball.Draw();
            GameplayHud.ControlRing(defending ? d.Linebacker.Position : d.Actors.Ball.Holder?.Position ?? d.Actors.Qb.Position,
                13, session.HandoffHighlight);
            if (!defending) DrawReceiverLabels(d);
        }
        if (defending && (frame != null || d.Live) && ShowsScrimmageCoverage(session)) DefensivePlayRenderer.DrawCoverage(recorded?.CompiledPlan ?? (frame == null ? d.CompiledPlan : null),
            frame?.DefensiveDecision ?? (frame == null ? d.Execution.DefenseRuntime?.Current : null),
            frame == null ? d.Linebacker.Slot : frame.ControlledDefender?.Slot ?? recorded?.ControlledDefender);
        var summary = frame == null ? CompletedDriveSummary.From(session) : null;
        MatchPlayPanelRenderer.Draw(session, defending, season?.Complete == true && frame == null, summary);
        _scoreboard.Draw(session);
        if (session.ShowStatistics) DrawStatistics(session, season);
        else if (season?.Pregame == true) DrawPregame(season);
        else if (frame == null)
        {
            if (season?.Complete == true) DrawSeasonFinish(season, returnToMenu);
            else if (season != null && session.Timed.Finished) DrawSeasonResult(season);
            else if (session.IsQuarterBreak || session.IsRegulationEnd || session.DelayPenaltyYards != null) DrawMatchNotice(session);
            else if (summary != null) DrawDriveSummary(session, summary);
            else if (MatchHudPresentation.Selecting(session))
            {
                if (session.DefensiveBrowserCursor.HasValue)
                {
                    if (session.UserDefendingKick) PlaybookBrowserRenderer.DrawKickDefense(session);
                    else if (session.Action == MatchAction.Scrimmage) PlaybookBrowserRenderer.DrawDefense(session);
                }
                else if (session.Action == MatchAction.Scrimmage && session.Browser.IsOpen) PlaybookBrowserRenderer.Draw(session.Browser, playSeconds: c.PlaySeconds,
                    timeoutNotice: session.TimeoutNotice, timeouts: session.UserTimeouts);
            }
        }
        if (!session.ShowStatistics && (c.Suspension & (ClockSuspension.Pause | ClockSuspension.FocusLoss)) != 0)
        {
            var pause = OverlayChromeRenderer.DrawWindowCentered(460, 190, Palette.PanelLine, OverlayVariant.Modal, 40, 40);
            var text = new HudContent(new(pause.X + 8, pause.Y + 8, pause.Width - 16, pause.Height - 16), HudLayout.Current);
            text.Y = pause.Y + 30;
            text.Line("PAUSED", size: 26);
            text.Wrapped((c.Suspension & ClockSuspension.FocusLoss) != 0 ? "Return to the game window to continue." : "Esc: resume | Tab: statistics", Palette.Muted);
            text.Line("Game and preparation clocks are suspended.", Palette.Muted, HudLayout.Current.Hint);
        }
    }

    internal static bool ShowsScrimmageCoverage(FullMatchSession session)
        => session.Replay.CurrentFrame != null || session.Action == MatchAction.Scrimmage
            && session.SpecialTeams == null && session.Kick == null;

    internal static string SidebarControls(FullMatchSession session, bool defending)
        => MatchPlayPanelRenderer.Controls(session, defending, summary: CompletedDriveSummary.From(session));

    private static void DrawMatchNotice(FullMatchSession session)
    {
        bool halftime = session.IsHalftime;
        bool quarterBreak = session.IsQuarterBreak || session.IsRegulationEnd;
        Color accent = quarterBreak ? Palette.Cyan : Palette.Gold;
        var panel = OverlayChromeRenderer.DrawWindowCentered(620, 340, accent, OverlayVariant.Modal, 40, 40);
        var text = new HudContent(new(panel.X + 10, panel.Y, panel.Width - 20, panel.Height), HudLayout.Current,
            bottom: panel.Y + panel.Height - 64);
        text.Y = panel.Y + 28;
        text.Line(quarterBreak ? session.Status : "DELAY OF GAME", accent, 32);
        text.Y += 12;
        if (halftime)
        {
            text.Wrapped($"{session.Match.User.Definition.Name}: {session.Match.User.Score}", size: 22, maxLines: 2);
            text.Wrapped($"{session.Match.Opponent.Definition.Name}: {session.Match.Opponent.Score}", size: 22, maxLines: 2);
            text.Y += 10;
            text.Wrapped($"{session.Match.Team(session.Match.SecondHalfReceiverId).Definition.Name} receives to start the second half.", size: 18);
            text.Line("Both teams have three timeouts for the second half.", Palette.Muted, 15);
        }
        else if (quarterBreak)
        {
            text.Wrapped(ScoreLine(session.Match), size: 20);
            text.Line("The game clock is stopped.", size: 19);
            text.Wrapped(session.IsRegulationEnd ? "The score is tied. Each team gets a possession in overtime."
                : "Choose your next play when the quarter begins.", Palette.Muted, size: 17);
        }
        else
        {
            float yards = session.DelayPenaltyYards!.Value;
            text.Line(yards < 5 ? "HALF THE DISTANCE TO THE GOAL" : "5 YARD PENALTY", Palette.Gold, 24);
            text.Wrapped($"{session.Match.Offense.Definition.Name} let the play clock expire.", size: 20);
            text.Wrapped($"Ball moved back {yards:0.##} yards. Repeat down {session.Match.Series.Down}.", size: 20);
            text.Line($"{session.Match.Series.Distance:0.##} yards to go.", Palette.White, 20);
        }
        text.Y = panel.Y + panel.Height - 48;
        // Use the full panel bounds for the persistent acknowledgement prompt.
        string prompt = halftime ? "Space: start second half" : session.IsRegulationEnd ? "Space: start overtime"
            : quarterBreak ? $"Space: start {session.Clock.PeriodLabel}" : "Space: acknowledge penalty";
        GameplayHud.Text(prompt, text.X, text.Y,
            text.Width, 20, accent);
    }

    private static void DrawDriveSummary(FullMatchSession session, CompletedDriveSummary summary)
    {
        bool kick = session.Drive.LastResult!.Event.KickReturn != null;
        var panel = OverlayChromeRenderer.DrawWindowCentered(620, 290, Palette.Gold, OverlayVariant.Modal, 40, 40);
        var text = new HudContent(new(panel.X + 8, panel.Y, panel.Width - 16, panel.Height), HudLayout.Current)
        { Y = panel.Y + 26 };
        text.Line($"{summary.TeamName.ToUpperInvariant()} | {(kick ? "KICK RESULT" : "DRIVE RESULT")}", Palette.Cyan, 16);
        text.Y += 12;
        text.Wrapped(summary.Outcome.ToUpperInvariant(), Palette.Gold, 2, 27);
        text.Y += 8;
        if (kick) text.Line(ScoreLine(session.Match), size: 20);
        else text.Line($"{summary.Plays} {(summary.Plays == 1 ? "PLAY" : "PLAYS")}   {summary.Yards:0} YARDS   {summary.Points} POINTS", size: 20);
        if (!session.Timed.Finished) text.Wrapped($"Next: {summary.Next}", maxLines: 2, size: 18);

        text.Y = panel.Y + panel.Height - 66;
        if (!session.Timed.Finished) text.Line($"Space: {summary.ContinueAction}", Palette.Gold, 20);
        string replay = kick ? "F: Replay last scrimmage play" : "F: Replay";
        text.Line(session.Drive.LastReplay != null ? $"{replay} | Tab: Stats" : "Tab: Stats", Palette.Muted);
    }

    private static void DrawReceiverLabels(DefensiveDrive drive)
    {
        var field = Constants.FieldRect;
        var labels = new List<Rectangle>();
        foreach (var receiver in drive.Actors.Receivers.Where(r => r.Eligible))
        {
            var point = Constants.WorldToScreen(receiver.Position);
            string label = drive.ReceiverLabel(receiver.Index);
            int width = Raylib.MeasureText(label, 14) + 6;
            Rectangle box = default;
            foreach (var offset in new[] { new Vector2(9, -23), new Vector2(-width - 9, -23), new Vector2(9, 12), new Vector2(-width - 9, 12), new Vector2(9, -43) })
            {
                box = new(Math.Clamp(point.X + offset.X, field.X + 2, field.X + field.Width - width - 2),
                    Math.Clamp(point.Y + offset.Y, field.Y + 2, field.Y + field.Height - 20), width, 18);
                if (!labels.Any(r => Raylib.CheckCollisionRecs(r, box))) break;
            }
            labels.Add(box);
            Raylib.DrawRectangleRec(box, Palette.HudSurface);
            Raylib.DrawText(label, (int)box.X + 3, (int)box.Y + 2, 14, PlayDiagramStyle.Receiver(receiver.Index));
        }
    }

    private static ReplayActorFrame? FindBallHolder(ReplayFrame frame)
    {
        if (frame.Ball.State == BallState.HeldByQB && frame.Quarterback.Id == frame.Ball.HolderId)
            return frame.Quarterback;
        if (frame.Ball.State == BallState.HeldByReceiver)
            foreach (var receiver in frame.Receivers)
                if (receiver.Id == frame.Ball.HolderId) return receiver;
        return null;
    }

    private static float GetBallArcHeight(ReplayBallFrame ball)
    {
        if (ball.State != BallState.InAir || ball.ArcApexHeight <= 0f) return 0f;
        float progress = ball.IntendedDistance > 0.01f
            ? Math.Clamp(Vector2.Distance(ball.ThrowStart, ball.Position) / ball.IntendedDistance, 0f, 1f)
            : 1f;
        return ball.ArcApexHeight * 4f * progress * (1f - progress);
    }

    private static void DrawStatistics(FullMatchSession session, TimedSeason? season)
    {
        var layout = HudLayout.Current;
        var panel = OverlayChromeRenderer.DrawWindowCentered(Math.Min(1200, layout.ScreenWidth - 40),
            Math.Min(800, layout.ScreenHeight - 40), Palette.PanelLine, OverlayVariant.Modal, 40, 40);
        GameplayHud.Text("MATCH STATISTICS", panel.X + 24, panel.Y + 22, panel.Width - 48, 22);
        int width = (panel.Width - 64) / 2;
        int x = panel.X + 24;
        foreach (var team in new[] { session.Match.User, session.Match.Opponent })
        {
            var offense = team.Stats; var defense = team.DefenseStats;
            Raylib.DrawRectangle(x, panel.Y + 62, width, 3, team.Definition.PrimaryColor);
            var text = new HudContent(new(x - 14, panel.Y + 62, width + 28, panel.Height - 120), layout) { Y = panel.Y + 76 };
            text.Line($"{team.Definition.Name}  {team.Score}", size: 20);
            text.Section("OFFENSE");
            text.Line($"Passing: {offense.Qb.Completions}/{offense.Qb.Attempts}, {offense.Qb.PassYards} yd");
            text.Line($"Pass TD: {offense.Qb.PassTds} | INT: {offense.Qb.Interceptions}");
            text.Line($"Sacks allowed: {offense.Qb.Sacks}");
            text.Line($"QB rush: {offense.Qb.RushAttempts} for {offense.Qb.RushYards} yd");
            text.Line($"RB rush: {offense.Rb.Attempts} for {offense.Rb.Yards} yd");
            text.Section("DEFENSE");
            text.Line($"Tackles: {defense.Tackles} | Controlled LB: {defense.ControlledTackles}");
            text.Line($"Sacks: {defense.Sacks} | INT: {defense.Interceptions} | PD: {defense.PassesDefended}");
            text.Line($"Allowed: {defense.TouchdownsAllowed} TD | {defense.YardsAllowed} yd");
            text.Line($"Points allowed: {defense.PointsAllowed}");
            text.Line($"3rd / 4th stops: {defense.ThirdDownStops} / {defense.FourthDownStops}");
            text.Section("CONTROLLED DEFENDER");
            text.Line($"{defense.ControlledSacks} SK | {defense.ControlledInterceptions} INT | {defense.ControlledPassesDefended} PD", Palette.Gold);
            foreach (var player in defense.Players.Where(p => p.Tackles + p.Sacks + p.Interceptions + p.PassesDefended > 0)
                .OrderByDescending(p => p.Tackles + p.Sacks + p.Interceptions + p.PassesDefended).Take(5))
                text.Line($"{player.Slot}: {player.Tackles} TKL | {player.Sacks} SK | {player.Interceptions} INT | {player.PassesDefended} PD", Palette.Muted, layout.Hint);
            x += width + 16;
        }
        if (season != null)
            GameplayHud.Text($"Accepted games: {season.Completed.Count} | {season.Summary.BuildThreeStageScoreHistory()}", panel.X + 24, panel.Y + panel.Height - 58, panel.Width - 48, layout.Hint, Palette.Muted);
        GameplayHud.Text("Tab: return", panel.X + 24, panel.Y + panel.Height - 34, panel.Width - 48, layout.Body, Palette.Gold);
    }

    private static void DrawPregame(TimedSeason season)
    {
        string duration = TimeSpan.FromSeconds(season.Current.Clock.PeriodSeconds).ToString(@"m\:ss");
        PregameRenderer.Draw(season.Team.Offense, season.Current.Match.Opponent.DefensiveAttributes, season.Stage,
            $"FOUR {duration} QUARTERS  /  YOU RECEIVE FIRST  /  THREE TIMEOUTS PER HALF");
    }

    private static void DrawSeasonResult(TimedSeason season)
    {
        var match = season.Current.Match;
        if (season.SuperBowlVictory)
            new BannerRenderer().DrawSuperBowlVictoryBanner(match.User.Score, match.Opponent.Score, match.User.Stats, season.PreviewResult());
        else if (season.StageVictory)
            new BannerRenderer().DrawStageCompleteBanner(match.User.Score, match.Opponent.Score, season.Stage,
                match.User.Stats, season.PreviewResult(), season.Leaderboard);
        else
        {
            var panel = OverlayChromeRenderer.DrawWindowCentered(720, 240, Palette.Red, OverlayVariant.Modal, 40, 40);
            var text = new HudContent(new(panel.X + 14, panel.Y, panel.Width - 28, panel.Height), HudLayout.Current)
            { Y = panel.Y + 26 };
            text.Line("SEASON ENDED", Palette.Red, 28);
            DrawFinalScore(text, match);
            text.Y = panel.Y + panel.Height - 70;
            text.Line("Enter: Finish season", Palette.Gold, 20);
            text.Line(season.Current.Drive.LastReplay != null ? "Tab: Stats | F: Replay | Z: Restart game"
                : "Tab: Stats | Z: Restart game", Palette.Muted);
        }
    }

    private static void DrawSeasonFinish(TimedSeason season, bool returnToMenu)
    {
        Color accent = season.Summary.IsChampion ? Palette.Gold : Palette.Cyan;
        var panel = OverlayChromeRenderer.DrawWindowCentered(720, 520, accent, OverlayVariant.Modal, 40, 40);
        var text = new HudContent(new(panel.X + 14, panel.Y, panel.Width - 28, panel.Height), HudLayout.Current)
        { Y = panel.Y + 26 };
        text.Line(season.Summary.IsChampion ? "SUPER BOWL CHAMPION" : "SEASON COMPLETE", accent, 28);
        DrawFinalScore(text, season.Current.Match);
        text.Line($"Dominance score: {season.Summary.ComputeDominanceScore():0.0}", Palette.Gold, 18);
        if (season.Summary.BuildDefenseGradeDetails() is { } grade) text.Wrapped(grade, Palette.Muted);
        if (season.Saved)
        {
            text.Line($"Saved to the leaderboard as {season.PlayerName}.", Palette.Lime, 16);
            text.Y += 6;
            text.Wrapped(season.Summary.BuildThreeStageScoreHistory(), Palette.Muted, 2);
            var games = season.Completed;
            text.Line($"Season defense: {games.Sum(g => g.Defense.Tackles)} tackles, {games.Sum(g => g.Defense.Sacks)} sacks, {games.Sum(g => g.Defense.Interceptions)} interceptions");
            text.Line($"Controlled defender tackles: {games.Sum(g => g.Defense.ControlledTackles)}");
        }
        else
        {
            text.Section("PLAYER NAME");
            MenuRenderer.DrawNameField(text.X, text.Y, text.Width, season.PlayerName);
            text.Y += 62;
            if (!string.IsNullOrWhiteSpace(season.StorageMessage)) text.Wrapped(season.StorageMessage, Palette.Orange, 2);
        }
        text.Section("TOP DOMINANCE SCORES");
        MenuRenderer.DrawLeaderboardPreview(text.X, text.Y, text.Width, season.Leaderboard.Entries);

        text.Y = panel.Y + panel.Height - 66;
        if (!season.Saved) text.Line("Enter: Save season", Palette.Gold, 20);
        else if (returnToMenu) text.Line("Enter: Choose team", Palette.Gold, 20);
        text.Line("Tab: Final match stats", Palette.Muted);
    }

    private static void DrawFinalScore(HudContent text, MatchState match)
    {
        text.Line($"FINAL | {match.Stage.GetDisplayName().ToUpperInvariant()}", Palette.Muted, 14);
        text.Wrapped(ScoreLine(match), maxLines: 2, size: 24);
    }

    private static string ScoreLine(MatchState match)
        => $"{match.User.Definition.Name} {match.User.Score} - {match.Opponent.Score} {match.Opponent.Definition.Name}";
}
