using RetroQB.Entities;
using RetroQB.Routes;

namespace RetroQB.Gameplay;

public sealed record BrowserInput(bool Toggle = false, int Move = 0, int Page = 0, int Jump = 0,
    bool Star = false, bool Select = false, bool Close = false, bool Flip = false,
    int Row = 0, bool Suggestion = false, int Scroll = 0);

/// <summary>Browsing owns a separate preview. Only confirmation mutates the active call.</summary>
public sealed class PlaybookBrowser
{
    public const int PageSize = 12;
    public const int Columns = 4;
    private readonly PlayManager _plays;
    private readonly Dictionary<ResolvedPlay, FormationResult> _diagrams = new();
    private float _diagramLos = float.NaN;
    private OffensiveTeamAttributes? _diagramTeam;
    private int _cursor;
    internal static IReadOnlyList<AI.MatchAction> SpecialCalls { get; } =
        [AI.MatchAction.FieldGoal, AI.MatchAction.Punt, AI.MatchAction.Kneel];
    internal int? SpecialCursor { get; private set; }
    internal Func<AI.MatchAction, bool>? SpecialAvailable { get; set; }
    public OffensiveTeamAttributes Team { get; set; } = OffensiveTeamAttributes.Default;
    public PlaybookFavorites Favorites { get; }
    public bool IsOpen { get; private set; }
    public IReadOnlyList<PlayDefinition> Results { get; private set; } = [];
    public int Cursor => _cursor;
    internal int FirstVisible { get; private set; }
    public ResolvedPlay? Preview { get; private set; }
    public FormationResult? Actors { get; private set; }
    internal float LineOfScrimmage => _plays.LineOfScrimmage;
    internal ResolvedPlay SuggestedPlay => IsOpen && Results.Count > 0 ? _plays.Resolved(Results[0].Id) : _plays.SuggestedPlay;
    internal ResolvedPlay At(int index) => index == Cursor ? Preview! : _plays.Resolved(Results[index].Id);

    internal FormationResult DiagramActors(ResolvedPlay play)
    {
        if (_diagramLos != LineOfScrimmage || _diagramTeam != Team)
        {
            _diagrams.Clear();
            _diagramLos = LineOfScrimmage;
            _diagramTeam = Team;
        }
        if (_diagrams.TryGetValue(play, out var cached)) return cached;
        var actors = new FormationFactory().CreateFormation(play, LineOfScrimmage, Team);
        RouteAssigner.AssignRoutes(actors.Receivers, play);
        _diagrams.Add(play, actors);
        return actors;
    }
    public PlaybookBrowser(PlayManager plays, PlaybookFavorites? favorites = null)
    {
        _plays = plays;
        Favorites = favorites ?? new(plays.Catalog);
    }
    public void Open()
    {
        _diagrams.Clear();
        FirstVisible = 0;
        SpecialCursor = null;
        IsOpen = true;
        Refresh(_plays.SuggestedPlay.Id);
    }
    public void Close() => IsOpen = false;
    public string? Update(BrowserInput input) => Update(input, out _);

    internal string? Update(BrowserInput input, out AI.MatchAction? action)
    {
        action = null;
        if (input.Toggle || input.Close) { if (IsOpen) Close(); else if (input.Toggle) Open(); return null; }
        if (!IsOpen) return null;
        string suggested = _plays.SuggestedPlay.Id;
        if (Results[0].Id != suggested) Refresh(suggested, Preview);
        if (SpecialAvailable != null)
        {
            if (SpecialCursor == null && input.Row < 0 && _cursor < Columns)
            {
                SpecialCursor = Math.Min(_cursor, SpecialCalls.Count - 1);
                return null;
            }
            if (SpecialCursor is { } special)
            {
                if (input.Row > 0 || input.Scroll != 0 || input.Page != 0 || input.Jump != 0 || input.Suggestion)
                {
                    SpecialCursor = null;
                    if (input.Row > 0) return null;
                }
                else
                {
                    SpecialCursor = Math.Clamp(special + input.Move, 0, SpecialCalls.Count - 1);
                    var call = SpecialCalls[SpecialCursor.Value];
                    if (input.Select && SpecialAvailable(call)) { action = call; Close(); }
                    return null;
                }
            }
        }
        if (Results.Count == 0) return null;
        if (input.Star && Preview != null) Favorites.Toggle(Preview.Id);
        int cursor = Math.Clamp(input.Suggestion ? 0
            : input.Jump != 0 ? input.Jump < 0 ? 0 : Results.Count - 1
            : _cursor + input.Move + (input.Row + input.Scroll) * Columns + input.Page * PageSize, 0, Results.Count - 1);
        FirstVisible = Math.Clamp(FirstVisible + input.Scroll * Columns + input.Page * PageSize, 0,
            Math.Max(0, ((Results.Count - 1) / Columns + 1) * Columns - PageSize));
        if (cursor != _cursor) { _cursor = cursor; BuildPreview(); }
        KeepCursorVisible();
        if (input.Flip) { Preview = Preview!.Flip(); BuildActors(); }
        if (!input.Select) return null;
        Close(); return Preview!.Id;
    }
    private void Refresh(string suggested, ResolvedPlay? keep = null)
    {
        var calls = _plays.Catalog.Plays.OrderBy(p => p.Info.Formation, StringComparer.Ordinal)
            .ThenBy(p => p.Info.Concept, StringComparer.Ordinal).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
        var priority = new[] { suggested }.Concat(_plays.CallSheet.PassIds).Concat(_plays.CallSheet.RunIds)
            .Distinct().Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var pass = FamilyQueue(PlayType.Pass);
        var run = FamilyQueue(PlayType.Run);
        var ordered = new List<PlayDefinition>(calls.Length);
        while (pass.Count > 0 || run.Count > 0)
        {
            TakePair(pass);
            TakePair(run);
        }
        Results = ordered.OrderBy(play => play.Id == suggested ? 0 : play.Id == PlaybookBuilder.HailMaryId ? 3
            : priority.ContainsKey(play.Id) ? 1 : 2).ToArray();
        _cursor = keep == null ? 0 : Math.Max(0, IndexOf(keep.Id));
        KeepCursorVisible();
        if (keep == null) BuildPreview();

        Queue<PlayDefinition> FamilyQueue(PlayType family) => new(calls.Where(play => play.Family == family)
            .OrderBy(play => priority.GetValueOrDefault(play.Id, int.MaxValue)));

        void TakePair(Queue<PlayDefinition> calls)
        {
            for (int i = 0; i < Columns / 2 && calls.TryDequeue(out var call); i++) ordered.Add(call);
        }
    }
    private int IndexOf(string? id)
    {
        for (int i = 0; i < Results.Count; i++)
            if (Results[i].Id == id) return i;
        return -1;
    }
    private void KeepCursorVisible()
    {
        int row = _cursor / Columns * Columns;
        FirstVisible = Math.Clamp(FirstVisible, Math.Max(0, row - PageSize + Columns), row);
    }
    public void RebasePreview() { if (IsOpen) BuildActors(); }
    private void BuildPreview() { Preview = Results.Count == 0 ? null : _plays.Resolved(Results[_cursor].Id); BuildActors(); }
    private void BuildActors()
    {
        Actors = Preview == null ? null : DiagramActors(Preview);
    }
}
