# Platform designs — source

Source files for every screen mocked up in [Qwerty Ops: Full Platform
Designs](https://claude.ai/artifact/QLJUJEo11y6kT5RReYTxu8), kept here for
version control and offline reference.

`canvas.json` is the layout index (screen positions, titles, ordering).
`screens/*.dc.html` are the individual screens, one file per artboard.

**These are not standalone web pages.** Each `.dc.html` file is a Design
Component authored for Claude's Design canvas — it loads `./support.js`
from that canvas's runtime and won't render correctly opened directly in
a browser or served as-is. Treat them as markup/style reference when
building the real screens (they're plain HTML + inline CSS, easy to read
and port into React/whatever the actual frontend ends up being), and use
the [live canvas](https://claude.ai/artifact/QLJUJEo11y6kT5RReYTxu8) link
to actually view or edit them.

## Screens

| File | Screen | Status vs. this repo |
|---|---|---|
| `Main.dc.html` | Today — dashboard | Real page at `/` (`app/templates/dashboard.html`) |
| `Ideas.dc.html`, `IdeaDetail.dc.html` | Ideas list + viability detail | Real pages at `/ui/ideas`, `/ui/ideas/{id}` |
| `Projects.dc.html` | Projects | Real pages at `/ui/projects`, `/ui/projects/{id}` |
| `Pipeline.dc.html` | Lead pipeline (kanban) | Real page at `/ui/pipeline`, grouped by lead status |
| `Clients.dc.html` | Clients (ITFlow mirror) | Real page at `/ui/clients` (`app/itflow_client.py`, read-only `clients/read` call) when `ITFLOW_BASE_URL`/`ITFLOW_API_KEY` are set; an honest stub otherwise |
| `Finance.dc.html`, `MobileFinance.dc.html` | M-Pesa / sms_stat analytics | Real page at `/ui/finance` |
| `Career.dc.html`, `MobileCareer.dc.html` | Career / job applications | Real page at `/ui/career` (`app/jobpipe_client.py`, reads `job-pipeline-tool`'s own `JOBPIPE_HOME` data directory read-only, vendored into this image) when `JOBPIPE_HOME` is set; an honest stub otherwise |
| `Lab.dc.html` | IoT / KinectSuite | Real page at `/ui/lab` (`app/kinectsuite_client.py`, reads KinectSuite's local `/api/status` read-only) when `KINECTSUITE_API_URL` is set, with an honest stub otherwise. Thinner than the mock: only sensor/event-bus status is live, the agent roster is shown as reference (not live) since the real API has no per-agent endpoint, and the three illustrative project cards are left out since there's no real data behind them; see the main README's "Lab, for real" entry |
| `Approvals.dc.html`, `MobileApprovals.dc.html` | Pending agent writes | Real page at `/ui/approvals` |
| `Agent.dc.html` | Chat interface | Real page at `/ui/agent` |
| `Settings.dc.html` | Stack / integrations config | Real page at `/ui/settings` |
| `MobileToday.dc.html`, `MobileApprovals.dc.html`, `MobileFinance.dc.html`, `MobileCareer.dc.html` | Mobile tab bar | Built as a responsive breakpoint, not separate pages: under 860px, every `/ui/` page swaps its nav rail for this five-tab bottom bar (`app/templates/base.html`), not a pixel-matched rebuild of each mobile artboard |
| `MobileCapture.dc.html` | Quick capture | Real page at `/ui/capture` — Idea and Lead kinds save to the real Ideas/Pipeline tables; Time and Note stay disabled (no time-log or freestanding-note model exists yet) |
| `BrandKit.dc.html` | Colors, type, components | Reference only — its palette is what `app/templates/base.html` is built from |
