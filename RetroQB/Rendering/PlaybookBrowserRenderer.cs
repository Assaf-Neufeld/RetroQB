using System.Numerics;
using Raylib_cs;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Controllers;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Rendering;

public static class PlaybookBrowserRenderer
{
    private static readonly Color CardSurface = new(24, 36, 49, 255);
    private static readonly Color MiniTurf = new(19, 53, 45, 255);
    private static readonly Color MiniStripe = new(131, 186, 157, 52);
    private static readonly Color CoachSurface = new(91, 34, 44, 255);
    private static readonly Color CoachAccent = new(255, 135, 139, 255);

    public static void Draw(PlaybookBrowser browser, bool timed = true, double? playSeconds = null,
        string? timeoutNotice = null, int timeouts = 0)
    {
        var suggestion = browser.SuggestedPlay;
        string tip = suggestion.Definition.Info.Description;
        string status = playSeconds is { } remaining ? $"PLAY CLOCK {Math.Ceiling(remaining):00}  /  C: TIMEOUT ({timeouts})"
            : timed ? "PLAY CLOCK RUNNING" : "";
        if (timeoutNotice != null) status = $"{timeoutNotice}  /  {status}";
        var panel = Header("OFFENSIVE PLAYBOOK", status, suggestion.Name, tip);
        int first = browser.Cursor / PlaybookBrowser.PageSize * PlaybookBrowser.PageSize;
        for (int i = first; i < Math.Min(first + PlaybookBrowser.PageSize, browser.Results.Count); i++)
        {
            var play = browser.At(i);
            string notes = play.Definition.Info.Formation + (play.IsFlipped ? " / Flipped" : "");
            var field = Card(panel, i - first, play.Name, notes, PlayDiagramStyle.Color(play),
                i == browser.Cursor && browser.SpecialCursor == null, play.Id == suggestion.Id, browser.Favorites.Contains(play.Id),
                section: PlayDiagramStyle.Label(play), reserveSpecialRow: browser.SpecialAvailable != null);
            var actors = browser.DiagramActors(play);
            var project = MiniField(field, browser.LineOfScrimmage, 42, 11);
            DrawingController.DrawRouteOverlay(actors.Receivers, actors.Blockers, play, browser.LineOfScrimmage, project, .61f);
            foreach (var blocker in actors.Blockers) Raylib.DrawCircleV(project(blocker.Position), 2.1f, Palette.Yellow);
            foreach (var receiver in actors.Receivers)
            {
                var color = play.Family == PlayType.Run && receiver.Slot == play.BallCarrierSlot
                    ? PlayDiagramStyle.Run : receiver.Eligible ? PlayDiagramStyle.Receiver(receiver.Index) : Palette.Yellow;
                Raylib.DrawCircleV(project(receiver.Position), 3, color);
            }
            Raylib.DrawCircleV(project(actors.Qb.Position), 3, Palette.White);
            Raylib.EndScissorMode();
        }
        if (browser.SpecialAvailable != null) DrawSpecialCalls(panel, browser);

        string filters = browser.Filters.Replace("\n", " / ");
        string browse = browser.Favorites.Status.Length > 0 ? browser.Favorites.Status
            : browser.Results.Count == 0 ? "No matching plays. Backspace resets filters."
            : $"Page {first / PlaybookBrowser.PageSize + 1}/{(browser.Results.Count + PlaybookBrowser.PageSize - 1) / PlaybookBrowser.PageSize}   /   {browser.Results.Count} plays   /   {filters}";
        Footer(panel, browse, "Arrows: browse   PgUp/PgDn: page   S: coach's pick   Enter: call   Esc/L: close   X: flip",
            "T: pass/run   ]: formation   J: category   D: concept   F/G: favorites/star   Backspace: reset");
    }

