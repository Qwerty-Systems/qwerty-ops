"""Where jobpipe keeps its data. Personal data never lives in the package itself."""

from __future__ import annotations

import os
from pathlib import Path


def data_dir(override: str | os.PathLike | None = None) -> Path:
    """Resolve the data directory: explicit override, then $JOBPIPE_HOME, then ~/.jobpipe."""
    raw = override or os.environ.get("JOBPIPE_HOME") or Path.home() / ".jobpipe"
    path = Path(raw).expanduser()
    path.mkdir(parents=True, exist_ok=True)
    (path / "documents").mkdir(exist_ok=True)
    return path
