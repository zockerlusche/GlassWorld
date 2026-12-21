"""Find the player's own ComfyUI (A3102, B2514, D1055 b).

The game does not ship ComfyUI; a player may have one running. Instead of asking for its folder,
the service looks for it - only on this computer (127.0.0.1, B2459): the configured address
first, then the ports of content/ai/comfyui-discovery.json. A ComfyUI answers `/system_stats`;
its models folder comes from `/internal/folder_paths`. That route is internal to ComfyUI and may
change: when it fails or says something unexpected, the address is still known but the folder is
not, and the self-check says `folder_unknown` as before. A folder the player named always wins.
"""

from __future__ import annotations

import json
import time
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path, PureWindowsPath
from typing import Any, cast
from urllib.parse import urlsplit

import httpx

LOCAL_HOST = "127.0.0.1"
LOCAL_NAMES = frozenset({"127.0.0.1", "localhost", "::1"})
# The model kinds whose folders sit directly in ComfyUI's models folder (models/<kind>).
MODEL_KINDS = ("vae", "text_encoders", "diffusion_models", "checkpoints")
# Folder names a model kind's first folder has (diffusion_models lists models/unet first).
FOLDER_NAMES = frozenset(
    {"vae", "text_encoders", "clip", "diffusion_models", "unet", "checkpoints"}
)


@dataclass(frozen=True)
class Discovery:
    """content/ai/comfyui-discovery.json."""

    ports: tuple[int, ...]
    timeout_s: float
    search_again_s: float


@dataclass(frozen=True)
class Found:
    """A ComfyUI that answered: its address and, if it said so, its models folder."""

    url: str
    models_dir: Path | None


def load_discovery(path: Path) -> Discovery:
    data: dict[str, Any] = json.loads(path.read_text(encoding="utf-8"))
    return Discovery(
        ports=tuple(int(p) for p in data["ports"]),
        timeout_s=float(data["timeout_s"]),
        search_again_s=float(data["search_again_s"]),
    )


def candidates(configured: str | None, ports: tuple[int, ...]) -> list[str]:
    """The addresses to try, in order: the configured one if it is local, then the ports."""
    urls: list[str] = []
    if configured:
        parts = urlsplit(configured)
        if parts.hostname in LOCAL_NAMES:
            urls.append(configured.rstrip("/"))
    for port in ports:
        url = f"http://{LOCAL_HOST}:{port}"
        if url not in urls:
            urls.append(url)
    return urls


def models_folder(folder_paths: object) -> Path | None:
    """ComfyUI's models folder from /internal/folder_paths: the parent of a model kind's first
    folder (models/vae -> models). None when the answer does not look as expected."""
    if not isinstance(folder_paths, dict):
        return None
    listed = cast(dict[str, object], folder_paths)
    for kind in MODEL_KINDS:
        paths = listed.get(kind)
        if not isinstance(paths, list) or not paths:
            continue
        first = cast(list[object], paths)[0]
        if isinstance(first, list) and first:
            first = cast(list[object], first)[0]  # older answer: [[folders], [extensions]]
        if not isinstance(first, str) or not first:
            continue
        # ComfyUI on Windows answers with backslashes; PureWindowsPath reads both kinds.
        folder = PureWindowsPath(first) if "\\" in first else Path(first)
        if folder.name.lower() not in FOLDER_NAMES:
            continue  # extra_model_paths elsewhere: not the models folder itself
        return Path(str(folder.parent))
    return None


class ComfyFinder:
    """Looks for a running ComfyUI; remembers what it found, searches again only now and then."""

    def __init__(
        self,
        discovery: Discovery,
        configured_url: str | None,
        *,
        transport: httpx.AsyncBaseTransport | None = None,
        clock: Callable[[], float] = time.monotonic,
        is_dir: Callable[[Path], bool] = Path.is_dir,
    ) -> None:
        self._discovery = discovery
        self._urls = candidates(configured_url, discovery.ports)
        self._transport = transport
        self._clock = clock
        self._is_dir = is_dir
        self._found: Found | None = None
        self._searched_at: float | None = None

    @property
    def found(self) -> Found | None:
        return self._found

    async def find(self, *, force: bool = False) -> Found | None:
        """What answers now. While nothing (or no folder) was found, search again at most every
        `search_again_s`; once a folder is known, it is only checked when forced."""
        complete = self._found is not None and self._found.models_dir is not None
        now = self._clock()
        recent = (
            self._searched_at is not None
            and now - self._searched_at < self._discovery.search_again_s
        )
        if not force and (complete or recent):
            return self._found
        self._searched_at = now
        self._found = await self._search()
        return self._found

    async def _search(self) -> Found | None:
        timeout = self._discovery.timeout_s
        async with httpx.AsyncClient(transport=self._transport) as client:
            for url in self._urls:
                try:
                    response = await client.get(f"{url}/system_stats", timeout=timeout)
                    response.raise_for_status()
                    response.json()
                except (httpx.HTTPError, ValueError):
                    continue
                return Found(url, await self._folder(client, url, timeout))
        return None

    async def _folder(self, client: httpx.AsyncClient, url: str, timeout: float) -> Path | None:
        try:
            response = await client.get(f"{url}/internal/folder_paths", timeout=timeout)
            response.raise_for_status()
            folder = models_folder(response.json())
        except (httpx.HTTPError, ValueError):
            return None
        return folder if folder is not None and self._is_dir(folder) else None
