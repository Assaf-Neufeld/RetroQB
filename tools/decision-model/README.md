# Local quarterback transformer

The game now uses a trained causal transformer to rank THROW and WAIT tokens for
each legal receiver candidate. Its 23,647 parameters occupy 94,744 bytes. The
weights are embedded in the game executable and inference runs directly in C#.
Python and PyTorch are needed only to retrain.

This is a narrow transformer policy with a fixed football vocabulary. Its scope
is quarterback receiver selection and waiting. Initial training imitates the
authored quarterback policy using sampled, quantized features. The shipped
checkpoint then received outcome-guided fine-tuning from simulator logs.
Human demonstrations and natural-language conversation are outside this
checkpoint's training data. Agreement with the initial teacher measures
imitation accuracy. Gameplay quality is evaluated separately.

## Architecture and input

Two causal attention blocks, four heads, width 32, feed-forward width 64, ReLU,
learned position embeddings, and LayerNorm with epsilon 0.00001. The final
position predicts the next token using a 95-token vocabulary. At inference the
allowed output vocabulary is WAIT and THROW. Their logit difference ranks
candidates. A positive difference permits a throw.

Each input has ten tokens in the following order.

| Position | Meaning | Token IDs |
| --- | --- | --- |
| 0 | Start | 0 |
| 1 | Pressure urgency, 17 bins | 1–17 |
| 2 | Time urgency, 17 bins | 18–34 |
| 3 | Predicted throwing window, 17 bins | 35–51 |
| 4 | Ball flight time, 17 bins | 52–68 |
| 5 | Current progression read | 69–70 |
| 6 | Checkdown eligibility | 71–72 |
| 7 | Third/fourth-down conversion context | 73–74 |
| 8 | Distance short of first down, 17 bins | 75–91 |
| 9 | Decision prompt | 92 |

WAIT is 93 and THROW is 94. The game enforces eligibility, blocking status,
route development, the legal throwing position, and passing-window constraints
before inference. The transformer runs at the existing quarterback read cadence,
usually every 0.25 seconds. Pressure allows the existing checkdown candidates.
Movement, scrambling, throwaways, catches, and contact resolve in the game engine.

## Reproduce training

Run from the repository root with Python 3.12 and NumPy. The recorded run used
CPU PyTorch 2.5.1 and four threads. A dedicated environment can be created inside
the ignored artifacts directory.

```powershell
python -m venv artifacts/decision-model/venv
artifacts/decision-model/venv/Scripts/python -m pip install numpy torch==2.5.1 --index-url https://download.pytorch.org/whl/cpu
artifacts/decision-model/venv/Scripts/python tools/decision-model/train.py
```

The trainer uses seed 1937, 65,536 synthetic training examples, soft next-token
cross entropy, Adam, and 1,600 optimization steps. The 8,192 validation token
sequences use seed 8193 and are explicitly excluded from the training set.
Initial checkpoint selection uses validation probability error. The outcome
fine-tuning stage below has its own grouped validation and held-out test split.

Outputs appear under `artifacts/decision-model/trained`. To promote a retrained
checkpoint, copy `quarterback.fqbt` and `training-report.json` to
`RetroQB/Assets/Models/quarterback.fqbt` and
`RetroQB/Assets/Models/quarterback-training.json`. Copy `parity.json` to
`tests/RetroQB.Tests/Fixtures/quarterback-parity.json` in the same operation.
The parity fixture records 32 inputs and the Python logits.

```powershell
dotnet test tests/RetroQB.Tests/RetroQB.Tests.csproj
dotnet test tests/RetroQB.Tests/RetroQB.Tests.csproj -c Release --filter FullyQualifiedName~RepeatedInferenceHasNoHeapAllocationAndIsDeterministic --logger "console;verbosity=detailed"
dotnet bin/Debug/net10.0/win-x64/RetroQB.dll --scenario offense-balance --headless --seed 101 --output artifacts/decision-model/balance
```

The C# parity test checks both logits within 0.0001 of PyTorch. The benchmark
reports elapsed time and checks zero heap allocations after warm-up. It has no
hardware-dependent timing assertion. Use the balance scenario to review
completion rate, interceptions, sacks, throwing time, and completed matches.

The binary format begins with FQBT, version and architecture integers, then 30
length-prefixed float32 tensors in the order in `export`. The runtime checks
tensor sizes and finite weights. The training report records the checkpoint's
SHA-256 and training measurements.

