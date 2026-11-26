"""Train a tiny causal transformer on the game's authored quarterback policy.

This is supervised policy distillation. Labels are synthetic coaching examples,
not human play data or rewards from self-play. No pretrained weights are used.
"""

import argparse
import hashlib
import json
import math
import struct
import time
from pathlib import Path

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F


VOCAB, LENGTH, WIDTH, HEADS, HIDDEN, LAYERS = 95, 10, 32, 4, 64, 2
WAIT, THROW = 93, 94


class Block(nn.Module):
    def __init__(self):
        super().__init__()
        self.norm1 = nn.LayerNorm(WIDTH)
        self.qkv = nn.Linear(WIDTH, 3 * WIDTH)
        self.projection = nn.Linear(WIDTH, WIDTH)
        self.norm2 = nn.LayerNorm(WIDTH)
        self.up = nn.Linear(WIDTH, HIDDEN)
        self.down = nn.Linear(HIDDEN, WIDTH)

    def forward(self, x):
        batch, length, width = x.shape
        q, k, v = self.qkv(self.norm1(x)).chunk(3, dim=-1)
        q, k, v = [t.view(batch, length, HEADS, width // HEADS).transpose(1, 2) for t in (q, k, v)]
        attended = F.scaled_dot_product_attention(q, k, v, is_causal=True)
        x = x + self.projection(attended.transpose(1, 2).reshape(batch, length, width))
        return x + self.down(F.relu(self.up(self.norm2(x))))


class FootballTransformer(nn.Module):
    def __init__(self):
        super().__init__()
        self.tokens = nn.Embedding(VOCAB, WIDTH)
        self.positions = nn.Embedding(LENGTH, WIDTH)
        self.blocks = nn.ModuleList([Block() for _ in range(LAYERS)])
        self.norm = nn.LayerNorm(WIDTH)
        self.output = nn.Linear(WIDTH, VOCAB)

    def forward(self, tokens):
        x = self.tokens(tokens) + self.positions(torch.arange(tokens.shape[1]))
        for block in self.blocks:
            x = block(x)
        return self.output(self.norm(x[:, -1]))


def examples(count, seed):
    rng = np.random.default_rng(seed)
    bins = rng.integers(0, 17, size=(count, 5))
    flags = rng.integers(0, 2, size=(count, 3))
    urgency, elapsed, window, flight, short = (bins / 16).T
    primary, outlet, must_convert = flags.T
    # These coefficients are the original game's authored teaching policy.
    wait_score = .9 - .55 * urgency - .2 * elapsed
    throw_score = (.65 + .50 * window * 4 - (.55 + .55 * urgency) * flight
                   + np.where(primary, .20, -.35) + outlet * .60 * urgency
                   + must_convert * np.where(short == 0, .35, -.65 * short))
    advantage = throw_score - wait_score
    probability = 1 / (1 + np.exp(-3 * advantage))
    tokens = np.column_stack((
        np.zeros(count), 1 + bins[:, 0], 18 + bins[:, 1], 35 + bins[:, 2],
        52 + bins[:, 3], 69 + flags[:, 0], 71 + flags[:, 1],
        73 + flags[:, 2], 75 + bins[:, 4], np.full(count, 92)
    )).astype(np.int64)
    return torch.from_numpy(tokens), torch.tensor(probability, dtype=torch.float32)


def export(model, path):
    path.parent.mkdir(parents=True, exist_ok=True)
    tensors = [model.tokens.weight, model.positions.weight]
    for block in model.blocks:
        for layer in (block.norm1, block.qkv, block.projection, block.norm2, block.up, block.down):
            tensors.extend((layer.weight, layer.bias))
    tensors.extend((model.norm.weight, model.norm.bias, model.output.weight, model.output.bias))
    with path.open("wb") as stream:
        stream.write(b"FQBT")
        stream.write(struct.pack("<8i", 1, VOCAB, LENGTH, WIDTH, HEADS, HIDDEN, LAYERS, len(tensors)))
        for tensor in tensors:
            values = tensor.detach().cpu().contiguous().numpy().astype("<f4")
            stream.write(struct.pack("<i", values.size))
            stream.write(values.tobytes())


def load(path):
    model = FootballTransformer()
    with Path(path).open("rb") as stream, torch.no_grad():
        if stream.read(4) != b"FQBT" or struct.unpack("<8i", stream.read(32)) != (1, VOCAB, LENGTH, WIDTH, HEADS, HIDDEN, LAYERS, 30):
            raise ValueError("Unsupported football model")
        for parameter in model.parameters():
            count, = struct.unpack("<i", stream.read(4))
            if count != parameter.numel():
                raise ValueError("Invalid tensor size")
            values = np.frombuffer(stream.read(count * 4), dtype="<f4").copy()
            if not np.isfinite(values).all():
                raise ValueError("Non-finite model weights")
            parameter.copy_(torch.from_numpy(values).reshape(parameter.shape))
        if stream.read():
            raise ValueError("Trailing model data")
    return model


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, default=Path("artifacts/decision-model/trained"))
    parser.add_argument("--steps", type=int, default=1600)
    parser.add_argument("--threads", type=int, default=4)
    args = parser.parse_args()
    torch.set_num_threads(args.threads)
    torch.manual_seed(1937)
    model = FootballTransformer()
    train_tokens, train_probability = examples(65536, 1937)
    validation_tokens, validation_probability = examples(16384, 8193)
    training_sequences = {tuple(row) for row in train_tokens.tolist()}
    validation_indices = []
    for i, row in enumerate(validation_tokens.tolist()):
        key = tuple(row)
        if key not in training_sequences:
            validation_indices.append(i)
            training_sequences.add(key)
        if len(validation_indices) == 8192:
            break
    if len(validation_indices) != 8192:
        raise RuntimeError("Insufficient distinct validation examples.")
    validation_tokens = validation_tokens[validation_indices]
    validation_probability = validation_probability[validation_indices]
    # Adam implemented directly to keep this training tool independent of torch.compile.
    parameters = list(model.parameters())
    first = [torch.zeros_like(p) for p in parameters]
    second = [torch.zeros_like(p) for p in parameters]
    start = time.perf_counter()
    best_loss = float("inf")
    best_weights = None
    for step in range(1, args.steps + 1):
        indices = torch.randint(len(train_tokens), (128,))
        logits = model(train_tokens[indices])
        log_probability = F.log_softmax(logits, dim=-1)
        target = train_probability[indices]
        loss = -((1 - target) * log_probability[:, WAIT] + target * log_probability[:, THROW]).mean()
        loss.backward()
        learning_rate = .002 * (.15 + .85 * .5 * (1 + math.cos(math.pi * step / args.steps)))
        with torch.no_grad():
            norm = torch.sqrt(sum(p.grad.square().sum() for p in parameters))
            scale = torch.clamp(1 / (norm + 1e-6), max=1)
            for p, m, v in zip(parameters, first, second):
                gradient = p.grad * scale
                m.mul_(.9).add_(gradient, alpha=.1)
                v.mul_(.999).addcmul_(gradient, gradient, value=.001)
                p.addcdiv_(m / (1 - .9 ** step), (v / (1 - .999 ** step)).sqrt() + 1e-8, value=-learning_rate)
                p.grad = None
        if step % 100 == 0 or step == args.steps:
            model.eval()
            with torch.no_grad():
                predicted = torch.cat([model(batch).softmax(-1)[:, THROW] for batch in validation_tokens.split(256)])
                error = (predicted - validation_probability).abs().mean().item()
                agreement = ((predicted > .5) == (validation_probability > .5)).float().mean().item()
            print(json.dumps({"step": step, "loss": loss.item(), "validation_mae": error,
                              "agreement": agreement, "seconds": round(time.perf_counter() - start, 1)}), flush=True)
            if error < best_loss:
                best_loss = error
                best_weights = {key: value.detach().clone() for key, value in model.state_dict().items()}
            model.train()
    model.load_state_dict(best_weights)
    model.eval()
    path = args.output / "quarterback.fqbt"
    export(model, path)
    with torch.no_grad():
        probabilities = torch.cat([model(batch).softmax(-1)[:, THROW] for batch in validation_tokens.split(256)])
        parity_tokens = validation_tokens[:32]
        parity_logits = model(parity_tokens)[:, [WAIT, THROW]]
    (args.output / "parity.json").write_text(json.dumps({
        "tokens": parity_tokens.tolist(), "logits": parity_logits.tolist()
    }, indent=2))
    report = {
        "architecture": "2-layer causal transformer, learned positions, 4 attention heads, width 32, FFN 64, ReLU",
        "parameters": sum(p.numel() for p in parameters),
        "vocabulary": VOCAB, "context_tokens": LENGTH,
        "training_examples": len(train_tokens), "validation_examples": len(validation_tokens),
        "seed": 1937, "validation_seed": 8193, "steps": args.steps,
        "validation_split": "Distinct token sequences excluded from training.",
        "teacher": "Authored quarterback utility policy. Synthetic features. No human data or self-play.",
        "validation_mae": (probabilities - validation_probability).abs().mean().item(),
        "validation_action_agreement": ((probabilities > .5) == (validation_probability > .5)).float().mean().item(),
        "training_seconds": time.perf_counter() - start,
        "bytes": path.stat().st_size, "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
        "torch": torch.__version__,
    }
    (args.output / "training-report.json").write_text(json.dumps(report, indent=2))
    print(json.dumps(report, indent=2), flush=True)


if __name__ == "__main__":
    main()
