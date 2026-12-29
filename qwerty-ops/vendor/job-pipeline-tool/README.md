# jobpipe

A job application pipeline you can run yourself or hand to any AI. It finds roles, scores them against your real profile, writes tailored CVs and cover letters (Markdown, Word and PDF), answers application forms from an answer bank, waits for your approval, and tracks follow-ups. Nothing is ever submitted or sent without your explicit yes for that role.

It is the Python version of the Job Application Hub on claude.ai and uses the same data model, so records move between the two.

## Install

Python 3.10 or newer.

```bash
cd job-pipeline-tool
pip install -e ".[all]"        # core + MCP server + DOCX/PDF + browser assist
# or pick: pip install -e ".[mcp,docs]"
playwright install chromium    # only if you want browser assist
```

The core has no dependencies. MCP needs `mcp`, DOCX needs `python-docx`, PDF needs `reportlab`, and browser assist needs `playwright`.

## Set up your data

Your data lives outside the code, in `~/.jobpipe` (or wherever `JOBPIPE_HOME` points): `profile.json`, a SQLite database, generated documents and exports.

```bash
jobpipe init --profile seed/profile.json --hub seed/hub-data
```

`seed/` holds your profile and a snapshot of the hub taken on 27 Oct 2026 (30 roles, 10 answers). It is personal data, so `.gitignore` keeps it out of git.

`profile.json` is the single source of truth. Every CV line and form answer must trace back to it. Edit it when your experience changes, and record facts only you know as they come up:

```bash
jobpipe fact                       # what is still unknown
jobpipe fact notice_period "One month"
jobpipe fact salary_expectation "KES ... per month, negotiable"
```

## The hub in your browser

```bash
jobpipe ui
```

This opens the same Job Application Hub you use on claude.ai, running on your own machine at http://127.0.0.1:8766: pipeline counts, Needs your decision with Approve and Skip, Closing soon, Follow up now, the latest automated search, the Monday routine, the searchable job table with status dropdowns, each job's sheet (overview, requirements and fit, CV and letter, form answers, follow-ups, edit) and the answer bank with copy buttons. jobpipe adds four buttons: **Paste listing** (save and score a role from pasted text), **Run daily search**, **Monday routine** (marks 21-day-silent roles Ghosted), and **Draft CV & letter** / **Score fit from listing** inside each job. Generated Word and PDF files open straight from the job's CV tab.

It only listens on your own computer, and each page load gets a secret token, so other websites can't reach your data. Leave the terminal open while you use it; Ctrl+C stops it.

## Everyday use

```bash
jobpipe status                     # digest: decisions, approved-but-unsent, deadlines, follow-ups
jobpipe list --status Ready
jobpipe show toggl-senior-full-stack

jobpipe daily                      # search boards, score, draft CV+letter for the best 5, save as pending
jobpipe search "flutter" --sources remotive,himalayas
jobpipe url https://example.com/jobs/123
pbpaste | jobpipe paste --link https://www.linkedin.com/jobs/view/123/   # blocked sites: paste the text
jobpipe listing linkedin-4433660439 listing.txt                          # fill in a saved link later

jobpipe draft <id>                 # tailored CV + cover letter, fact-checked, in md/docx/pdf
jobpipe answer form.txt --id <id>  # draft form answers; salary/notice/visa come back as questions
jobpipe review my_letter.md --kind cover --id <id>

jobpipe approve <id>               # your yes for one role (changes approval only)
jobpipe package <id>               # files, letter, answers for an approved role
jobpipe assist <id>                # opens the form in your browser, pre-fills it, never clicks submit
jobpipe applied <id> --confirmed-by confirmation-page
jobpipe set-status <id> Interview --note "Call with Jess on 4 Nov"

jobpipe followups                  # due check-ins with drafted messages (not sent)
jobpipe weekly                     # Monday: mark 21-day-silent roles Ghosted, list follow-ups
jobpipe export dashboard           # one-page HTML dashboard
jobpipe export csv | ics | hub | bundle
```

Add `--json` to any command for machine-readable output.

## Use it from an AI

**Claude Desktop, Claude Code, Cursor or any MCP client.** Add the server (example in `examples/claude_desktop_config.json`):

```json
{ "mcpServers": { "jobpipe": { "command": "jobpipe-mcp", "env": { "JOBPIPE_HOME": "C:\\Users\\YOU\\.jobpipe" } } } }
```