    internal static void DrawDefense(FullMatchSession session)
    {
        var drive = session.Drive;
        int cursor = session.DefensiveBrowserCursor!.Value;
        float distance = session.Match.Series.Distance;
        var suggestion = session.SuggestedDefense;
        string advice = suggestion.Id switch
        {
            "def.edge" => "Send a fifth rusher off the edge on short yardage. One safety stays deep.",
            "def.cover4" => "Four deep defenders protect against long gains. Rally to short throws.",
            "def.cover3" => "Three deep zones with underneath help across the middle and flats.",
            _ => "Tight man coverage contests quick throws, with a safety protecting deep."
        };
        string status = session.TimeoutNotice ?? $"DOWN {session.Match.Series.Down} / {distance:0.#} TO GO";
        int? suggestedSituation = session.SuggestedSituation;
        string coachCall = suggestion.Name;
        if (suggestedSituation.HasValue)
        {
            bool goalLine = suggestedSituation == drive.Calls.Count + 1;
            coachCall = goalLine ? "Goal Line Stand" : "Hail Mary Prevent";
            advice = goalLine ? "Crowd the line to protect the last yard." : "Keep four defenders deep and protect against a last-second throw.";
        }
        var panel = Header("DEFENSIVE PLAYBOOK", $"{status}  /  C: TIMEOUT ({session.UserTimeouts})", coachCall, advice);
        int slot = 0;
        foreach (int i in session.DefensiveBrowserOrder)
        {
            var call = drive.Calls[i];
            var plan = drive.PreviewPlan(call.Id);
            var legacy = drive.PreviewLegacyDefense(call.Id);
            bool blitz = (plan?.Pressure.Entries.Count > 4) || call.Pressure != DefensivePressure.Four;
            bool match = plan?.Match != null || plan == null && call.Id.EndsWith(".v2", StringComparison.Ordinal);
            bool zone = plan != null ? plan.Call.Zone != SpotZoneFamily.None
                : !CoverageSchemePolicies.IsUnderneathManCoverage(call.Scheme);
            var (coverage, color) = match ? ("MATCH", DefensivePlayDiagram.Match)
                : zone ? ("ZONE", DefensivePlayDiagram.Zone) : ("MAN", DefensivePlayDiagram.Man);
            string caption = !drive.SupportsDefense(call.Id) ? "Unavailable"
                : plan?.FallbackReason is { } fallback ? fallback : coverage switch
                {
                    "MATCH" => "Read routes, then match",
                    "ZONE" => "Guard an area",
                    _ when blitz => $"{plan?.Pressure.Entries.Count ?? (call.Pressure == DefensivePressure.Edge ? 5 : 6)} rush",
                    _ => "Follow a receiver"
                };
            var field = Card(panel, slot++, call.Name, "", color, i == cursor, suggestedSituation == null && call.Id == suggestion.Id, false);
            DrawCoverageStrip(field, coverage, color, blitz, caption);
            var project = MiniField(field, drive.Plays.LineOfScrimmage, 32, 8);
            DefensivePlayDiagram.Draw(plan, legacy, project, .68f);
            Raylib.EndScissorMode();
        }
        if (session.SituationalDefenseAvailable)
        {
            for (int i = 0; i < 2; i++)
            {
                bool goalLine = i == 1;
                var plan = drive.PreviewSituationalDefense(goalLine);
                string name = goalLine ? "Goal Line Stand" : "Hail Mary Prevent";
                var color = goalLine ? DefensivePlayDiagram.Man : DefensivePlayDiagram.Deep;
                var field = Card(panel, slot++, name, "", color, cursor == drive.Calls.Count + i,
                    suggestedSituation == drive.Calls.Count + i, false);
                DrawCoverageStrip(field, goalLine ? "MAN" : "ZONE", color, false, plan == null ? "Unavailable"
                    : goalLine ? "Pack the inside gaps" : "Four deep, six DBs");
                var project = MiniField(field, drive.Plays.LineOfScrimmage, 32, 8);
                DefensivePlayDiagram.Draw(plan, null, project, .68f);
                Raylib.EndScissorMode();
            }
        }

        string details = cursor >= drive.Calls.Count
            ? cursor == drive.Calls.Count ? "Hail Mary Prevent: dime personnel and a wide front with four deep defenders."
                : "Goal Line Stand: base personnel and a tight front to plug the inside gaps."
            : drive.Calls[cursor].Coaching;
        Footer(panel, drive.SelectionRejection ?? details, "Arrows: browse   S: find suggestion   Enter: call play   Esc/L: close   CPU cadence paused",
            DefensivePlayDiagram.Legend);
    }

