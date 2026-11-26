# RetroQB

Call both sides of the ball in a top-down arcade football season. Lead the offense, then control a defender while the CPU runs its own drives. Win the Regular Season, Playoff, and Super Bowl to become champion.

![Offensive playcalling](screenshots/gameplay.png)
![Defensive playcalling and linebacker assignment](screenshots/defense.png)
![Offense and defense statistics](screenshots/statistics.png)

## Play

Requires the .NET 10 SDK. Run from the repository root:

```powershell
dotnet run
```

Choose one of twelve teams with Up/Down or 1–9/0, then press Enter. G opens the secret-team password prompt. Press Enter on the matchup screen to play immediately. Enter your name on the original save-score screen after your season ends.

Teams have distinct offensive and defensive strengths, with permanent `*` roster stars and at least one defensive star per standard team. Selection shows both units' ratings and named stars; pregame scouting covers the opponent's offense and defense. See the [team balance guide](docs/team-balance.md) for identities, tradeoffs, and opponent tendencies.

Your team always attacks up-screen and defends the bottom end zone. The field stays fixed across possession changes, with screen-relative defensive controls.

The left **YOUR PLAY** panel holds calls, assignments, and controls. The right **GAME STATUS** panel holds scores, all clocks/countdowns, field position, and recent results. Both panels share the same styling; compact windows reserve more space for the field. See the [gameplay UI verification](docs/gameplay-ui-verification.md).

Each game has four 90-second quarters and a 20-second play clock. Each team gets three timeouts for Q1–Q2 and three fresh timeouts at halftime for Q3–Q4. Press C between plays to stop the game clock until the next snap. After a quarter ends, press Space to continue and choose the next play. Possession changes put you on the other side of the ball. Touchdowns score seven, field goals three, and safeties two, only for the scoring team. Reaching 21 does not end the game. Tied regulation uses paired possessions from the opponent's 25; both teams get an attempt before a winner is decided.

On offense, choose from ten situational pass calls and ten run calls drawn from the 109-call catalog. Route and blocking previews show the selected assignment, including run lanes, screen escorts, and moving QB paths. The CPU uses that catalog too. See the [playbook guide](docs/playbook-expansion.md).

CPU quarterbacks use an embedded 95 KB transformer to weigh throwing versus waiting at each read. It was pretrained on the authored quarterback policy and fine-tuned on simulator outcome logs. It runs locally in C#. The [model guide](tools/decision-model/README.md) describes its scope, training data, and retraining commands.

Normal games save local decision/outcome logs under `%LOCALAPPDATA%\RetroQB\training` for offline retraining. Disk writes use a bounded background queue. Each live quarterback read has a 4 ms cooperative inference budget and a lightweight fallback policy.

On defense, choose one of ten coverage/pressure calls, including Cover 3 Match and Quarters Match. You start at MLB in base or dime personnel, or OLB1 in nickel. Close the playbook and press Right Shift before the snap to cycle through the lineup and set your starting defender for the rest of the game. If that slot is absent from the current package, you start at the default linebacker until the slot returns. During a play, Right Shift switches to the closest other defender to the ball. Control returns to your pre-snap choice at the whistle. Move and sprint to cover, contain, or pursue. The CPU snaps after its cadence, or Space signals that you are ready.

Normal timed games now use the compiled defense engine. Man coverage assigns receivers by formation geometry; zones coordinate ownership and handoffs; match coverage follows observed releases. CPU calling considers down, distance, visible formation, game situation, team strengths, and bounded history from completed plays. Humans and the CPU execute the same defensive plans.

Q cycles Auto/Base/Nickel/Dime personnel and W cycles Even/Over/Under/Wide/Short Yardage fronts. Base keeps more linebackers; dime adds a sixth defensive back. Over/Under shift the interior gaps, Wide spreads the edge players, and Short Yardage compresses the front. Added and conditional pressure requires Even; unavailable combinations explain why before changing your selection.

