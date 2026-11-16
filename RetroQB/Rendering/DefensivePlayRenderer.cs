using System.Numerics;
using Raylib_cs;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Replay;

namespace RetroQB.Rendering;

/// <summary>Defense-only presentation: no offensive call, route, priority, or intended target strings.</summary>
public sealed class DefensivePlayRenderer
{
    private readonly FieldRenderer _field = new();
    public void Draw(DefensivePlaySession session, string? failure = null)
    {
        var drive = session.Drive; var clock = session.Clock; var replay = session.Replay.CurrentFrame;
        var displayedCall = replay != null ? drive.LastReplayDefense ?? drive.SelectedDefense : drive.SelectedDefense;
        var recorded = session.Replay.Clip?.MatchContext;
        var controlledSlot = replay == null ? drive.Linebacker.Slot
            : replay.ControlledDefender?.Slot ?? recorded?.ControlledDefender ?? displayedCall.ControlledSlot;
        Constants.UpdateFieldRect(); Raylib.ClearBackground(Palette.Background);
        _field.DrawField(replay?.LineOfScrimmage ?? drive.Plays.LineOfScrimmage,
            replay?.FirstDownLine ?? drive.Plays.FirstDownLine,
            drive.Match.Opponent.Definition.Name, drive.Match.Opponent.Definition.PrimaryColor,
            drive.Match.User.Definition.Name, drive.Match.User.Definition.PrimaryColor,
            SeasonStage.RegularSeason, default, replay?.Down ?? drive.Match.Series.Down);
        if (!drive.Live && drive.LastResult == null && replay == null)
        {
            var rect = Constants.FieldRect;
            Raylib.BeginScissorMode((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
            DefensivePlayDiagram.Draw(drive.CompiledPlan, drive.SelectedDefense, Constants.WorldToScreen, controlledSlot: controlledSlot);
            Raylib.EndScissorMode();
        }
        else DrawCoverage(session.Replay.Clip?.MatchContext?.CompiledPlan ?? (replay == null ? drive.CompiledPlan : null),
            replay?.DefensiveDecision ?? (replay == null ? drive.Execution.DefenseRuntime?.Current : null), controlledSlot);
        Vector2 controlled = drive.Linebacker.Position;
        if (replay == null)
        {
            foreach (var actor in drive.Players) actor.Draw();
            drive.Actors.Ball.Draw();
        }
        else
        {
            foreach (var actor in new[] { replay.Quarterback }.Concat(replay.Receivers).Concat(replay.Blockers).Concat(replay.Defenders))
                PixelPlayerRenderer.Draw(Constants.WorldToScreen(actor.Position), actor.Velocity, actor.Glyph, actor.Color, actor.Visual);
            int index = replay.ControlledDefender?.Index ?? recorded?.ControlledIndex ?? drive.LastReplayControlledIndex;
            if (index >= 0 && index < replay.Defenders.Count) controlled = replay.Defenders[index].Position;
            Raylib.DrawCircleV(Constants.WorldToScreen(replay.Ball.Position), 3, Palette.White);
        }
        var center = Constants.WorldToScreen(controlled);
        Raylib.DrawCircleLines((int)center.X, (int)center.Y, 13, Palette.Gold);
        Raylib.DrawText("CALL DEFENSE", 20, 28, 25, Palette.Gold);
        Raylib.DrawText("1-9 / 0: select    Space: ready", 20, 65, 15, Palette.White);
        for (int i = 0; i < drive.Calls.Count; i++)
        {
            var call = drive.Calls[i];
            bool supported = drive.SupportsDefense(call.Id);
            bool selected = call.Id == (replay == null ? drive.CompiledPlan?.RequestedCall.Id ?? displayedCall.Definition.Id : displayedCall.Definition.Id);
            int y = 110 + i * 33;
            if (selected) Raylib.DrawRectangle(14, y - 6, 300, 29, new Color(40, 48, 63, 255));
            Raylib.DrawText($"{(i + 1) % 10}  {call.Name}{(supported ? "" : " (unavailable)")}", 22, y, supported ? 17 : 13,
                selected ? Palette.Gold : supported ? Palette.White : new Color(110, 110, 110, 255));
        }
        Text(displayedCall.Definition.Coaching, 20, 455);
        var job = displayedCall.Assignments.Single(a => a.Slot == controlledSlot);
        Raylib.DrawText($"YOU: {controlledSlot}", 20, 525, 20, Palette.Gold);
        var displayedPlan = session.Replay.Clip?.MatchContext?.CompiledPlan ?? (replay == null ? drive.CompiledPlan : null);
        var liveCue = (replay?.DefensiveDecision ?? (replay == null ? drive.Execution.DefenseRuntime?.Current : null))?.Decisions.Single(d => d.Actor == controlledSlot);
        Text(liveCue == null ? Gameplay.Defense.DefensivePlanPresentation.DescribeAssignment(displayedPlan, controlledSlot, job.Responsibility)
            : Gameplay.Defense.DefensivePlanPresentation.Describe(liveCue), 20, 555);
        if (displayedPlan != null)
        {
            Text(Gameplay.Defense.DefensivePlanPresentation.PressureSummary(displayedPlan, replay?.DefensiveDecision ?? (replay == null ? drive.Execution.DefenseRuntime?.Current : null)), 20, 590);
            if (!drive.Live && replay == null && (displayedPlan.Pressure.Entries.Count > 4 || displayedPlan.Call.Zone == Gameplay.Defense.SpotZoneFamily.Cover3 || displayedPlan.Call.Id == "def.cover1")) Text("E: pressure   R: pressure side", 20, 790);
        }
        if (displayedPlan != null && !drive.Live && replay == null) Text($"Q: personnel ({drive.PersonnelSelection})\nW: front", 20, 830);
        Raylib.DrawText("WASD / arrows: move\nRight Shift: switch defender\nP: pause\nF: replay     Esc: close", 20, 700, 17, Palette.White);
        int right = Raylib.GetScreenWidth() - 310;
        int seconds = (int)Math.Ceiling(clock.RemainingSeconds);
        Raylib.DrawText($"Q{clock.Quarter}  {seconds / 60:00}:{seconds % 60:00}", right, 35, 25, Palette.Gold);
        Raylib.DrawText($"Play clock: {Math.Ceiling(clock.PlaySeconds):0}\nSnap in: {session.SnapRemaining:0.0}s", right, 85, 20, Palette.White);
        Raylib.DrawText($"{drive.Match.User.Definition.Name}  {drive.Match.User.Score}\n{drive.Match.Opponent.Definition.Name}  {drive.Match.Opponent.Score}", right, 170, 21, Palette.White);
        Raylib.DrawText($"CPU BALL\nDown {drive.Match.Series.Down} | {drive.Match.Series.Distance:0.#} to go\nCPU own {drive.Match.Series.OwnYardLine:0.#}", right, 270, 20, Palette.White);
        string status = failure ?? drive.SelectionRejection ?? (replay != null ? "REPLAY" : clock.Suspension != ClockSuspension.None ? "PAUSED"
            : drive.Complete ? "DRIVE OVER" : drive.Live ? "LIVE" : drive.LastResult != null ? "PLAY OVER"
            : clock.StopReason == ClockStopReason.DelayOfGame ? "DELAY OF GAME" : "CHOOSE YOUR CALL");
        Text(status, right, 415);
        if (drive.LastResult != null) Text(drive.LastResult.Event.Reason.ToString(), right, 485);
        Raylib.DrawText("Gold ring: your defender\nRed: rush   Blue: zone/help\nPurple: receiver matchup", right, 570, 16, Palette.White);
        var decision = replay?.DefensiveDecision ?? (replay == null ? drive.Execution.DefenseRuntime?.Current : null);
        if (decision != null)
        {
            var cue = decision.Decisions.Single(d => d.Actor == controlledSlot);
            Text(Gameplay.Defense.DefensivePlanPresentation.Describe(cue), right, 660);
            if (decision.Coverage is { } board && CoverageCue(board, controlledSlot) is { } coverage)
                Text(coverage, right, 715);
            if (decision.Observation.ConfirmedCarrier && decision.Run is { } run) Text(RunCue(run), right, 715);
        }
    }

    internal static string? CoverageCue(Gameplay.Defense.CoverageBoard board, DefenderSlot controlled)
    {
        var job = board.Commitments.SingleOrDefault(c => c.Actor == controlled);
        if (job == null) return null;
        if (job.HumanAbandonment) return "Coverage exposed: return to your receiver";
        var transfer = board.Transfers.LastOrDefault(t => t.Source == controlled || t.Destination == controlled);
        if (transfer != null) return transfer.Stage == "Commit" ? "Handoff accepted" : transfer.Stage == "Decline" ? "Handoff declined: keep coverage" : "Handoff pending";
        return job.Status.Contains("Carry") ? "Carrying receiver; awaiting handoff" : "Blue: home area   Gold: live responsibility";
    }

    internal static void DrawCoverage(Gameplay.Defense.ResolvedDefensivePlan? plan, Gameplay.Defense.DefensiveDecisionFrame? frame,
        DefenderSlot? controlledSlot)
    {
        if (plan == null || frame == null || controlledSlot == null) return;
        bool rushing = frame.Pressure?.Jobs.Any(job => job.Actor == controlledSlot) == true;
        var job = plan.Assignments.Single(a => a.ActorId == controlledSlot);
        if (!rushing && !frame.Observation.ConfirmedCarrier && job.Pass is Gameplay.Defense.ZoneResponsibility zone)
        {
            DefensivePlayDiagram.DrawZone(zone.Area, zone.Home, zone.IsDeep ? DefensivePlayDiagram.Deep : DefensivePlayDiagram.Zone,
                true, Constants.WorldToScreen);
        }
        var intent = frame.Decisions.Single(i => i.Actor == controlledSlot);
        var position = frame.Observation.Visible.Defenders.Single(d => d.Id == controlledSlot).Position;
        Vector2 start = Constants.WorldToScreen(position), target = Constants.WorldToScreen(intent.Target);
        if (Vector2.DistanceSquared(start, target) < 100) return;
        Gameplay.Controllers.DrawingController.DrawRetroRouteSegment(start, target, true, Palette.Gold, 2.5f, false);
    }

    internal static string RunCue(Gameplay.Defense.RunBoard run) => run.Concessions.Any(c => c.Contains("ForceExposed"))
        ? "Outside force unavailable: protect the edge" : run.Cutback ? "Cutback: backside defender responds"
        : run.Tackler == null ? "No clear tackle: maintain pursuit angles" : "Tackler attacks; support protects escape lanes";

    internal static void Text(string text, int x, int y)
    {
        foreach (string paragraph in text.Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                if (Raylib.MeasureText(line + word, 17) > 285) { Raylib.DrawText(line, x, y, 17, Palette.White); y += 23; line = ""; }
                line += word + " ";
            }
            Raylib.DrawText(line, x, y, 17, Palette.White); y += 23;
        }
    }
}
