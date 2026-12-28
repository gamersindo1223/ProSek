"""Check a --preview --check-cast player log over a singing, moving interval."""

import argparse
import re
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("--expected", type=int, required=True, help="Number of imported main actors")
    face = parser.add_mutually_exclusive_group()
    face.add_argument("--check-face", action="store_true", help="Require vowel response, independent eyes and neutral reset")
    face.add_argument("--cast-mute", action="store_true", help="Require disabled face sync")
    parser.add_argument("--cast-static", action="store_true", help="Require disabled spring physics")
    args = parser.parse_args()
    log = args.log.read_text(encoding="utf-8", errors="replace")
    assert "[ProSek] preview complete" in log, "incomplete preview"
    assert not re.search(r"original kept|Exception\b|No playable character track|unsupported=[1-9]|Cast check failed|Shader error", log), "check player warnings"
    assert re.search(r"stage materials=\d+ unsupported=0 \| dancer materials=[1-9]\d* unsupported=0", log), "missing material check"
    rows = re.findall(r"sample (\S+) t=([\d.]+) arm=(.*?) mouthMotion=([\d.]+) movingSprings=(\d+)", log)
    names = sorted({r[0] for r in rows})
    assert len(names) == args.expected > 0, names
    bound = re.findall(r"\[ProSek\] Cast (Dancer_\w+): .* springs=(\d+)", log)
    assert sorted(name for name, _ in bound) == names, "unexpected or unsampled actor"
    assert all((int(count) == 0) == args.cast_static for _, count in bound), "spring binding does not match requested mode"
    if args.cast_mute:
        assert "[ProSek] face probe " not in log, "face still bound when muted"
    if args.check_face:
        probes = re.findall(r"face probe (\S+) vowels=5 distinct=([1-5]) splitEyes=True neutral=True", log)
        assert sorted(name for name, _ in probes) == names, "missing or failed face probe"
        print("distinct vowel poses:", dict(probes))
    for name in names:
        samples = [r for r in rows if r[0] == name]
        poses = {r[2] for r in samples}
        lips = {float(r[3]) for r in samples}
        springs = max(int(r[4]) for r in samples)
        print(name, len(poses), "poses; mouth states", len(lips), "moving springs", springs)
        assert len({r[1] for r in samples}) >= 10 and len(poses) > 1, name
        if args.cast_mute:
            assert lips == {0.0}, f"{name}: mouth moved while muted"
        else:
            assert len(lips) > 1, f"{name}: static destination mouth"
        assert (springs == 0) == args.cast_static, f"{name}: unexpected spring motion"


if __name__ == "__main__":
    main()
