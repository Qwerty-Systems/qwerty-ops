# vendor/

Source for the two other tools qwerty-ops reads real data from, kept here
(with your explicit okay to publish them in this public repo) so both
tools and the integration code that reads them live together, buildable
from a single checkout.

## job-pipeline-tool

Core `jobpipe` package (zero required runtime dependencies) -- `src/`,
`pyproject.toml`, `README.md` only. `seed/` (your personal profile and
application data) and the unrelated SakaTaka admin-CRUD patches from an
earlier, mismatched upload are not included.

Installed into the qwerty-ops image by the Dockerfile. `app/jobpipe_client.py`
opens whatever `JOBPIPE_HOME` points at (a data directory shared with
wherever you actually run `jobpipe daily`/`jobpipe weekly` -- its own
CLI/cron, never driven from qwerty-ops) and reads its status report for
the Career screen (`/ui/career`). See the main README's "Career, for
real" entry and `docker-compose.*.yml` for the `JOBPIPE_HOME` volume.

## KinectSuite

The WPF/.NET Kinect-for-Xbox-360 home-lab agent suite -- full source,
minus its own `bin/`/`obj/`/`.vs` build output (gitignored, see above).
Not a Python package, so nothing here gets installed into the qwerty-ops
image; it's reference source plus whatever the Lab screen's real-data
client (if/when built) talks to over its local HTTP API
(`docs/INTEGRATIONS.md` -> `GET http://<host>:8787/api/status`, running
on your own home PC/LAN, not something this container drives).
