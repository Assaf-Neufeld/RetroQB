using Raylib_cs;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;
using RetroQB.AI;

namespace RetroQB.Rendering;

internal static class MatchPlayPanelRenderer
{
    public static void Draw(FullMatchSession session, bool defending, bool seasonComplete, CompletedDriveSummary? summary)
    {
        var layout = HudLayout.Current;
        GameplayHud.Panel(layout.Left, "YOUR PLAY");
        string controls = Controls(session, defending, summary);
        if (session.Replay.CurrentFrame == null && session.Drive.LastResult == null)
        {
            if (session.SpecialTeams is { Phase: SpecialTeamsPhase.Flight or SpecialTeamsPhase.Return } special)
                controls = (session.UserReceivingKick ? special.ReturnSprint : special.CoverageSprint).Status + "\n" + controls;
            else if (session.Drive.Live && session.Action == MatchAction.Scrimmage)
                controls = (defending ? session.Drive.Execution.DefenseSprint : session.Drive.Execution.OffenseSprint).Status + "\n" + controls;
        }
        int controlsTop = layout.ScreenHeight - 24;
        if (!seasonComplete)
        {
            var lines = GameplayHud.Wrap(controls, layout.PanelWidth - 28, layout.Hint);
            controlsTop -= lines.Count * (layout.Hint + 4) + 26;
            var footer = new HudContent(layout.Left, layout) { Y = controlsTop };
            footer.Section("CONTROLS");
            foreach (string line in lines) footer.Line(line, Palette.Muted, layout.Hint);
        }
        var content = new HudContent(layout.Left, layout, controlsTop - 4);
        var drive = session.Drive;
        var frame = session.Replay.CurrentFrame;
        var recorded = session.Replay.Clip?.MatchContext;
        bool selecting = MatchHudPresentation.Selecting(session);

        if (frame == null && drive.LastResult is { } last)
        {
            content.Line("LAST PLAY", Palette.Muted, layout.Hint);
            content.Wrapped(last.Event.KickReturn is { } kick ? CompletedDriveSummary.DescribeKickReturn(last.Event.Reason, kick)
                : defending ? drive.SelectedDefense.Definition.Name : drive.Plays.SelectedPlay.Name, Palette.Gold);
            if (!session.Timed.Finished && !last.DriveEnded) content.Wrapped("The next call follows after the play settles.", Palette.Muted);
        }
        else if (frame == null && session.SpecialTeams is { } special)
        {
            content.Line(special.IsKickoff ? "KICKOFF" : "PUNT", Palette.Muted, layout.Hint);
            content.Wrapped(session.SelectedKickDefense is { } call ? PlaybookBrowserRenderer.KickName(call)
                : session.UserReceivingKick ? "YOU: KICK RETURNER" : $"YOU: {special.ControlledCoveragePlayer.Role} (COVERAGE)", Palette.Gold);
            content.Section("YOUR JOB");
            content.Wrapped(special.Phase == SpecialTeamsPhase.Snap && special.BlockRush != null ? "Press X when JUMP NOW appears."
                : session.UserReceivingKick ? "Follow your blockers and find the open return lane." : "Beat the blockers, contain the return, and make the tackle.");
            if (selecting && !special.IsKickoff && !session.UserReceivingKick)
                content.Wrapped("Select a pass or run to cancel punt.", Palette.Muted, size: layout.Hint);
        }
        else if (frame == null && session.Kick is { } kick)
        {
            content.Line(session.HumanOnDefense ? "CPU FIELD GOAL" : "FIELD GOAL", Palette.Muted, layout.Hint);
            content.Line($"{kick.Distance:0} YARDS | 3 POINTS", Palette.Gold);
            content.Wrapped(kick.Difficulty, Palette.Muted);
            if (session.HumanOnDefense && session.SelectedKickDefense is { } call)
            {
                content.Line(PlaybookBrowserRenderer.KickName(call), Palette.Gold);
                if (call == KickDefenseCall.FieldGoalBlock) content.Wrapped("Press X when JUMP NOW appears.");
            }
            if (!session.HumanOnDefense)
            {
                content.Section("KICK TIMING");
                content.Wrapped("Aim for the center green on both meters.");
                content.Wrapped("Longer kicks have smaller timing windows. Low power leaves the kick short.", Palette.Muted);
                content.Wrapped("Accuracy: early goes right; late goes left.", Palette.Muted);
                if (selecting) content.Wrapped("Select a pass or run to cancel.", Palette.Muted);
                FieldGoalRenderer.DrawMeter(kick, timedMatch: true);
            }
        }
        else if (defending)
        {
            var assignment = recorded?.Assignments ?? drive.SelectedDefense;
            var controlledSlot = frame == null ? drive.Linebacker.Slot
                : frame.ControlledDefender?.Slot ?? recorded?.ControlledDefender ?? assignment.ControlledSlot;
            var plan = frame != null ? recorded?.CompiledPlan : drive.CompiledPlan;
            var decision = frame?.DefensiveDecision ?? (frame == null ? drive.Execution.DefenseRuntime?.Current : null);
            content.Line(assignment.Definition.Name, Palette.Gold);
            content.Line($"YOU: {controlledSlot}");
            var cue = decision?.Decisions.Single(i => i.Actor == controlledSlot);
            content.Wrapped(cue == null ? DefensivePlanPresentation.DescribeAssignment(plan, controlledSlot,
                assignment.Assignments.Single(a => a.Slot == controlledSlot).Responsibility)
                : DefensivePlanPresentation.Describe(cue), maxLines: 3);
            if (plan != null) content.Wrapped(DefensivePlanPresentation.PressureSummary(plan, decision), Palette.Muted, 3, layout.Hint);
            if (selecting)
            {
                content.Section("ON THE FIELD");
                content.Line("Cyan: short zone / help", DefensivePlayDiagram.Zone);
                content.Line("Blue: deep zone", DefensivePlayDiagram.Deep);
                content.Line("Green: match coverage", DefensivePlayDiagram.Match);
                content.Line("Purple: man coverage", DefensivePlayDiagram.Man);
                content.Line("Red: rush", DefensivePlayDiagram.Rush);
                content.Line("Gold: your defender", Palette.Gold);
            }
            else if (decision != null)
            {
                string? guidance = decision.Observation.ConfirmedCarrier && decision.Run is { } run
                    ? DefensivePlayRenderer.RunCue(run)
                    : decision.Coverage is { } board ? DefensivePlayRenderer.CoverageCue(board, controlledSlot) : null;
                if (guidance != null)
                {
                    content.Section("LIVE ASSIGNMENT");
                    content.Wrapped(guidance);
                }
            }
        }
        else if (frame != null)
        {
            content.Wrapped(recorded?.OffensiveCall ?? "OFFENSIVE REPLAY", Palette.Gold);
            content.Wrapped("Recorded call and players. The scoreboard shows the recorded match context.", Palette.Muted);
        }
        else if (session.Action == MatchAction.Kneel)
        {
            content.Line("QB KNEEL", Palette.Gold);
            content.Wrapped("Protect the ball and use the clock.");
            if (selecting) content.Wrapped("Select a pass or run to cancel.", Palette.Muted);
        }
        else
        {
            var call = drive.Plays.SelectedPlay;
            content.Wrapped(call.Name, Palette.Gold, 2);
            content.Line(call.Definition.Info.Formation + (call.IsFlipped ? " | FLIPPED" : ""), Palette.Muted, layout.Hint);
            if (call.Family == PlayType.Pass)
            {
                content.Line(PassingGuidance.Reads(call), size: layout.Hint);
                if (!layout.Compact || GameplayHud.Wrap(call.Name, content.Width, layout.Body).Count == 1)
                    content.Line(PassingGuidance.Protection(call), Palette.Muted, layout.Hint);
            }
            else content.Line(call.Definition.Info.CategoryLabel, Palette.Muted, layout.Hint);

            if (selecting)
            {
                content.Section("ON THE FIELD");
                content.Line("Receiver keys match route colors.", Palette.Muted, layout.Hint);
                content.Line("Orange: run path", PlayDiagramStyle.Run);
                content.Line("Yellow: blocking", Palette.Yellow);
                content.Line("Dotted white: backfield action", PlayDiagramStyle.Exchange);
            }
            else
            {
                content.Section("YOUR JOB");
                content.Line("YOU: " + (drive.Actors.Ball.Holder?.Glyph ?? "QB"), Palette.Gold);
                content.Wrapped(call.Family == PlayType.Pass ? "Move in the pocket. Press a receiver key to throw." : "Follow the highlighted blocking lane and find space.");
            }

        }
    }