The training implementation uses PyTorch's causal scaled dot-product attention.
[PyTorch attention documentation](https://docs.pytorch.org/docs/stable/generated/torch.nn.functional.scaled_dot_product_attention.html)

## Learning from completed plays

Normal launches write CPU quarterback decision histories to
`%LOCALAPPDATA%/RetroQB/training/decisions-*.jsonl`. Each completed play records
its game/play IDs, model SHA-256, team and situation, candidate tokens and scores,
chosen receiver, whether the throw executed, timing/budget fallback, and outcome.
Restarted matches receive a new game ID. Abandoned live plays have no outcome row.

The live thread submits a completed record to a 64-play queue using TryWrite.
The background consumer serializes and writes JSONL. A full queue drops records
without waiting. File errors disable the writer. Shutdown gives queued records a
500 ms grace period. An interrupted final line is ignored by the importer.
Each play holds at most 256 decision snapshots. Logging is initialized by normal
application startup, so ordinary automated tests do not write into player data.

The embedded weights load during quarterback setup. Every scheduled read has a
shared 4 ms cooperative inference budget across its receiver candidates.
Deadline checks inside attention and matrix operations abort remaining inference.
The fallback rescans the legal candidates using the small authored teaching policy,
so the decision uses a consistent scoring scale.
The normal movement and progression code then continues. This is a cooperative
CPU deadline. OS suspension, garbage collection, or thread scheduling can extend
observed elapsed time. There is no network call or disk I/O inside inference.

Generate simulator logs and train an outcome-guided candidate with these commands.

```powershell
dotnet run -- --scenario qb-training --headless --seed 13001 --output artifacts/decision-model/outcomes-training
python tools/decision-model/finetune.py --logs artifacts/decision-model/outcomes-training
```

The trainer consumes only executed, non-timeout throws with known outcomes.
WAIT decisions and unchosen receivers remain in the logs for future methods.
Outcome preferences are 0.95 for touchdowns, 0.82 for first downs, 0.65 for other
completions, 0.30 for other throws, and 0.05 for interceptions. These are authored
training targets. They express the desired relative utility of observed outcomes.
They do not establish how an alternative action would have performed.

The loss combines 35% observed outcome preference with 65% anchoring to the base
model on synthetic inputs. Complete game IDs are hashed into train, validation,
and test partitions. Validation selects the checkpoint. The held-out test
partition is reported afterward. Candidate files are written separately under
`artifacts/decision-model/outcome-candidate`.

Evaluate the base and candidate on matching fresh simulator seeds.

```powershell
dotnet run -- --scenario qb-training --headless --seed 22001 --output artifacts/decision-model/eval-base
$env:RETROQB_TRAINING_MODEL = (Resolve-Path artifacts/decision-model/outcome-candidate/quarterback.fqbt).Path
dotnet run -- --scenario qb-training --headless --seed 22001 --output artifacts/decision-model/eval-candidate
Remove-Item Env:RETROQB_TRAINING_MODEL
```

The external model override is read only by this Debug scenario. Normal games
use embedded weights. Evaluation reports conversions, gains, completions,
interceptions, sacks, and terminal failures over identical fixtures. Review
those outcomes before promoting a candidate through the copy/build procedure.
Training runs as a separate offline process.

The simulator scenario disables the wall-clock inference deadline to keep paired
policy comparisons independent of machine load. The live game keeps its 4 ms
budget. Performance and fallback tests exercise that live path separately.

For the first outcome-training experiment, the promotion review score is mean
yards gained plus 5 times conversion rate, minus 20 times interception rate,
minus 5 times sack rate, with every rate measured over all simulated plays.
This is an authored gameplay objective. A candidate also needs zero simulation
failures and no increase above 0.5 percentage points in either interceptions or
sacks per play. This review score is separate from the training loss.

## Recorded outcome-training run

The first corpus contains 3,132 simulated plays, using seeds 13001–13006.
There were 2,432 usable executed throws after excluding fallback decisions.
Of these, 1,749 trained the candidate, 535 selected its checkpoint, and 148
formed the held-out test set. This test set contains one seed/team group, so
the subsequent paired simulator evaluation supplies broader gameplay evidence.

Fresh seeds 22001–22006 produced the following paired results across 3,132
plays per model. Both models completed every fixture and lost no log records.

| Metric | Initial model | Promoted model |
| --- | --- | --- |
| Completed passes / attempts | 2,320 / 3,005 | 2,345 / 3,018 |
| First-down conversions / touchdowns | 1,903 | 1,939 |
| Interceptions | 81 | 87 |
| Sacks | 80 | 71 |
| Mean yards gained | 15.5485 | 15.8060 |
| Authored review score | 17.9415 | 18.2326 |

The candidate passed the predeclared review and became the embedded checkpoint.
The increased interception count is a tradeoff. Human playtesting remains
necessary to assess how the decisions feel in actual games.

An isolated Release benchmark of 2,000 five-candidate decisions measured
0.2079 ms mean, 0.2237 ms p95, 0.4125 ms p99, and 0.7022 ms maximum, with
zero budget fallbacks. A separate run under simultaneous training/build load
measured 1.5024 ms mean, 6.1840 ms p99, and 56.7100 ms maximum, with 53
fallbacks. The latter demonstrates that the cooperative deadline cannot
bound OS scheduling pauses.

The shipped model and its lineage are recorded in
`RetroQB/Assets/Models/quarterback-training.json`. Detailed logs, evaluations,
and the candidate's training report are under `artifacts/decision-model/`.
