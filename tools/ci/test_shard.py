"""A3143: run one part of a built xUnit v3 test project, so CI can split a long project over jobs.

The parts go round-robin over the sorted test classes (part i of n takes every n-th class from
the i-th on): every class runs in exactly one part, a new class falls into a part by itself, and
the parts stay about even (Simulation.Tests, L10970: 23-27 % each of 4). With one part the whole
project runs, unfiltered.

usage: python3 tools/ci/test_shard.py tests/Simulation.Tests --parts 4 --part 1 [--config Release]
Exit code: the test program's (0 green), 2 if the test program or its classes are missing.
"""

from __future__ import annotations

import argparse
import subprocess
import sys
from pathlib import Path


def program(project: Path, config: str) -> Path | None:
    """The built test program (apphost) of a project: bin/<config>/<tfm>/GlassWorld.<name>."""
    for tfm in sorted((project / "bin" / config).glob("net*")):
        for name in (f"GlassWorld.{project.name}", f"GlassWorld.{project.name}.exe"):
            if (tfm / name).is_file():
                return tfm / name
    return None


def classes(exe: Path) -> list[str]:
    """The project's test classes, as the test program lists them."""
    out = subprocess.run(
        [str(exe), "-list", "classes", "-noColor"], capture_output=True, text=True, check=True
    ).stdout
    return sorted(
        {
            line.strip()
            for line in out.splitlines()
            if line.strip().count(".") >= 1 and " " not in line.strip()
        }
    )


def part_of(names: list[str], parts: int, part: int) -> list[str]:
    """Part `part` (1-based) of `parts`: every parts-th class of the sorted list from part-1."""
    if not 1 <= part <= parts:
        raise ValueError(f"part {part} of {parts}")
    return sorted(names)[part - 1 :: parts]


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Run one part of a built xUnit v3 test project.")
    parser.add_argument("project", type=Path)
    parser.add_argument("--parts", type=int, default=1)
    parser.add_argument("--part", type=int, default=1)
    parser.add_argument("--config", default="Release")
    args = parser.parse_args(argv)
    exe = program(args.project, args.config)
    if exe is None:
        print(f"SHARD_NO_PROGRAM no built test program under {args.project}/bin/{args.config}")
        return 2
    command = [str(exe), "-noColor"]
    if args.parts > 1:
        mine = part_of(classes(exe), args.parts, args.part)
        if not mine:
            print(f"SHARD_EMPTY part {args.part} of {args.parts} has no class")
            return 2
        print(f"SHARD part {args.part}/{args.parts}: {len(mine)} classes", flush=True)
        for name in mine:
            command += ["-class", name]
    return subprocess.call(command)


if __name__ == "__main__":
    sys.exit(main())
