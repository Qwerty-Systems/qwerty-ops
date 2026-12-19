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
| `Clients.dc.html` | Clients (ITFlow mirror) | `/ui/clients` is an honest stub for now — real data lives behind `itflow-bridge`'s MCP tools, not a REST call this screen can make yet |
| `Finance.dc.html`, `MobileFinance.dc.html` | M-Pesa / sms_stat analytics | Real page at `/ui/finance` |
| `Career.dc.html`, `MobileCareer.dc.html` | Career / job applications | `/ui/career` is a stub — tracked in `job-pipeline-tool` (separate repo), not this one's database |
| `Lab.dc.html` | IoT / KinectSuite | `/ui/lab` is a stub — KinectSuite runs standalone, not wired into the job queue yet |
| `Approvals.dc.html`, `MobileApprovals.dc.html` | Pending agent writes | Real page at `/ui/approvals` |
| `Agent.dc.html` | Chat interface | Real page at `/ui/agent` |
| `Settings.dc.html` | Stack / integrations config | Real page at `/ui/settings` |
| `MobileToday.dc.html`, `MobileCapture.dc.html` | Mobile companion | Not built — the desktop pages above do reflow to phone width, just not pixel-matched to these mockups |
| `BrandKit.dc.html` | Colors, type, components | Reference only — its palette is what `app/templates/base.html` is built from |