These adjustments apply before the snap. The controls panel shows both the personnel selection and the actual lineup: switching from Auto to Base may keep the same players when Auto already chose Base. E cycles valid pressure variants for the selected call; Cover 1, Cover 3, and Edge Blitz offer alternatives on the Even front. R flips the selected pressure side. A four-man rush has no side to flip, and unavailable pressure changes show an explanation in the controls panel.

A completed drive shows its outcome, play count, yards, points, and next possession. Press Space to continue; F replays the last play and Tab opens statistics.

At a final result, Enter accepts the game and advances after a win. After a loss or the Super Bowl, enter your name and press Enter to save the season; Enter then returns to team selection.

## Controls

| Action | Key |
| --- | --- |
| Move / sprint | WASD or arrows / Left Shift |
| Offensive pass call / defensive call before snap | 1–9, 0 |
| Offensive run call before snap | Q W E R T Y U I O P |
| Flip offensive call | X |
| Switch defender in scrimmage or during punt/kickoff coverage | Right Shift |
| Open offensive or defensive playbook before snap | L |
| Flip defensive pressure before snap | R |
| Cycle defensive pressure variant before snap | E |
| Cycle defensive personnel / front before snap | Q / W |
| Snap / ready / continue a drive or period summary | Space |
| Throw to receiver during a live offensive pass | 1–5 |
| Select field goal / punt / kneel | K / B / V |
| Timeout | C |
| Pause | Esc |
| Statistics / return | Tab |
| Scroll recent plays | Page Up / Page Down |
| Replay last play / skip replay | F / Space |
| Restart current matchup, preserving accepted earlier games | Z |
| Accept pregame or final result / return after saving | Enter |

Pause, statistics, replay, and loss of window focus suspend play. Restart is disabled after the completed season is saved.

Halftime displays a window with the score and second-half receiver. Delay of game displays the 5-yard penalty (half the distance near the goal line) and repeats the down. Press Space to continue from either window; the penalty window holds both clocks until acknowledged.

Sprint/turbo lasts up to 1.5 seconds while moving, followed by a 3-second recharge. Releasing Shift or stopping early also ends the burst and starts recharge. Holding Shift automatically starts another burst once ready. Human and CPU ball carriers share these limits, including punt/kickoff returns. Catches and handoffs preserve the offensive turbo budget, and switching defenders preserves the defensive turbo budget. Each new play starts ready. The live controls panel shows remaining turbo or recharge time; paused time does not recharge it.

The playbook opens before scrimmage plays on both sides of the ball. The coach's suggestion appears first. On a typical first down, the coach favors runs and passes with short or intermediate options. Hail Mary is recommended in the final eight seconds of regulation when the offense trails by four to seven points and can reach the end zone. Use the arrow keys to browse diagrams, S to return to the suggestion, Enter to call the highlighted play, and L or Esc to close. From the field, Space snaps on offense and signals readiness on defense. The offensive play clock keeps running while you browse. On defense, the CPU cadence waits while the playbook is open.

On offense, all 109 calls are in one list, with situational calls ahead of the rest. Scroll with the mouse wheel or arrows. Page Up and Page Down jump several rows, and Home and End jump to the first and last entries. G stars a call, and X flips its diagram. Press Up from the first row to select a kick or QB kneel.

Favorites use permanent call IDs and are saved to `%LOCALAPPDATA%\RetroQB\playbook-favorites.json`. They survive matchup restart and relaunch. Missing calls are ignored, and unreadable preferences start an empty favorites list. If saving fails, the choice remains available for the current session.

The defensive playbook includes Hail Mary Prevent and Goal Line Stand. On a receiving kickoff or punt, choose Return Left or Return Right to set the blockers' lane. Against a punt or field goal, choose its block call and press X when **JUMP NOW** appears just before the kick. A successful block gives the receiving team possession near the kick spot.

