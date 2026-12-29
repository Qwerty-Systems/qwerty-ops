"""Read-only bridge to jobpipe (job-pipeline-tool) for the Career screen.

jobpipe is the single source of truth for the job-search pipeline -- it is
run for real via its own CLI/cron jobs (see job-pipeline-tool's README:
`jobpipe daily`, `jobpipe weekly`, scheduled tasks), wherever that's
convenient (the user's own machine, or a cron job on the same host as this
container). This module never drives jobpipe: it only opens the same
JOBPIPE_HOME data directory (a volume shared with wherever jobpipe actually
runs) and reads its status report, the same way the Clients screen reads
ITFlow read-only.

The jobpipe package itself is vendored under vendor/job-pipeline-tool and
pip-installed into this image (see Dockerfile) -- it has zero required
dependencies, so this adds no new runtime deps.

Degrades honestly, same pattern as itflow_client.py:
- JOBPIPE_HOME not set -> JobPipeNotConfigured
- JOBPIPE_HOME set but the package isn't installed, or the data dir/db
  can't be opened -> JobPipeUnavailable
Callers should fall back to an honest stub on either, never fabricate data.
"""

from __future__ import annotations

import os


class JobPipeNotConfigured(RuntimeError):
    """JOBPIPE_HOME isn't set, so there's nowhere to read jobpipe's data from."""


class JobPipeUnavailable(RuntimeError):
    """JOBPIPE_HOME is set, but jobpipe's data couldn't be read."""


def is_configured() -> bool:
    return bool(os.environ.get("JOBPIPE_HOME"))


def status_report() -> dict:
    """jobpipe's own digest: pipeline counts, needs-your-decision, closing
    soon, follow-up-now, ghosting candidates -- see jobpipe.report.build_report.
    """
    home = os.environ.get("JOBPIPE_HOME", "")
    if not home:
        raise JobPipeNotConfigured("JOBPIPE_HOME is not set")
    try:
        from jobpipe.api import JobPipe
    except ImportError as exc:
        raise JobPipeUnavailable(f"jobpipe package is not installed: {exc}") from exc
    try:
        return JobPipe(home).status_report()
    except Exception as exc:  # missing/corrupt db, bad permissions, etc.
        raise JobPipeUnavailable(str(exc)) from exc


def list_applications() -> list[dict]:
    """All tracked applications (role, company, status, approval, fitScore, ...)."""
    home = os.environ.get("JOBPIPE_HOME", "")
    if not home:
        raise JobPipeNotConfigured("JOBPIPE_HOME is not set")
    try:
        from jobpipe.api import JobPipe
    except ImportError as exc:
        raise JobPipeUnavailable(f"jobpipe package is not installed: {exc}") from exc
    try:
        return JobPipe(home).list_applications()
    except Exception as exc:
        raise JobPipeUnavailable(str(exc)) from exc
