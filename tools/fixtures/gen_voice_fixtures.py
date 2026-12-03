"""Generate voice-profile parity fixtures from the Python app's own code.

Runs the real app/transcription/voice_profiles.py on synthetic scenarios (random vectors,
made-up names) and records inputs and outputs. tests/Witnix.Contract.Tests replays them
against the .NET port. No real recording or voice data is involved.

Usage: python gen_voice_fixtures.py <Witnix python repo> <out.json>
"""
import json
import shutil
import sys
import tempfile
from pathlib import Path

import numpy as np

sys.path.insert(0, sys.argv[1])
from app.transcription import voice_profiles as vp  # noqa: E402

rng = np.random.default_rng(128)
NAMES = ["Ana", "Bruno", "Célia", "Davi", "Érica", "Fábio"]


def vec(dim, base=None, noise=0.0):
    v = rng.normal(size=dim) if base is None else np.asarray(base) + rng.normal(size=dim) * noise
    return [float(x) for x in v]


def matches_out(m):
    return {label: {"name": name, "score": score} for label, (name, score) in m.items()}


fixtures = {"match_speakers": [], "store": [], "apply": []}

# match_speakers: profiles, speakers near some of them, others random; varied thresholds and exclusions
for case in range(40):
    dim = 256 if case % 4 == 0 else 8
    names = list(rng.choice(NAMES, size=int(rng.integers(1, 5)), replace=False))
    profiles = {n: vp._unit(np.asarray(vec(dim))) for n in names}
    embeddings = {}
    for i in range(int(rng.integers(1, 6))):
        label = f"SPEAKER_{i:02d}"
        if rng.random() < 0.6:
            embeddings[label] = vec(dim, profiles[rng.choice(names)] * 3, noise=float(rng.uniform(0.05, 1.2)))
        else:
            embeddings[label] = vec(dim)
    if case % 7 == 0:
        embeddings["SPEAKER_99"] = [0.0] * dim  # zero-padded row: never matches
    if case % 9 == 0:
        embeddings["SPEAKER_98"] = vec(dim + 1)  # other dimension: ignored
    threshold = float(rng.choice([0.5, 0.6, 0.75, 0.9]))
    exclude = list(rng.choice(names, size=int(rng.integers(0, 2)), replace=False))
    m = vp.match_speakers(embeddings, profiles, threshold, exclude_names=exclude)
    fixtures["match_speakers"].append({
        "embeddings": embeddings,
        "profiles": {n: [float(x) for x in v] for n, v in profiles.items()},
        "threshold": threshold,
        "exclude": exclude,
        "expected": matches_out(m),
    })

# store: a sequence of set_recording / delete_profile, then profiles() and summary()
tmp = Path(tempfile.mkdtemp())
try:
    for case in range(15):
        path = tmp / f"store{case}.json"
        store = vp.VoiceProfileStore(path)
        ops = []
        for _ in range(int(rng.integers(2, 8))):
            if rng.random() < 0.8:
                rec = f"recording_2026101{int(rng.integers(0, 4))}_120000"
                named = {}
                for i in range(int(rng.integers(0, 4))):
                    name = str(rng.choice(NAMES + ["", "  "]))
                    named[f"SPEAKER_{i:02d}"] = [name, vec(8)]
                model = vp.EMBEDDING_MODEL_ID if rng.random() < 0.85 else "other/model"
                changed = store.set_recording(rec, {k: (n, v) for k, (n, v) in named.items()}, model_id=model)
                ops.append({"op": "set", "recording": rec, "named": named, "model": model, "changed": changed})
            else:
                name = str(rng.choice(NAMES))
                store.delete_profile(name)
                ops.append({"op": "delete", "name": name})
        fixtures["store"].append({
            "ops": ops,
            "profiles": {n: [float(x) for x in v] for n, v in store.profiles().items()},
            "summary": [[n, c] for n, c in store.summary()],
        })

    # apply_to_recording, then a user edit through train_from_names
    for case in range(15):
        store_path = tmp / f"apply{case}.json"
        store = vp.VoiceProfileStore(store_path)
        people = {n: vec(8) for n in rng.choice(NAMES, size=3, replace=False)}
        for n, v in people.items():
            store.set_recording("recording_seed", {f"S_{n}": (n, v)})
        seed = json.loads(store_path.read_text(encoding="utf-8"))
        rec_dir = tmp / f"recording_2026102{case % 10}_0900{case:02d}"
        rec_dir.mkdir()
        embeddings = {}
        for i, (n, v) in enumerate(people.items()):
            if rng.random() < 0.8:
                embeddings[f"SPEAKER_{i:02d}"] = vec(8, np.asarray(v), noise=float(rng.uniform(0.05, 0.6)))
        embeddings["SPEAKER_09"] = vec(8)
        speaker_names = {}
        if rng.random() < 0.5 and embeddings:
            speaker_names[next(iter(embeddings))] = str(rng.choice(NAMES))
        previous = {}
        if rng.random() < 0.4 and embeddings:
            label = list(embeddings)[-1]
            previous[label] = {"name": str(rng.choice(NAMES)), "score": 0.8}
            speaker_names.setdefault(label, previous[label]["name"])
            vp.save_voice_matches(rec_dir, {label: (previous[label]["name"], 0.8)})
        filled, matches = vp.apply_to_recording(rec_dir, {k: np.asarray(v) for k, v in embeddings.items()}, speaker_names, store)
        after_apply = json.loads(store_path.read_text(encoding="utf-8"))
        edit = dict(filled)
        if edit:
            edit[next(iter(edit))] = str(rng.choice(NAMES))
        trained = vp.train_from_names(rec_dir, edit, store)
        fixtures["apply"].append({
            "seed_store": seed,
            "recording": rec_dir.name,
            "embeddings": embeddings,
            "speaker_names": speaker_names,
            "previous_matches": previous,
            "expected_names": filled,
            "expected_matches": matches_out(matches),
            "store_after_apply": after_apply,
            "edit": edit,
            "trained": trained,
            "store_after_edit": json.loads(store_path.read_text(encoding="utf-8")),
        })
finally:
    shutil.rmtree(tmp)

Path(sys.argv[2]).write_text(json.dumps(fixtures, ensure_ascii=False, indent=1), encoding="utf-8")
print({k: len(v) for k, v in fixtures.items()})