For a field goal, press K before the snap, then Space to snap. Once the holder is ready, use Space to start the meter, lock power, and lock accuracy in the green zones. Distance includes the end zone and snap; attempts beyond 80 yards are unavailable, with kicks beyond 65 yards rated extreme difficulty. A miss changes possession without awarding points. Select another offensive call before snapping to leave kick setup. Punts are available only on fourth down in regulation. B selects the punt formation; Space snaps to the punter, who kicks downfield. On fourth down, the CPU considers field-goal distance, yards to gain, field position, and game urgency; it normally punts when backed up or facing a longer gap. Extreme-range attempts are reserved for game-changing situations.

Kickoffs start each half and follow scores in regulation. Space starts your kick or readies your receiving team; CPU kickers also start automatically. The kicking side starts at coverage linebacker. While a punt or kickoff is in flight or being returned, press Right Shift to switch to the closest other coverage player to the ball. The receiving side controls the highlighted returner after the catch. WASD/arrows move in screen directions and Left Shift sprints. Coverage and blockers move on the field; tackles, sidelines, touchbacks, return touchdowns and return safeties determine the next possession. Kickoff flight does not consume the half clock; the clock starts on the return.

## Records and current limitations

Records live at `%LOCALAPPDATA%\RetroQB\player-records.json`, with a `.bak` backup. Version 2 preserves legacy records and ranks timed seasons separately. Detailed game results include both units' statistics and controlled-defender contributions. In timed seasons, stage progression is half the grade. Defense is 15% for the lowest-rated team and scales up to 40% for the highest-rated team. Offense makes up the rest. The defensive grade is based on touchdowns and net yards allowed per scrimmage snap, with a smaller contribution from sacks and interceptions. Failed saves can be retried with Enter.

This is an arcade ruleset: no fumbles, extra-point attempts, or manual tackle/swats. Punt and kickoff direction/distance are automatic and seeded. Onside kicks and fair catches are unavailable. Scrimmage replays remain available; punt/kickoff replay is not yet recorded. CPU field goals use seeded distance-based outcomes; human kicks use the timing meter. Delay of game is enforced, but the full football penalty rulebook is not simulated.

Phase 6 automated verification is documented in the [release report](docs/phase6-verification.md). Hands-on balance, defensive influence, and pacing review remain pending; automated simulations do not establish those qualities.

The offensive improvements now include coordinated passing/protection, distinct run schemes, screens/bootlegs, shared CPU/recommendation scoring, full-playbook browsing, and favorites. [Step 3 verification](docs/offensive-improvements-step-3-verification.md) records the before/after balance results; the [final review](docs/offensive-improvements-final-review.md) records bug fixes and final regression results. Human balance acceptance remains pending; audibles and motion are deferred.

## Development

C# / .NET 10, Raylib-cs 8.1.0; publish target Windows x64.

```powershell
dotnet build
dotnet test tests/RetroQB.Tests/RetroQB.Tests.csproj
dotnet build -c Release
```

Debug-only reproducible verification:

```powershell
dotnet run -- --scenario release-catalog --headless --output artifacts/phase6/candidate
dotnet run -- --scenario release-matches --headless --output artifacts/phase6/candidate
dotnet run -- --scenario release-default --headless --output artifacts/phase6/candidate
dotnet run -- --scenario timed-layout --capture --output artifacts/phase6/layouts
```

The release matrix freezes its seeds internally. Layout capture exports menu, pregame, offensive/defensive setup and live play, full playbook, pause, low clocks, statistics, kick meters, halftime, overtime, final, replay, punt/kickoff sequences, and the end-of-season name screen at five sizes. README images use its 1440×900 captures.

Other fixtures include `timed-short`, `late-tying-kick`, `late-protect-lead`, `overtime-pairs`, and `timed-season-short`. Original `offense-*` fixtures retain isolated legacy regression adapters. Normal startup always uses timed two-sided seasons; Release builds reject scenario arguments.

The latest [playtest changes and verification](docs/playtest-feedback-2.md) cover two-minute halves, end-of-season name entry, QB movement, and playable punts/kickoffs.