    internal static string Controls(FullMatchSession session, bool defending, CompletedDriveSummary? summary = null)
    {
        if (session.Replay.CurrentFrame != null) return "Space / F: return\nEsc: pause | Tab: statistics";
        const string common = "WASD/arrows: move | Left Shift: burst\nEsc: pause\nTab: stats | F: replay | Z: restart";
        string replay = session.Drive.LastReplay != null ? " | F: replay" : "";
        if (session.Timed.Finished) return $"Tab: stats{replay} | Z: restart";
        if (session.DelayPenaltyYards != null) return "Space: acknowledge penalty\nTab: statistics | Esc: pause\nZ: restart";
        if (session.Drive.LastResult != null || session.Clock.Phase == ClockPhase.PeriodBreak)
        {
            string action = session.IsHalftime ? "Start second half" : session.IsRegulationEnd ? "Start overtime" : session.IsQuarterBreak
                ? $"Start {session.Clock.PeriodLabel}" : summary?.ContinueAction ?? "Continue";
            string timeout = session.Clock.Phase == ClockPhase.Result ? "\nC: timeout" : "";
            return $"Space: {action}{replay}{timeout}\nTab: statistics | Esc: pause\nZ: restart";
        }
        if (session.SpecialTeams is { } special)
        {
            if (special.Phase == SpecialTeamsPhase.Snap && special.BlockRush != null) return "X: jump when prompted\n" + common;
            if (!session.UserReceivingKick && special.Phase is SpecialTeamsPhase.Flight or SpecialTeamsPhase.Return)
                return "Right Shift: switch defender\n" + common;
            if (special.Phase != SpecialTeamsPhase.Setup) return common;
            string action = session.UserReceivingKick ? "Ready to receive" : special.IsKickoff ? "Kick" : "Punt";
            return $"Space: {action}\n" + (session.UserDefendingKick ? "L: return and block calls\n" : "") + common;
        }
        if (session.Kick is { } kick)
            return (session.HumanOnDefense ? MatchHudPresentation.Selecting(session) ? "Space: ready\nL: kick defense\n"
                : kick.Phase == KickPhase.Snap && kick.BlockRush != null ? "X: jump when prompted\n" : "" : kick.Phase switch
            {
                KickPhase.Setup => "Space: snap\n",
                KickPhase.Ready => "Space: start power\n",
                KickPhase.Power => "Space: lock power\n",
                KickPhase.Accuracy => "Space: lock accuracy / kick\n",
                _ => ""
            }) + "Esc: pause\nTab: stats | Z: restart";
        if (session.Drive.Live) return (session.Action != MatchAction.Scrimmage ? ""
            : defending ? "Right Shift: switch defender\n" : session.Drive.Plays.SelectedPlay.Family == PlayType.Pass
                ? "1-5: throw to receiver\n" : "") + common;
        if (session.Action == MatchAction.Kneel) return "Space: kneel\n1-9/0 or Q-P: cancel kneel\n" + common;
        if (defending)
        {
            var drive = session.Drive;
            var plan = drive.CompiledPlan;
            string selection = plan == null ? "" : $"Q: {drive.PersonnelSelection} ({plan.Package}) | W: {plan.Front}\nPressure: {plan.Pressure.Selection.Kind}" + (plan.Pressure.Selection.Kind == PressureKind.Base ? "\n" : $" / {plan.Pressure.Selection.Side}\n");
            string feedback = drive.SelectionRejection is { } reason ? reason + "\n" : "";
            string ready = session.Action == MatchAction.Scrimmage ? "Space: ready\nRight Shift: switch defender\n" : "Space: ready\n";
            return selection + feedback + ready + "L: playbook | C: timeout\n1-9 / 0: quick call\nE: pressure | R: flip side\nQ: personnel | W: front\n" + common;
        }
        return "Space: snap | X: flip\nL: playbook | C: timeout\n1-9 / 0: pass | Q-P: run\nK: field goal | B: punt | V: kneel\n" + common;
    }
}
