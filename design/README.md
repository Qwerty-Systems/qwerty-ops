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
| `Main.dc.html` | Today — dashboard | No real frontend yet; `qwerty-ops`'s own `/` route has a simpler placeholder dashboard |
| `Ideas.dc.html`, `IdeaDetail.dc.html` | Ideas list + viability detail | Backed by `qwerty-ops` (`/ideas`, scoring) |
| `Projects.dc.html` | Projects | Backed by `qwerty-ops` (`/projects`) |
| `Pipeline.dc.html` | Lead pipeline (kanban) | Backed by `qwerty-ops` (`/leads`) |
| `Clients.dc.html` | Clients (ITFlow mirror) | Backed by `itflow-bridge` |
| `Finance.dc.html`, `MobileFinance.dc.html` | M-Pesa / sms_stat analytics | Not built — see main README's "Suggested next rounds" |
| `Career.dc.html`, `MobileCareer.dc.html` | Career / job applications | Backed by `job-pipeline-tool` (separate repo) |
| `Lab.dc.html` | IoT / KinectSuite | Not wired in — KinectSuite runs standalone |
| `Approvals.dc.html`, `MobileApprovals.dc.html` | Pending agent writes | Not built — MCP tools currently write directly |
| `Agent.dc.html` | Chat interface | Not built |
| `Settings.dc.html` | Stack / integrations config | Not built |
| `MobileToday.dc.html`, `MobileCapture.dc.html` | Mobile companion | Not built |
| `BrandKit.dc.html` | Colors, type, components | Reference only |
