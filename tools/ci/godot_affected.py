"""Whether a change can matter to the Godot smoke test (tools/godot-smoke.sh).

Reads the changed files from stdin, one per line, and prints ``true`` or ``false``. Everything
counts unless it is listed here as having nothing to do with the game, so a new folder runs the
test. An empty list counts too: then the changed files could not be found out.
"""

from __future__ import annotations

import re
import sys
from collections.abc import Iterable

# The game shows docs/licenses; the smoke test uses its own scripts in tools/.
NOT_THE_GAME = re.compile(
    r"docs/(?!licenses/)"
    r"|ai-service/|prompts/|tests/|contracts/(python|tests)/"
    r"|tools/(?!godot-smoke\.sh$|ci/godot)"
    r"|[^/]+\.md$|LICENSE$|pyproject\.toml$|uv\.lock$|\.python-version$"
)


def affects_godot(files: Iterable[str]) -> bool:
    names = [name.strip() for name in files if name.strip()]
    return not names or any(NOT_THE_GAME.match(name) is None for name in names)


if __name__ == "__main__":
    print("true" if affects_godot(sys.stdin) else "false")