    internal static void DrawKickDefense(FullMatchSession session)
    {
        var calls = session.KickDefenseCalls;
        var suggestion = calls[0];
        var panel = Header("SPECIAL TEAMS DEFENSE", "KICK SETUP", KickName(suggestion), KickTip(suggestion));
        for (int i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            bool returning = call is KickDefenseCall.ReturnLeft or KickDefenseCall.ReturnRight;
            var color = returning ? Palette.Cyan : DefensivePlayDiagram.Rush;
            var field = Card(panel, i, KickName(call), returning ? "RETURN" : "RUSH", color,
                i == session.DefensiveBrowserCursor, i == 0, false);
            if (returning && session.SpecialTeams is { } play)
            {
                var project = MiniField(field, play.LineOfScrimmage, Math.Max(18, play.Returner.Position.Y - play.LineOfScrimmage + 5), 10);
                SpecialTeamsRenderer.DrawReturnPreview(play, call, project);
            }
            else
            {
                var project = MiniField(field, 50, 20, 16);
                float x = Constants.FieldWidth / 2;
                Vector2 start = project(new(x + 12, 53));
                Vector2 end = project(new(x, 41));
                DrawingController.DrawRetroRouteSegment(start, end, true, color, 3, false);
                Raylib.DrawCircleV(start, 4, Palette.Gold);
            }
            Raylib.EndScissorMode();
        }
        Footer(panel, KickTip(calls[session.DefensiveBrowserCursor!.Value]), "Left/Right: browse   Enter: call   Esc/L: close",
            session.SpecialTeams != null ? "Gold arrow: return lane   Cyan dots: blockers   T-bars: where they aim to block"
                : "Space starts the kick. Press X when the jump prompt lights up.");
    }

    internal static string KickName(KickDefenseCall call) => call switch
    {
        KickDefenseCall.ReturnLeft => "Return Left",
        KickDefenseCall.ReturnRight => "Return Right",
        KickDefenseCall.PuntBlock => "Punt Block",
        KickDefenseCall.FieldGoalBlock => "Field Goal Block",
        _ => "Safe Rush"
    };

    private static string KickTip(KickDefenseCall call) => call switch
    {
        KickDefenseCall.ReturnLeft => "Blockers set up a lane to the left.",
        KickDefenseCall.ReturnRight => "Blockers set up a lane to the right.",
        KickDefenseCall.PuntBlock => "Rush the punter and time your jump. A missed block leaves a return.",
        KickDefenseCall.FieldGoalBlock => "Attack the holder's spot and time your jump to block the kick.",
        _ => "Use the standard field goal defense."
    };

    private static void DrawCoverageStrip(Rectangle field, string coverage, Color color, bool blitz, string caption)
    {
        int x = (int)field.X + 3, y = (int)(field.Y + field.Height) + 3, right = (int)(field.X + field.Width);
        Label(coverage, color);
        if (blitz) Label("BLITZ", DefensivePlayDiagram.Rush);
        GameplayHud.Text(caption, x + 2, y + 2, right - x - 2, 11, Palette.White);

        void Label(string text, Color accent)
        {
            int width = Raylib.MeasureText(text, 11) + 12;
            Raylib.DrawRectangle(x, y, width, 15, Raylib.Fade(accent, .25f));
            Raylib.DrawRectangle(x, y, 2, 15, accent);
            Raylib.DrawText(text, x + 6, y + 2, 11, accent);
            x += width + 5;
        }
    }

    private static OverlayFrame Header(string title, string status, string suggestion, string tip)
    {
        var panel = OverlayChromeRenderer.DrawWindowCentered(1340, 920, Palette.Cyan, OverlayVariant.Modal, 36, 28);
        int x = panel.X + 24, width = panel.Width - 48;
        GameplayHud.Text(title, x, panel.Y + 20, width, 26);
        int statusWidth = Raylib.MeasureText(status, 14);
        GameplayHud.Text(status, x + width - statusWidth, panel.Y + 26, statusWidth + 1, 14, Palette.Muted);
        Raylib.DrawRectangle(x, panel.Y + 54, width, 42, CoachSurface);
        Raylib.DrawRectangle(x, panel.Y + 54, 4, 42, CoachAccent);
        GameplayHud.Text($"COACH SUGGESTS  /  {suggestion}", x + 13, panel.Y + 59, width - 26, 15, CoachAccent);
        GameplayHud.Text(tip, x + 13, panel.Y + 77, width - 26, 13, Palette.White);
        return panel;
    }

