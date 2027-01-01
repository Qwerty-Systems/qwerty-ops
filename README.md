# qwerty-stack

A thin slice across the three things you asked for, wired so they can grow
independently: business ops (ideas → viability → projects → leads),
career (your existing `jobpipe`), and a single agent that can see and act
on all of it plus ITFlow. Each piece is deliberately small; deepen whichever
one earns its keep first.

## Documentation

This code is one piece of a larger plan. The design work lives outside the
repo, as living Claude docs and a design canvas — linked here rather than
duplicated so they stay current:

| Doc | What it covers |
|---|---|
| [Qwerty Assistant Stack: Design Spec v2](https://claude.ai/artifact/UrLyxTSFNP2xPUiqcnS5Af) | The full architecture, data model, viability framework, agent/MCP surface, security model, build-status table (what's shipped here vs. still design-only), and open decisions. Start here. |
| [ITFlow: Full Feature Documentation](https://claude.ai/artifact/36EfnkYE59BRBFjniKbsT6) | Everything ITFlow itself does (clients, service desk, billing, timesheets, client portal, REST API) and how `itflow-bridge` maps onto it. |
| [Qwerty Ops: Full Platform Designs](https://claude.ai/artifact/QLJUJEo11y6kT5RReYTxu8) | UI mockups for every planned screen, web and mobile — Today, Ideas, Projects, Pipeline, Clients, Finance (sms_stat), Career, Lab (KinectSuite), Approvals, Agent (chat), Settings, and a brand kit. Use this as the target when building each screen for real. Source files (not standalone pages — see caveat there) are checked into [`design/`](./design). |
| [`docs/archive/`](./docs/archive) | The original v1 design spec (.docx/.pdf) and its standalone UI mockups export, from before v2. History, not the current target — v2 and the Platform Designs canvas above supersede it. |

## What's in here

## What's in here

| Piece | What it is | Status |
|---|---|---|
| `qwerty-ops/` | New. Ideas, viability scoring, project/task tracking, leads, approvals, finance (sms_stat bridge), and a chat surface over a home Ollama model. FastAPI + Postgres (SQLite fallback for local dev), a Redis-backed home job queue, a dashboard, and an MCP server. | Built this session, tests passing. |
| `itflow-bridge/` | New. A small MCP server that reads/writes your existing ITFlow instance (clients, tickets) over its REST API. | Built against ITFlow's documented `clients/read` and `tickets/create` endpoints; verify any other endpoint you add against `https://docs.itflow.org/api` for your ITFlow version first. |
| `job-pipeline-tool/` (vendored into qwerty-ops, core only) | Job search, scoring, CV/letter drafting, approval-gated tracking. Already ships its own MCP server (`jobpipe-mcp`). | Wired for real, read-only — see "Career, for real" below. |
| `KinectSuite/` (vendored into qwerty-ops as reference source, `vendor/KinectSuite`) | Kinect rig + its own local agent team (Kin/Hands/Eyes/Ledger/Builder/Pulse), local HTTP API, and MCP server. | Wired for real, read-only, thinner than the mock — see "Lab, for real" below. |
| `sms_stat` (yours, not touched) | Flutter app, Android-only, parses M-Pesa SMS into transaction analytics. | Bridged via its own CSV export — see "Using qwerty-ops day to day". Matches the **Finance** screen in the design. |

ITFlow itself keeps doing what it already does (clients, billing, tickets,
vault); nothing here replaces it.

## Architecture

```
Linode (already runs ITFlow + other sites)        Your machine (heavy stuff)
├── ITFlow                      <─ bridge reads ──┤
├── qwerty-ops  (new, :8900)                      ├── Ollama / local models
├── qwerty-ops-db   (Postgres, 127.0.0.1:5433)     ├── Obsidian (free) — local
├── qwerty-ops-redis (Redis, 127.0.0.1:6380)       │   knowledge base / vault
├── itflow-bridge  (new MCP, :8902)                ├── Hermes Desktop / Claude
├── jobpipe UI + jobpipe-mcp                        │   Desktop (the agent you
└── reverse proxy (Caddy/nginx you already run)    │   actually talk to)
                                                    ├── scripts/home_worker.py
                                                    │   (pulls jobs off Redis,
                                                    │   e.g. Ollama chat calls)
                                                    └── KinectSuite, sms_stat,
                                                        Cloudflare Tunnel client
```

Ollama and Obsidian (free tier) both run on your machine alongside the
model inference — Ollama serves local models to the agent, Obsidian holds
the knowledge base the agent reads/writes (notes, reports, context),
synced however you choose (see the design spec's Settings screen for the
intended toggles).

The agent (Hermes, or Claude Desktop) is the thing you talk to day to day.
It runs wherever is convenient — most likely your own machine, since that's
where the model inference happens — and connects out to `qwerty-ops` and
`itflow-bridge` on the Linode box over HTTPS. `jobpipe` can run on either
side; its daily search/scoring is light, but its CV drafting is the one
part worth pointing at a bigger local model if you have one.

**Cloudflare Tunnel** only matters in the direction something on the
Linode box needs to reach your home machine — for example, if you want
`jobpipe`'s scheduled daily run (on Linode) to call your local Ollama for
drafting instead of a cloud model. If you don't need that, you don't need
the tunnel at all for this first slice: everything above only requires
the Linode services to be reachable from wherever the agent runs, which a
normal HTTPS reverse-proxy entry handles.

If you do want it: run `cloudflared tunnel` on your machine pointing at
`http://localhost:11434` (Ollama), give it a hostname like
`ollama.internal.qwerty.co.ke`, and put that in whichever `.env` needs to
reach it. Keep it on a Cloudflare Access policy, not open to the internet.

A different, simpler use of the same pattern doesn't need a tunnel at
all: `scripts/home_worker.py` runs on your machine and *pulls* jobs off
`qwerty-ops-redis` (nothing needs to reach in to your home PC — the
worker reaches out). See "The home job queue" below.

## Deploy

Two separate compose files, same `.env` format, same port numbers (so
the two are never both bindable on one host by accident):

- **`docker-compose.cloud.yml`** — the Linode box, alongside your
  existing ITFlow and other sites.
- **`docker-compose.local.yml`** — your own machine (e.g. the ProBook),
  for development; container names are suffixed `-local` and nothing
  restarts automatically on reboot. Skip it entirely for a faster loop:
  `pip install -e .` with no `DATABASE_URL` set falls back to a local
  SQLite file.

```bash
cd qwerty-stack
cp .env.example .env
nano .env   # ITFLOW_BASE_URL + API key, QWERTYOPS_DB_PASSWORD, and (if you
            # want the daily backup script to also dump ITFlow) the
            # ITFLOW_DB_* vars
docker compose -f docker-compose.cloud.yml up -d --build   # or docker-compose.local.yml
curl localhost:8900/health        # qwerty-ops
```

Either file brings up four containers: `qwerty-ops` (:8900),
`itflow-bridge` (:8902), `qwerty-ops-db` (Postgres 16, bound to
`127.0.0.1:5433` so it never collides with ITFlow's own MariaDB or
anything else on the box), and `qwerty-ops-redis` (Redis 7, bound to
`127.0.0.1:6380`). `qwerty-ops` talks to the first two over the compose
network via `DATABASE_URL` and `REDIS_URL`, set automatically in
whichever compose file you ran. Both database ports are published to
`127.0.0.1` only, not the public interface.

On the Linode box, put the two HTTP services behind your existing
reverse proxy on subdomains (e.g. `ops.qwerty.co.ke` →
`127.0.0.1:8900`, `itflow-bridge.qwerty.co.ke` → `127.0.0.1:8902`),
with HTTPS and ideally Cloudflare Access in front — these hold business
data and a key into ITFlow, so don't expose them unauthenticated. On
your own machine there's no reverse proxy needed — just hit
`localhost:8900` directly.

### The home job queue

`qwerty-ops` can hand work it can't or shouldn't do itself (chiefly:
calling your local Ollama) to your home machine, without opening any
inbound port there:

1. On your machine: `cd qwerty-ops && pip install -e . && REDIS_URL=redis://ops.qwerty.co.ke:6380/0 python scripts/home_worker.py`
   (point `REDIS_URL` at wherever Redis is reachable from home — over
   the Cloudflare Tunnel above, a VPN, or Redis's own TLS/auth if you
   expose it directly; the compose file only binds it to localhost on
   the Linode box, so pick one of those routes).
2. Anything that pushes a job — `POST /jobs {"kind": "ollama_chat", "args": {...}}`,
   or the agent's `push_home_job` MCP tool — lands in the queue; the
   worker on your machine picks it up, runs it (currently `ping` and
   `ollama_chat`), and writes the result back.
3. `GET /jobs/{id}/result` (or `get_home_job_result`) polls for it —
   202 while pending, the result once the worker's done.

If no worker is running, jobs just queue up; nothing times out or
errors on the `qwerty-ops` side.

### Backups

`scripts/backup.sh` dumps both databases daily — `qwerty-ops`'s Postgres
(`pg_dump`) and, if `ITFLOW_DB_*` is set in `.env`, ITFlow's MariaDB
(`mariadb-dump`) — gzipped into `$BACKUP_DIR/postgres/` and
`$BACKUP_DIR/mariadb/`. It keeps every daily backup for 7 days; after
that it keeps only Sundays, and prunes those too after
`WEEKLY_RETENTION_WEEKS` (default 8) weeks. Either dump is skipped
cleanly (with a log line) if its password env var isn't set. Wire it up
with cron:

```bash
crontab -e   # paste in scripts/crontab.example (adjust the path), runs nightly at 2am
```

## Wire the agent

1. Install `job-pipeline-tool` (`pip install -e ".[all]"`, `jobpipe init
   --profile seed/profile.json --hub seed/hub-data`) wherever you'll run
   the agent.
2. Copy `agent-config/mcp-config.example.json` into Hermes Desktop's or
   Claude Desktop's MCP config, filling in your real subdomains. qwerty-ops's
   entry points at `https://ops.qwerty.co.ke/mcp` — that's the same
   process and port as the REST API and dashboard (:8900): `app/api.py`
   mounts the MCP server at `/mcp` directly, so there's one thing to run,
   one port to proxy, and one `QWERTYOPS_API_KEY` guarding both faces of
   it. itflow-bridge's MCP server is its own separate process/port
   (:8902) with its own `ITFLOW_BRIDGE_API_KEY`. If you set either key,
   add an `X-API-Key` header with it to that server's entry in your MCP
   config.
3. Restart the agent. It should now see tools from all three servers —
   try "what's in my digest across ops and jobpipe" to check all three
   respond.

## Using qwerty-ops day to day

- `POST /ideas` or the agent's `create_idea` tool to log an idea; it's
  scored immediately (0–100: market signal 30%, strategic fit 20%,
  technical fit 20%, ROI 20%, effort 10%). ≥70 = Pursue, 50–69 = Explore
  further, <50 = Park. Treat it as a first pass, same as jobpipe's fit
  score — rewrite the inputs once you know more.
- `promote_idea_to_project` turns a "Pursue" idea into a tracked project
  in one call.
- `digest` (also the `/` dashboard) is the one-screen view: ideas waiting
  on a decision, top ideas to pursue, active projects, open leads.
- Leads carry an `itflow_client_id` field — once a lead becomes a real
  client, create them in ITFlow (`itflow_create_client`) and link the
  lead to that id with `set_lead_status`.
- For anything consequential, the agent can propose instead of act:
  `POST /approvals` (or the `request_approval` MCP tool) with
  `apply_fn` (one of `set_idea_status`, `promote_idea_to_project`,
  `set_project_status`, `set_lead_status`) and the exact `apply_args`
  that action needs. It sits as `pending` — see them with
  `GET /approvals?status=pending` (also on `digest`) — until a human
  calls `POST /approvals/{id}/decide {"decision": "approve"}` (actually
  runs the action) or `"reject"` (closes it, nothing runs). Left
  undecided, it auto-expires after `expires_in_days` (default 7) and is
  never applied. `apply_fn` is checked against an allowlist both when
  the approval is requested and when it's decided, so nothing outside
  those four actions can be triggered this way yet.
- **sms_stat (Finance)** — sms_stat already has a CSV export matching its
  `MpesaTransaction` model (Date, Time, Code, Type, Amount, Fee,
  BalanceAfter, Counterparty, AccountOrPhone, SenderAddress, RawMessage);
  share/save that export from the phone, then `POST /finance/import`
  with the raw CSV as the body (or the agent's `import_finance_csv`
  tool). It's matched by M-Pesa transaction type to a business category
  (Paybill, P2P In/Out, Airtime, Salary, …) and deduplicated by M-Pesa
  code, so re-importing an overlapping export is always safe.
  `GET /finance/summary` gives the monthly in/out/net/fees and category
  breakdown the **Finance** screen's cards need; `GET
  /finance/transactions` lists/filters individual transactions;
  `POST /finance/transactions/{id}/category` recategorizes one by hand;
  `GET /finance/export.csv` re-exports what's stored (for the screen's
  own "CSV export" button).
- **Agent chat** (the **Agent** screen) — `POST /chat {"message": "..."}`
  (omit `conversation_id` to start a new one) stores the message, builds
  source citations from a keyword search over ideas/projects/leads (and
  a finance summary for money-shaped questions), and hands the actual
  reply to the home job queue as an `ollama_chat` job — so it needs
  `scripts/home_worker.py` running at home and reachable, same as any
  other home job. The reply comes back `"pending"`; `GET
  /chat/{conversation_id}` resolves it against the job queue on every
  read, filling it in once the worker's answered (or marking it
  `"error"` if the job failed). This is a fallback chat surface for when
  you're away from Hermes/Claude Desktop, not a replacement for it —
  that agent already has every MCP tool here directly.

## Suggested next rounds, once this is in daily use

1. **jobpipe hosting** — get it running on a schedule (its own
   `examples/crontab.txt` / `schedule_windows.ps1`) and its UI behind the
   same reverse proxy, so you check it the same way as `qwerty-ops`.
2. **ITFlow projects** — ITFlow itself has no project module, which is
   why `qwerty-ops` has one; decide whether client-facing project status
   should live there too, or stay agent-only for now.
3. **KinectSuite** — bring its MCP server into the same agent config
   once you want voice/gesture control of any of this. Matches the **Lab**
   screen in the design.
4. ~~**sms_stat bridge**~~ — built: CSV import, categorization, summary,
   and export (see "Using qwerty-ops day to day"). It's manual (export
   from the phone, then import) rather than an on-device sync — wiring
   sms_stat to push its export automatically (e.g. on a schedule, via
   Cloudflare Tunnel or a share-to intent) is a follow-up if the manual
   step gets old.
5. ~~**Agent chat surface**~~ — built, as a lightweight fallback for when
   you're not at Hermes/Claude Desktop, not a second agent: a browser
   chat (`POST /chat`, `GET /chat`, `GET /chat/{id}`) that does a naive
   keyword search across ideas/projects/leads (plus a finance summary
   for money-shaped questions) for source citations, then answers via
   your own home Ollama model over the job queue — see "Using
   qwerty-ops day to day". Swapping the keyword search for real
   retrieval, and covering career/KinectSuite too, are follow-ups.
6. ~~**Approvals queue**~~ — built: `request_approval` /
   `decide_approval` / `list_approvals` / `get_approval`, gated by an
   allowlist of applyable actions (see "Using qwerty-ops day to day"
   above). The existing direct-write tools (`set_idea_status`,
   `promote_idea_to_project`, etc.) still apply immediately when called
   directly — routing the agent to prefer `request_approval` for
   consequential calls is a prompt/agent-config choice, not yet
   enforced server-side. Widening the allowlist to more actions (task
   status, finance categorization once that lands) is a follow-up.
7. ~~**A real auth story**~~ — built: `QWERTYOPS_API_KEY` and
   `ITFLOW_BRIDGE_API_KEY` (see `.env.example`), the same `X-API-Key`
   header pattern ITFlow's own API already uses. Set them and every route
   but `/health` requires the header; leave them unset and nothing's
   enforced (fine for local dev behind nothing but localhost, never fine
   on the cloud box). See `qwerty-ops/app/auth.py` and
   `itflow-bridge/auth.py`.
8. **Two bugs found and fixed along the way, worth knowing about if you
   deployed before this round**: both `pyproject.toml`/`requirements.txt`
   pinned `mcp>=1.0` with no upper bound, and `mcp` 2.x renamed
   `FastMCP` — a fresh install broke both MCP servers outright (now
   pinned `<2.0`). Separately, `app/api.py`'s dashboard route called
   Starlette's `TemplateResponse` with the pre-`request`-first-argument
   calling convention, which a newer Starlette silently misinterprets
   (the context dict ends up bound to the `name` parameter), surfacing as
   a baffling `TypeError: unhashable type: 'dict'` deep inside Jinja2 —
   previously (wrongly) written off as a sandbox-only quirk; it
   reproduces identically in a real deployment. Both are fixed now.
9. ~~**A real web frontend**~~ — built: every screen in the design canvas
   that this repo actually has data for now has a real, server-rendered
   page under `/ui/` (`app/templates/*.html`, matching the canvas's dark
   navy / teal look) — Ideas + idea detail, Projects + project detail,
   Pipeline (kanban by lead status), Finance, Approvals, Agent (chat),
   Capture (quick-add idea/lead), and Settings; `/` itself is the Today
   dashboard. Page actions (approve/reject, change a status, promote an
   idea, add a task, send a chat message) are small `fetch()` calls
   straight at the REST routes above — one source of truth for the
   logic, two ways to drive it (the agent, or you in a browser).
   Turning on `QWERTYOPS_API_KEY` locks these pages too (browsers can't
   attach a custom header to a page load), so visiting any page without
   a valid session now redirects to `/login`: submit the key once there
   and it's remembered via an `HttpOnly` cookie (`qwerty_ops_key`, 30
   days) that your own browser — and the UI's own same-origin `fetch()`
   calls — sends automatically from then on. The REST/MCP side is
   unaffected: the agent keeps sending `X-API-Key` as a header, same as
   before. A phone-width visit (`<=860px`) swaps the left nav rail for
   the five-tab bottom bar from `MobileToday.dc.html` (Today / Approve /
   Capture / Finance / Career) — same pages, a different way to reach
   them, not a separate pixel-matched mobile build.
10. ~~**Clients, for real**~~ — built, read-only: `app/itflow_client.py`
    calls ITFlow's own `clients/read` REST endpoint directly (the same
    two env vars itflow-bridge already uses, `ITFLOW_BASE_URL` /
    `ITFLOW_API_KEY` — now also passed to the `qwerty-ops` service in
    both compose files) and the **Clients** screen (`/ui/clients`) lists
    what comes back, cross-referencing this app's own leads by
    `itflow_client_id`. Leave those two blank, or have the request fail,
    and the screen falls back to an honest message plus "leads this
    pipeline has marked Won" instead of inventing data or crashing.
11. ~~**Career, for real**~~ — built, read-only: `job-pipeline-tool` is
    vendored into this image (`vendor/job-pipeline-tool`, core only — it
    has zero required dependencies; `pip install -e` in the Dockerfile).
    `app/jobpipe_client.py` opens the same `JOBPIPE_HOME` data directory
    jobpipe's own CLI/cron writes to (set via `JOBPIPE_HOME` in `.env`,
    bind-mounted to itself in both compose files so the path matches on
    both sides) and reads `JobPipe.status_report()` / `list_applications()`
    — never drives jobpipe itself, exactly the same read-only relationship
    the Clients screen has with ITFlow. The **Career** screen
    (`/ui/career`) shows real pipeline counts, the real role/company/fit/
    stage table (sorted by fit, matching `Career.dc.html`), and a real
    "Needs your decision" list; it points you at the real `jobpipe
    approve`/`jobpipe reject` CLI rather than adding its own write path.
    Leave `JOBPIPE_HOME` blank and it falls back to an honest stub.

12. ~~**Both repos, published**~~ — `job-pipeline-tool` and `KinectSuite`'s
    real source now both live under `vendor/` in this public repo (see
    `vendor/README.md`), at your explicit go-ahead — an earlier attempt to
    push `job-pipeline-tool`'s source here on its own was held back by an
    automatic safety check over publishing personal tool source to a
    public repo without having been asked to. `KinectSuite` is reference
    source only (a .NET/WPF project — nothing here installs it into the
    Python image); `job-pipeline-tool`'s core package is still the one
    actually `pip install -e`'d by the Dockerfile.

    Reading KinectSuite's source turned up more than I'd guessed at: it
    does run a small local HTTP API (`docs/INTEGRATIONS.md` →
    `GET http://localhost:8787/api/status`, unauthenticated, LAN-only by
    design) and an MCP server, but `/api/status` only reports
    `{sensorConnected, eventBusRunning}` — not the agent team's own live
    state (Kin/Hands/Eyes/Ledger/Builder/Pulse), which `Lab.dc.html`'s mock
    actually shows. See entry 13 below for how Lab ended up wired given
    that gap.

13. **Lab, for real (the thin version)** — `app/kinectsuite_client.py` reads
    the one thing KinectSuite's local API actually exposes:
    `GET {KINECTSUITE_API_URL}/api/status` → `{sensorConnected,
    eventBusRunning}`, read-only, same degrade-honestly pattern as Clients
    and Career. The **Lab** screen (`/ui/lab`) shows that as a live status
    card, plus the agent-team roster (Kin/Hands/Eyes/Ledger/Builder/Pulse)
    from `vendor/KinectSuite/docs/AGENT.md` — explicitly labeled as
    reference, not live, since the API has no per-agent endpoint. The
    design mock's three illustrative home-lab project cards aren't shown:
    qwerty-ops has no way to mark a `Projects` row as personal/home-lab
    rather than client work, so there's no real data behind them. Leave
    `KINECTSUITE_API_URL` blank (the right default for a cloud deployment
    with no tunnel into the home network) and it falls back to an honest
    stub.

14. **Notes and time entries, closing two gaps Capture already flagged** —
    `Capture.dc.html`'s mock always had four kinds (Idea/Lead/Time/Note);
    this app only ever backed two. Added real models for both of the
    other two, not fabricated stand-ins: `notes` (freestanding, no linked
    idea/project — the Capture screen's "Note" kind is now a real form,
    saving to a new `/ui/notes` list) and `time_entries` (a manual log
    against a task — `minutes` + optional `note`, no start/stop timer,
    rolled up per-task and per-project on the **Projects** detail page).
    "Time" stays disabled on Capture itself (there's still no task picker
    on that quick-add screen), but its explanation changed from "no model
    yet" to "it's real now, just not reachable from here — open a
    project's task list instead," which is what actually happens.

15. **Three more mock-vs-real gaps closed on an audit pass** —

    - **Idea one-pager export** — `IdeaDetail.dc.html` always had an
      "Export one-pager (PDF)" button with nothing behind it.
      `app/idea_pdf.py` (new `fpdf2` dependency) now renders a real
      one-page PDF from the idea's own fields and the same viability
      breakdown the live page shows — no invented figures (no
      "break-even" estimate, no "partner share": the mock had both, the
      live page already dropped them, so the PDF does too). Free text
      (title/notes/description) is sanitized for core Helvetica's
      latin-1-only character set rather than crashing the export on an
      emoji or a curly quote.
    - **Flag for approval before promoting** — `IdeaDetail.dc.html`'s
      checkbox next to "Promote to project" had no backing logic; it now
      routes through the existing Approvals queue (`promote_idea_to_project`
      was already a registered `apply_fn` for the Agent's own MCP tools,
      just never reachable from this button) instead of applying
      immediately, when checked.
    - **Editable transaction category** — `set_transaction_category`
      existed in `app/finance.py` with no UI ever calling it; the
      category chip on **Finance** is now a real dropdown, immediately
      persisted.

    6 new tests (75 total) and visual verification with Playwright for
    all three. One real bug found and fixed along the way: the PDF
    export's `Content-Disposition` filename crashed outright on a
    non-ASCII idea title (CJK text counts as "alphanumeric" to Python's
    `str.isalnum()`, so the old filter let it through into a header that
    only accepts latin-1) — narrowed to ASCII-only.

16. **Seeded ideas to start from** — `scripts/seed_ideas.py` gives the
    **Ideas** board two starting points instead of an empty table on a
    fresh deploy: Kasi and Niajiri, both real concepts Cornelius has
    already named/branded (not invented filler) — what's *not* real is
    the effort/cost/revenue and the 1-10 fit scores, which nobody has
    assessed yet, so every seed idea is left at the neutral default
    (fit scores `5`, cost/revenue/effort blank) and says so explicitly
    in its own `notes` field ("seed estimate — edit before trusting the
    verdict"), scoring a neutral 50 / "Explore further" rather than a
    fabricated "Pursue". Already-active business projects (SakaTaka,
    TarakiPro, the obituary platform, Nifunze, Digital Sacco) were
    deliberately left out of the seed set — they're shipped work, not
    ideas still being evaluated, and seeding them here would misstate
    their actual status. Safe to re-run: skips any title already in the
    table. Run it once after a fresh deploy:

    ```
    cd qwerty-ops && python3 scripts/seed_ideas.py
    ```

## Tests

```bash
cd qwerty-ops && pip install -e ".[dev]" 2>/dev/null; pip install pytest && pytest   # 75 tests
cd ../itflow-bridge && pip install -r requirements.txt pytest && pytest -q            # 3 tests, mocked HTTP
```

`qwerty-ops`'s tests run against a local SQLite file by default — no
setup needed. Set `DATABASE_URL` to point them at a real Postgres
instead (e.g. `postgresql+psycopg2://postgres:postgres@localhost:5432/qwerty_ops_test`)
to test against the same engine production uses; the three queue tests
need a local `redis-server` reachable at `REDIS_URL` (default
`redis://localhost:6379/0`) and skip themselves cleanly if one isn't
running.