For Claude Code: `claude mcp add jobpipe -- jobpipe-mcp`. For HTTP clients: `jobpipe-mcp --http` serves on `http://127.0.0.1:8765/mcp`.

**Any model with function calling.** `jobpipe tools --style openai` (or `anthropic`) prints the tool schemas; run calls with `jobpipe.tools.call_tool(name, args)`. `examples/claude_agent.py` is a complete loop against the Claude API.

**Shell-only agents.** `jobpipe tool <name> '<json args>'` calls any tool.

`AGENTS.md` tells an AI the rules and the usual flows. Point your agent at it.

## Tools (33)

| Area | Tools |
| --- | --- |
| Profile | get_profile, set_fact |
| Tracker | list_applications, get_application, add_application, add_from_text, add_from_url, add_listing_text, update_application, set_status, history |
| Analyst | analyse_application, score_listing |
| Writer and reviewer | draft_documents, save_document_text, review_text, draft_form_answers, record_form_answer |
| Answer bank | list_answers, upsert_answer |
| Approval gate | approve, reject, prepare_submission, mark_applied |
| Chaser | follow_ups, log_follow_up, weekly_routine |
| Scout | search_jobs, daily_run |
| Reports | status_report, digest, export, import_hub |

## How the rules are enforced

- `approve` changes only `approval` and `decidedAt`. `update_application` refuses to touch `approval`, `decidedAt`, `dateApplied` or set status Applied.
- `prepare_submission` and browser assist refuse any role that is not approved. Browser assist never clicks submit and needs a visible desktop, so it cannot run unattended on a server.
- The reviewer flags skills, numbers, employers and years of experience the profile does not support, plus placeholders like `[Company]` or `TBD`. Documents and answers that fail are not saved.
- Form questions about salary, notice period, visas, relocation, availability, references, AI tools, incidents and demographics are never answered from guesses; they come back as questions until you record the fact.
- `fetch_listing` will not read LinkedIn, Indeed, Glassdoor, ReliefWeb, UNjobs, UNjobnet or Idealist, and it checks robots.txt everywhere else.
- Every change is written to an audit log (`jobpipe history <id>`), and records carry a version so two agents cannot silently overwrite each other.

## Job boards

Built-in adapters use public APIs or RSS feeds: Remotive, Remote OK, We Work Remotely, Himalayas and Jobicy. If a board is unreachable (some networks block job sites, including the claude.ai cloud workspace), the run reports it and continues. An AI that can browse can collect roles itself and pass them to `daily_run(jobs=[...])`.

## Scheduling

- Windows: `examples/schedule_windows.ps1` registers a 07:45 daily run and a Monday 08:00 routine in Task Scheduler.
- macOS / Linux: `examples/crontab.txt`.

Scheduled runs only search, score and draft. You still approve each role.

## Sync with the claude.ai hub

`jobpipe export hub --path out/` writes one JSON file per record in the hub's layout (`applications/<id>.json`, `answers/<id>.json`). `jobpipe import out/` reads that layout back, keeping whichever copy has the later `updatedAt`. Claude can move these files to and from the hub database.

## Tests

```bash
pip install -e ".[dev,docs,mcp]"
pytest
```

The suite covers the build brief's six acceptance tests (only new roles added and none submitted; salary and notice become questions; the reviewer rejects unsupported lines; approve changes only approval; Ghosted after 21 days; no sample records) plus the approval gate, the local hub server, duplicates, version conflicts, hub round trip, document rendering, board parsers, tool schemas and the MCP server.

## Layout

```
src/jobpipe/
  api.py          JobPipe: the single object every interface drives
  tools.py        tool registry, JSON schemas, dispatcher
  mcp_server.py   MCP server (mcp 1.x and 2.x)
  cli.py          command line
  store.py        SQLite store, versions, audit log
  analysis.py     requirement extraction and fit scoring
  review.py       fact checker
  documents.py    CV and cover letter, DOCX/PDF rendering
  forms.py        form answers and the "needs candidate" rules
  followups.py    follow-up dates, ghosting, check-in drafts
  sources/        job board adapters, robots.txt and block-list
  hubio.py        hub import/export, CSV, calendar
  report.py       digest and HTML dashboard
  ui.py           local web server for the hub page (templates/hub.html)
  submit.py       browser assist (local only, never submits)
```