    private static Rectangle Card(OverlayFrame panel, int index, string title, string caption, Color accent,
        bool selected, bool suggested, bool favorite, string? section = null, bool reserveSpecialRow = false)
    {
        const int gap = 8;
        int width = (panel.Width - 48 - (PlaybookBrowser.Columns - 1) * gap) / PlaybookBrowser.Columns;
        int height = (panel.Height - (reserveSpecialRow ? 245 : 190)) / 3;
        int x = panel.X + 24 + index % PlaybookBrowser.Columns * (width + gap);
        int y = panel.Y + 107 + index / PlaybookBrowser.Columns * (height + gap);
        var rect = new Rectangle(x, y, width, height);
        Raylib.DrawRectangleRec(rect, suggested ? CoachSurface : CardSurface);
        Raylib.DrawRectangleLinesEx(rect, selected ? 2 : 1, selected ? Palette.Gold : suggested ? CoachAccent : Palette.PanelLine);
        string badge = suggested ? "COACH" : (favorite ? "* " : "") + section;
        int badgeWidth = badge.Length == 0 ? 0 : Raylib.MeasureText(badge, 11) + 9;
        GameplayHud.Text(title, x + 9, y + 7, width - 18 - badgeWidth, 15, selected ? Palette.Gold : Palette.White);
        if (badgeWidth > 0) Raylib.DrawText(badge, x + width - badgeWidth - 1, y + 9, 11, suggested ? CoachAccent : accent);
        GameplayHud.Text(caption, x + 9, y + height - 17, width - 18, 12, accent);
        return new Rectangle(x + 5, y + 26, width - 10, height - 47);
    }

    private static void DrawSpecialCalls(OverlayFrame panel, PlaybookBrowser browser)
    {
        int y = panel.Y + panel.Height - 119;
        int width = (panel.Width - 64) / PlaybookBrowser.SpecialCalls.Count;
        for (int i = 0; i < PlaybookBrowser.SpecialCalls.Count; i++)
        {
            var action = PlaybookBrowser.SpecialCalls[i];
            bool available = browser.SpecialAvailable!(action), selected = browser.SpecialCursor == i;
            int x = panel.X + 24 + i * (width + 8);
            var rect = new Rectangle(x, y, width, 49);
            Raylib.DrawRectangleRec(rect, CardSurface);
            Raylib.DrawRectangleLinesEx(rect, selected ? 2 : 1, selected ? Palette.Gold : Palette.PanelLine);
            float distance = FieldGoalAttempt.DistanceFrom(browser.LineOfScrimmage);
            var (name, detail) = action switch
            {
                AI.MatchAction.FieldGoal => ("FIELD GOAL", available ? $"{distance:0} yd / 3 points" : $"{distance:0} yd / Out of range"),
                AI.MatchAction.Punt => ("PUNT", available ? "Kick away for field position" : "Available on fourth down in regulation"),
                _ => ("QB KNEEL", "Keep possession and run the clock")
            };
            GameplayHud.Text(name, x + 9, y + 7, width - 18, 15, available ? Palette.White : Palette.Muted);
            GameplayHud.Text(detail, x + 9, y + 28, width - 18, 12, available ? Palette.Cyan : Palette.Muted);
        }
    }

    private static Func<Vector2, Vector2> MiniField(Rectangle rect, float los, float depth, float backfield)
    {
        Raylib.BeginScissorMode((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
        Raylib.DrawRectangleRec(rect, MiniTurf);
        float inset = 8;
        Vector2 Map(Vector2 point) => new(
            rect.X + inset + point.X / Constants.FieldWidth * (rect.Width - 2 * inset),
            rect.Y + 5 + (los + depth - point.Y) / (depth + backfield) * (rect.Height - 10));
        for (int offset = 0; offset <= depth; offset += 5)
        {
            float y = Map(new(0, los + offset)).Y;
            Raylib.DrawLineEx(new(rect.X + inset, y), new(rect.X + rect.Width - inset, y), offset == 0 ? 1.5f : 1,
                offset == 0 ? Palette.Muted : MiniStripe);
            if (offset == 0) continue;
            float leftHash = rect.X + rect.Width * .36f, rightHash = rect.X + rect.Width * .64f;
            Raylib.DrawLineEx(new(leftHash - 2, y), new(leftHash + 2, y), 2, MiniStripe);
            Raylib.DrawLineEx(new(rightHash - 2, y), new(rightHash + 2, y), 2, MiniStripe);
        }
        return Map;
    }

    private static void Footer(OverlayFrame panel, string details, string controls, string extra)
    {
        int x = panel.X + 24, width = panel.Width - 48, y = panel.Y + panel.Height - 59;
        GameplayHud.Text(details, x, y, width, 13, Palette.Cyan);
        GameplayHud.Text(controls, x, y + 17, width, 14);
        GameplayHud.Text(extra, x, y + 35, width, 12, Palette.Muted);
    }
}
