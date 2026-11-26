"""Offline outcome-guided fine-tuning of executed throws, with an anchor to the shipped policy."""
import argparse
import hashlib
import json
import time
from pathlib import Path

import torch
from torch.nn import functional as F
from train import load, export, examples, WAIT, THROW


def read_logs(paths):
    rows, seen = [], set()
    skipped = 0
    for path in paths:
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            try:
                play = json.loads(line)
            except json.JSONDecodeError:
                skipped += 1  # An interrupted writer can leave a partial final record.
                continue
            if play.get("Schema") != 1:
                raise ValueError(f"Unsupported log schema in {path}")
            # Older simulator exports group several one-play fixtures under one game ID.
            # Include fixture identity when deduplicating that source.
            key = (play["GameId"], play["PlayId"], play["ModelId"], play["Call"],
                   play["OwnYardLine"], play["Down"], play["Distance"])
            if key in seen:
                continue
            seen.add(key)
            for decision in play["Decisions"]:
                if not decision["ThrowExecuted"] or decision["TimedOut"]:
                    continue
                chosen = next((c for c in decision["Candidates"] if c["Receiver"] == decision["SelectedReceiver"]), None)
                if chosen is None:
                    continue
                tokens = chosen["Tokens"]
                if len(tokens) != 10 or any(type(t) is not int or t < 0 or t >= 95 for t in tokens):
                    raise ValueError("Invalid decision tokens")
                # A training preference based on the observed throw's utility.
                # It is not a label asserting that an unobserved WAIT would have succeeded.
                outcome = .30
                if play["Completion"]:
                    outcome = .65
                if play["FirstDown"]:
                    outcome = .82
                if play["Outcome"] == "Touchdown":
                    outcome = .95
                if play["Outcome"] == "Interception":
                    outcome = .05
                group_id = f"sim-{play['Seed']}-{play['Offense']}" if play["Source"] == "simulation" else play["GameId"]
                group = int(hashlib.sha256(group_id.encode()).hexdigest()[:8], 16) % 10
                split = "train" if group < 7 else "validation" if group < 9 else "test"
                rows.append((tokens, outcome, split, group_id, play["ModelId"]))
    return rows, skipped


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--logs", type=Path, nargs="+", required=True)
    parser.add_argument("--base", type=Path, default=Path("RetroQB/Assets/Models/quarterback.fqbt"))
    parser.add_argument("--output", type=Path, default=Path("artifacts/decision-model/outcome-candidate"))
    parser.add_argument("--steps", type=int, default=600)
    args = parser.parse_args()
    torch.set_num_threads(4)
    torch.manual_seed(7251)
    paths = sorted({p for root in args.logs for p in (root.glob("*.jsonl") if root.is_dir() else [root])})
    rows, skipped = read_logs(paths)
    datasets = {}
    for split in ("train", "validation", "test"):
        selected = [r for r in rows if r[2] == split]
        if len(selected) < 20:
            raise ValueError(f"Need at least 20 executed throws in the {split} split. Found {len(selected)}.")
        datasets[split] = (torch.tensor([r[0] for r in selected]), torch.tensor([r[1] for r in selected]))
    model = load(args.base)
    model.eval()
    teacher = load(args.base).eval()
    anchor_tokens, _ = examples(4096, 7251)
    with torch.no_grad():
        anchor_targets = torch.cat([teacher(b)[:, [WAIT, THROW]].softmax(-1)[:, 1] for b in anchor_tokens.split(256)])
    parameters = list(model.parameters())
    first = [torch.zeros_like(p) for p in parameters]
    second = [torch.zeros_like(p) for p in parameters]

    def evaluate(data):
        tokens, target = data
        with torch.no_grad():
            logits = torch.cat([model(b)[:, [WAIT, THROW]] for b in tokens.split(256)])
            probability = logits.softmax(-1)[:, 1]
            return {"brier": ((probability - target) ** 2).mean().item(),
                    "preference_cross_entropy": F.binary_cross_entropy(probability, target).item()}

    baseline = {split: evaluate(data) for split, data in datasets.items()}
    best_loss = baseline["validation"]["brier"]
    best = {k: v.detach().clone() for k, v in model.state_dict().items()}
    best_step = 0
    start = time.perf_counter()
    train_tokens, train_target = datasets["train"]
    for step in range(1, args.steps + 1):
        indices = torch.randint(len(train_tokens), (128,))
        anchor_indices = torch.randint(len(anchor_tokens), (128,))
        logits = model(torch.cat([train_tokens[indices], anchor_tokens[anchor_indices]]))[:, [WAIT, THROW]]
        targets = torch.cat([train_target[indices], anchor_targets[anchor_indices]])
        losses = -(targets * logits.log_softmax(-1)[:, 1] + (1 - targets) * logits.log_softmax(-1)[:, 0])
        loss = .35 * losses[:128].mean() + .65 * losses[128:].mean()
        loss.backward()
        with torch.no_grad():
            for p, m, v in zip(parameters, first, second):
                gradient = p.grad.clamp(-1, 1)
                m.mul_(.9).add_(gradient, alpha=.1)
                v.mul_(.999).addcmul_(gradient, gradient, value=.001)
                p.addcdiv_(m / (1 - .9 ** step), (v / (1 - .999 ** step)).sqrt() + 1e-8, value=-.0001)
                p.grad = None
        if step % 100 == 0:
            validation = evaluate(datasets["validation"])
            print(json.dumps({"step": step, **validation}), flush=True)
            if validation["brier"] < best_loss:
                best_loss = validation["brier"]
                best = {k: v.detach().clone() for k, v in model.state_dict().items()}
                best_step = step
    model.load_state_dict(best)
    args.output.mkdir(parents=True, exist_ok=True)
    export(model, args.output / "quarterback.fqbt")
    with torch.no_grad():
        tokens = datasets["test"][0][:32]
        logits = model(tokens)[:, [WAIT, THROW]]
    (args.output / "parity.json").write_text(json.dumps({"tokens": tokens.tolist(), "logits": logits.tolist()}, indent=2))
    report = {
        "method": "Outcome preference cross entropy on executed throws with 65% synthetic policy anchoring.",
        "limitations": "Observational outcomes provide no counterfactual WAIT labels. Simulator evaluation is required for policy promotion.",
        "split": "SHA-256 of GameId, or seed/team for simulator fixtures, assigns complete groups to train 70%, validation 20%, test 10%.",
        "samples": {split: len(data[0]) for split, data in datasets.items()},
        "games": {split: len({r[3] for r in rows if r[2] == split}) for split in datasets},
        "input_files": [{"path": str(p), "sha256": hashlib.sha256(p.read_bytes()).hexdigest()} for p in paths],
        "skipped_malformed_lines": skipped,
        "source_models": sorted({r[4] for r in rows}),
        "base_sha256": hashlib.sha256(args.base.read_bytes()).hexdigest(),
        "candidate_sha256": hashlib.sha256((args.output / "quarterback.fqbt").read_bytes()).hexdigest(),
        "baseline": baseline, "candidate": {split: evaluate(data) for split, data in datasets.items()},
        "selected_step": best_step, "training_seconds": time.perf_counter() - start,
    }
    (args.output / "training-report.json").write_text(json.dumps(report, indent=2))
    print(json.dumps(report, indent=2), flush=True)


if __name__ == "__main__":
    main()
