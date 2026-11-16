using System.Numerics;
using Raylib_cs;
using RetroQB.Entities;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Controllers;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Rendering;

internal static class DefensivePlayDiagram
{
    internal static readonly Color Zone = new(104, 211, 255, 255);
    internal static readonly Color Deep = new(121, 157, 255, 255);
    internal static readonly Color Match = new(109, 233, 170, 255);
    private static readonly Color DeepMatch = new(76, 201, 150, 255);
    internal static readonly Color Man = new(223, 179, 255, 255);
    internal static readonly Color Rush = new(255, 122, 98, 255);
    internal const string Legend = "Cyan: short zone   Blue: deep zone   Green: match   Purple: man   Red: rush   Gold: you";

    internal static void Draw(ResolvedDefensivePlan? plan, ResolvedDefensivePlay? legacy,
        Func<Vector2, Vector2> project, float scale = 1, DefenderSlot? controlledSlot = null)
    {
        if (plan == null)
        {
            if (legacy == null) return;
            var controlled = legacy.Assignments.Any(a => a.Slot == controlledSlot) ? controlledSlot : legacy.ControlledSlot;
            foreach (var assignment in legacy.Assignments)
            {
                Color color = assignment.Rush ? Rush : assignment.Zone != CoverageRole.None ? Zone : Man;
                DrawJob(assignment.Position, assignment.Target, color, assignment.Slot == controlled,
                    assignment.Rush, !assignment.Rush && assignment.Zone == CoverageRole.None);
            }
            return;
        }

        var controlledActor = plan.Assignments.Any(a => a.ActorId == controlledSlot) ? controlledSlot : plan.ControlledActor;
        foreach (var job in plan.Assignments)
        {
            bool controlled = job.ActorId == controlledActor;
            switch (job.Pass)
            {
                case ZoneResponsibility zone:
                    DrawZone(zone.Area, zone.Home, zone.IsDeep ? Deep : Zone, controlled, project, scale);
                    break;
                case MatchResponsibility match:
                    var center = project(match.Home);
                    // Match rules span broad areas as routes develop. Mark each defender's initial home.
                    float spacing = plan.Assignments.Where(other => other.ActorId != job.ActorId)
                        .Select(other => other.Pass is MatchResponsibility nearby
                            ? Vector2.Distance(center, project(nearby.Home)) : float.PositiveInfinity)
                        .Min();
                    float radius = Math.Min((match.Deep ? 18 : 15) * scale, spacing * .44f);
                    DrawArea(center, radius, radius * .72f, match.Deep ? DeepMatch : Match, controlled);
                    break;
            }
        }

        foreach (var job in plan.Assignments.OrderBy(job => job.ActorId == controlledActor))
        {
            bool controlled = job.ActorId == controlledActor;
            var receiver = job.Pass switch
            {
                ManResponsibility man => man.Target,
                MatchResponsibility match => match.Provisional,
                HelpResponsibility help => help.BracketTarget,
                _ => null
            };
            var rush = plan.Pressure.Entries.FirstOrDefault(entry => entry.Actor == job.ActorId);
            var target = rush != null ? rush.Entry
                : job.Pass is ZoneResponsibility zone ? zone.Home
                : job.Pass is MatchResponsibility matchJob ? matchJob.Home
                : receiver is { } id ? plan.Offense.Skills.Single(skill => skill.Id == id).Position : job.Alignment;
            if (rush != null && Vector2.DistanceSquared(job.Alignment, target) < 4)
                target = new(target.X, plan.Offense.LineOfScrimmage - 2);
            Color color = job.Pass switch
            {
                ZoneResponsibility { IsDeep: true } => Deep,
                MatchResponsibility { Deep: true } => DeepMatch,
                MatchResponsibility => Match,
                _ => rush != null ? Rush : receiver.HasValue ? Man : Zone
            };
            DrawJob(job.Alignment, target, color, controlled, rush != null, receiver.HasValue && job.Pass is not MatchResponsibility);
            if (controlled && scale < 1)
            {
                Vector2 start = project(job.Alignment);
                Raylib.DrawText(job.ActorId.ToString(), (int)start.X + 5, (int)start.Y + 3, 10, Palette.Gold);
            }
        }

        void DrawJob(Vector2 alignment, Vector2 target, Color color, bool controlled, bool rush, bool matchup)
        {
            Vector2 start = project(alignment), end = project(target);
            DrawingController.DrawRetroRouteSegment(start, end, !matchup, controlled ? Palette.Gold : color,
                controlled ? 3.1f : 1.7f, matchup, scale);
            Raylib.DrawCircleV(start, (controlled ? 5.5f : 3.5f) * scale, controlled ? Palette.Gold : color);
            if (!rush)
                Raylib.DrawCircleLines((int)end.X, (int)end.Y, (controlled ? 5 : 3.5f) * scale, color);
        }
    }

    internal static void DrawZone(ZoneArea area, Vector2 home, Color color, bool controlled,
        Func<Vector2, Vector2> project, float scale = 1)
    {
        // Ellipses mark each defender's home area. The authored zone bounds still govern gameplay.
        var center = project(home);
        var edge = project(new(area.Right, home.Y + Math.Min(6, (area.Deep - area.Shallow) / 2)));
        var left = project(new(area.Left, home.Y));
        float radiusX = Math.Max(7 * scale, Math.Abs(edge.X - left.X) * .44f);
        float radiusY = Math.Max(5 * scale, Math.Abs(edge.Y - center.Y));
        DrawArea(center, radiusX, radiusY, color, controlled);
    }

    private static void DrawArea(Vector2 center, float radiusX, float radiusY, Color color, bool controlled)
    {
        Raylib.DrawEllipse((int)center.X, (int)center.Y, radiusX, radiusY, Raylib.Fade(color, controlled ? .40f : .25f));
        Raylib.DrawEllipseLines((int)center.X, (int)center.Y, radiusX, radiusY, controlled ? Palette.Gold : Raylib.Fade(color, .85f));
    }
}
