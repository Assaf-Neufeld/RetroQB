# Passing defense balance

October 11, 2026.

Pass protection could repeatedly reduce a rusher to roughly a tenth of its planned
velocity, with no sustained-contact win. Compiled coverage projected receivers
forward and then added another cushion, including underneath routes and primaries
with safety help. Both human and CPU passing use these controllers.

## Changes

- Line and skill protection share a timed pass-rush contest. Rush ability, individual
  shedding ratings, blocker strength, and double teams affect the time to win.
  A quarter-second contact grace preserves engagement through brief separation
  caused by contact pushes. A win temporarily reduces holding and slowdown; the
  rusher still has to move through the normal motor and collision controllers.
- Linemen recovering from behind a beaten rush have less holding strength than a
  square pass set. Stalled edge counters widen by 1.5 yards, up to four, preventing
  repeated counters from taking ends nine additional yards away from the pocket.
- Man and match primaries trail when a reachable, committed deep helper covers
  their receiver. Low brackets and robbers attack from the ball side while the
  primary retains responsibility for the top. Unassisted vertical coverage keeps
  a 2.5-yard cushion. Projection cannot move a trail target ahead of its receiver.
- Crosses and settled routes use leverage toward the QB. A deep zone owner can
  close on a settled receiver in its area; vacant deep zones retain their home
  depth. Coverage uses observed movement, without reading route or throw metadata.

## Paired passing comparison

The standalone `tests/PassingBalancePreview` harness runs 288 plays per build:
six pass calls, four compiled defenses, six seeds, and both input paths at 60 Hz.
Offense is Ballers and defense is Crimson Rush in both paths, starting at midfield.
The CPU uses its ordinary progression and carrier AI, with automated defenders.
Human input throws to the authored primary after its read develops and at least
1.3 seconds elapse, then runs forward after a catch. It does not choose a different
receiver when the primary is covered. These are scripted balance measurements.

The same harness ran against the saved pre-change assembly and the final assembly.

| Metric | Human baseline | Human final | CPU baseline | CPU final |
| --- | ---: | ---: | ---: | ---: |
| Completions / attempts | 140 / 144 | 96 / 144 | 112 / 126 | 93 / 114 |
| Completion percentage | 97.2% | 66.7% | 88.9% | 81.6% |
| Yards per attempt | 12.02 | 9.02 | 20.70 | 17.91 |
| Pass breakups | 2 | 29 | 0 | 2 |
| Interceptions | 1 | 9 | 0 | 1 |
| Mean front-four distance at release | 6.14 yd | 5.01 yd | 6.15 yd | 4.93 yd |
| Touchdowns, including scrambles | 0 | 1 | 10 | 9 |
| Sacks | 0 | 0 | 0 | 0 |
| Unresolved plays | 0 | 0 | 0 | 0 |

The CPU still completes a high fraction of its selected throws, but its attempted
throws and passing yards fall. These quick/read-developed fixtures do not produce
sacks; separate production tests verify front-four sacks against a held QB at
30/60/120 Hz. Completion difficulty is not enforced by changing catch probabilities.

Artifacts:

- `artifacts/defense-balance/baseline-paired.json`
- `artifacts/defense-balance/final-paired.json`
- `artifacts/defense-balance/baseline/balance.json`
- `artifacts/defense-balance/final/balance.json`
- `artifacts/defense-balance/tests/regression.trx`

## Verification

- Full regression: **1,137 passed, zero failed**.
- Release build: **zero warnings and errors**.
- Focused tests verify stronger rush ratings and double-team resistance, physical
  penetration, run-contact isolation, zero-delta suspension, fresh-play reset,
  reachable versus unreachable help, fast vertical trails, and ball-side coverage
  across man, spot-zone, and match families.
- The existing Cover 3 carry test still requires correct deep ownership and physical
  pursuit, and now expects ball-side leverage once its receiver settles. The
  stationary-pocket test checks that coverage persists until physical sack contact
  or observed escape; it no longer requires protection to hold forever.

Reproduce the paired candidate and catalog scenarios:

```powershell
dotnet run --project tests/PassingBalancePreview/PassingBalancePreview.csproj -- artifacts/defense-balance/final-paired.json
dotnet run -- --scenario offense-balance --headless --output artifacts/defense-balance/final
dotnet test tests/RetroQB.Tests/RetroQB.Tests.csproj
dotnet build -c Release
```

The baseline assembly is retained in ignored artifacts for the historical
comparison. Competitive feel still needs a hands-on playtest; the rates above
describe the fixed fixtures, not a guaranteed rate for player-selected throws.

## Full catalog and games

The existing `offense-balance` scenario also completed all 1,296 catalog cases
and six standard two-minute-half games with zero failures in both builds. It
includes every pass/run call, two CPU rosters, two field positions, three seeds,
and rotating production defenses. Its scripted linebacker pursues the ball.

| Metric | Baseline | Final |
| --- | ---: | ---: |
| Catalog completions / attempts | 599 / 682 | 512 / 674 |
| Catalog completion percentage | 87.8% | 76.0% |
| Catalog sacks | 5 | 18 |
| Catalog interceptions | 13 | 39 |
| Catalog yards per pass attempt | 13.10 | 14.10 |
| Catalog RB yards per rush | 4.31 | 4.16 |
| Mean first throw | 2.13 s | 2.19 s |
| Full-game CPU completions / attempts | 51 / 62 | 30 / 38 |
| Full-game CPU completion percentage | 82.3% | 78.9% |
| Full-game CPU sacks | 0 | 1 |

The catalog still produces large gains on successful long passes: its yards per
attempt increased despite fewer completions, while the paired passing fixture
reduced yards per attempt for both input paths. Deep-pass yardage remains a
hands-on balance review point.
