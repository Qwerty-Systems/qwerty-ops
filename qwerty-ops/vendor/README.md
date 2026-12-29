# vendor/

Third-party or personal tools that `qwerty-ops` can optionally build
against, dropped in here by you before building the Docker image --
deliberately **not** checked into this repo (`qwerty-ops/qwerty-ops` is
public), since each one is your own code, not this project's.

## job-pipeline-tool (optional, for the Career screen)

`app/jobpipe_client.py` and `/ui/career` read a vendored copy of
`job-pipeline-tool`'s core `jobpipe` package (it has zero required
dependencies) to show real pipeline data instead of an honest stub. To
enable it:

```bash
cp -r /path/to/your/job-pipeline-tool vendor/job-pipeline-tool
# keep only what the Dockerfile needs -- src/, pyproject.toml, README.md
# are enough; leave out seed/ (it's your personal profile/application
# data) and anything else you don't want baked into the image.
```

Then set `JOBPIPE_HOME` in `.env` to the same data directory your real
`jobpipe` CLI/cron jobs write to (see the main README's "Career, for
real" entry and both `docker-compose.*.yml` files for the volume
mount). Without `vendor/job-pipeline-tool/pyproject.toml` present, the
image still builds fine and the Career screen just shows its stub.
