"""Status report, Markdown digest, and a self-contained HTML dashboard."""

from __future__ import annotations

import html
import json
from datetime import date

from .followups import due_follow_ups, is_ghosted
from .models import STATUSES, parse_date


def build_report(apps: list[dict], runs: list[dict], today: date) -> dict:
    counts = {s: 0 for s in STATUSES}
    for app in apps:
        counts[app.get("status") or "Saved"] = counts.get(app.get("status") or "Saved", 0) + 1
    needs_decision = [a for a in apps if a.get("approval") == "pending" and a.get("status") in ("Saved", "Ready")]
    approved_unsent = [a for a in apps if a.get("approval") == "approved" and a.get("status") in ("Saved", "Ready")]
    closing = []
    for app in apps:
        deadline = parse_date(app.get("deadline"))
        if deadline and app.get("status") in ("Saved", "Ready") and 0 <= (deadline - today).days <= 21:
            closing.append({**app, "daysLeft": (deadline - today).days})
    missing_listing = [a for a in apps if not a.get("listing") and a.get("status") in ("Saved", "Ready")]
    latest_run = max(runs, key=lambda r: r.get("date", ""), default=None)

    def brief(a: dict) -> dict:
        keep = ("id", "role", "company", "status", "approval", "fitScore", "deadline", "followUp", "link", "daysLeft", "daysOverdue")
        return {k: a[k] for k in keep if k in a and a[k] not in (None, "")}

    return {
        "date": today.isoformat(),
        "total": len(apps),
        "pipeline": {k: v for k, v in counts.items() if v},
        "needs_decision": [brief(a) for a in sorted(needs_decision, key=lambda a: -(a.get("fitScore") or 0))],
        "approved_not_submitted": [brief(a) for a in approved_unsent],
        "closing_soon": [brief(a) for a in sorted(closing, key=lambda a: a["daysLeft"])],
        "follow_up_now": [brief(a) for a in due_follow_ups(apps, today)],
        "ghosting_candidates": [brief(a) for a in apps if is_ghosted(a, today)],
        "missing_listing_text": [brief(a) for a in missing_listing],
        "latest_run": latest_run,
    }


def digest_markdown(report: dict) -> str:
    lines = [f"# Job pipeline digest, {report['date']}", ""]
    lines.append("**Pipeline:** " + ", ".join(f"{k} {v}" for k, v in report["pipeline"].items()) + f" (total {report['total']})")
    sections = [
        ("Needs your decision", "needs_decision"),
        ("Approved, waiting for you to submit", "approved_not_submitted"),
        ("Closing soon", "closing_soon"),
        ("Follow up now", "follow_up_now"),
        ("Will be marked Ghosted (21 days silent)", "ghosting_candidates"),
        ("Need the listing text pasted", "missing_listing_text"),
    ]
    for title, key in sections:
        items = report.get(key) or []
        if not items:
            continue
        lines += ["", f"## {title} ({len(items)})"]
        for a in items[:15]:
            extra = []
            if a.get("fitScore") is not None:
                extra.append(f"fit {a['fitScore']}")
            if "daysLeft" in a:
                extra.append(f"{a['daysLeft']} days left")
            if "daysOverdue" in a:
                extra.append(f"{a['daysOverdue']} days overdue")
            suffix = f" ({', '.join(extra)})" if extra else ""
            lines.append(f"- {a.get('role')} at {a.get('company')}{suffix} [`{a['id']}`]")
        if len(items) > 15:
            lines.append(f"- and {len(items) - 15} more")
    run = report.get("latest_run")
    if run:
        lines += ["", "## Latest automated search", f"{run.get('date')}: {run.get('summary', '')}"]
    return "\n".join(lines) + "\n"


def dashboard_html(apps: list[dict], answers: list[dict], report: dict) -> str:
    """One self-contained page: pipeline strip, decision list, deadlines, follow-ups, searchable table, answer bank."""
    data = json.dumps({"apps": apps, "answers": answers, "report": report}, ensure_ascii=False).replace("</", "<\\/")
    title = f"Job pipeline, {html.escape(report['date'])}"
    return """<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Job pipeline</title>
<style>
:root{--bg:#f7f7f5;--card:#fff;--ink:#1d1d1b;--muted:#6b6b66;--line:#e3e2dc;--accent:#1f5f8b;--ok:#2e7d32;--warn:#b26a00;--bad:#b3261e}
@media (prefers-color-scheme:dark){:root{--bg:#161615;--card:#20201e;--ink:#ecebe6;--muted:#a3a29b;--line:#34332f;--accent:#7cb6e0;--ok:#81c784;--warn:#ffb74d;--bad:#ef9a9a}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:15px/1.5 system-ui,-apple-system,Segoe UI,sans-serif}
main{max-width:1100px;margin:0 auto;padding:20px 16px 60px}h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 10px}
.muted{color:var(--muted)}.strip{display:flex;flex-wrap:wrap;gap:8px;margin-top:14px}
.pill{background:var(--card);border:1px solid var(--line);border-radius:999px;padding:4px 12px;font-size:13px}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:12px}
.card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:12px 14px}
.card b{display:block}.tag{font-size:12px;color:var(--muted)}
table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--line);border-radius:10px;overflow:hidden}
th,td{text-align:left;padding:8px 10px;border-bottom:1px solid var(--line);font-size:14px;vertical-align:top}th{font-size:12px;color:var(--muted);text-transform:uppercase;letter-spacing:.04em}
tr.row{cursor:pointer}tr.row:hover{background:color-mix(in srgb,var(--accent) 8%,transparent)}
input{width:100%;padding:8px 10px;border:1px solid var(--line);border-radius:8px;background:var(--card);color:var(--ink);font:inherit;margin-bottom:10px}
.detail{display:none}.detail td{background:var(--bg)}.detail pre{white-space:pre-wrap;font:13px/1.45 ui-monospace,monospace;margin:6px 0}
.score{font-variant-numeric:tabular-nums;font-weight:600}.yes{color:var(--ok)}.partial{color:var(--warn)}.no{color:var(--bad)}
button{font:inherit;font-size:12px;border:1px solid var(--line);background:var(--card);color:var(--ink);border-radius:6px;padding:2px 8px;cursor:pointer}
a{color:var(--accent)}.wrap{overflow-x:auto}
</style></head><body><main>
<h1>""" + title + """</h1><div class="muted">Read-only snapshot generated by jobpipe. Approve, skip and submit with the CLI or an AI agent.</div>
<div class="strip" id="strip"></div>
<h2>Needs your decision</h2><div class="grid" id="decide"></div>
<h2>Approved, waiting for you to submit</h2><div class="grid" id="approved"></div>
<h2>Closing soon</h2><div class="grid" id="closing"></div>
<h2>Follow up now</h2><div class="grid" id="follow"></div>
<h2>All jobs</h2><input id="q" placeholder="Search role, company, status, notes"><div class="wrap"><table><thead><tr><th>Role</th><th>Company</th><th>Status</th><th>Fit</th><th>Deadline</th></tr></thead><tbody id="rows"></tbody></table></div>
<h2>Answer bank</h2><div class="grid" id="answers"></div>
</main>
<script id="data" type="application/json">""" + data + """</script>
<script>
const D=JSON.parse(document.getElementById('data').textContent);
const esc=s=>String(s??'').replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
const card=a=>`<div class="card"><b>${esc(a.role)}</b>${esc(a.company)}<div class="tag">${[a.fitScore!=null?'fit '+a.fitScore:'',a.daysLeft!=null?a.daysLeft+' days left':'',a.daysOverdue!=null?a.daysOverdue+' days overdue':'',a.id].filter(Boolean).map(esc).join(' · ')}</div></div>`;
const fill=(id,list)=>{document.getElementById(id).innerHTML=list.length?list.map(card).join(''):'<div class="muted">Nothing here.</div>'};
document.getElementById('strip').innerHTML=Object.entries(D.report.pipeline).map(([k,v])=>`<span class="pill">${esc(k)} ${v}</span>`).join('');
fill('decide',D.report.needs_decision);fill('approved',D.report.approved_not_submitted);fill('closing',D.report.closing_soon);fill('follow',D.report.follow_up_now);
function detail(a){const req=(a.requirements||[]).map(r=>`<div class="${esc(r.met)}">${esc(r.met)}: ${esc(r.text)}</div>`).join('');
const fa=(a.formAnswers||[]).map(x=>`<p><b>${esc(x.q)}</b><br>${esc(x.a)}</p>`).join('');
const docs=(a.docs||[]).map(d=>`<div><a href="${esc(d.url)}">${esc(d.label)}</a></div>`).join('');
return `${a.link?`<p><a href="${esc(a.link)}" target="_blank" rel="noopener">Open listing</a></p>`:''}${a.fitNotes?`<p>${esc(a.fitNotes)}</p>`:''}${a.gaps?`<p><b>Gaps:</b> ${esc(a.gaps)}</p>`:''}${req}
${(a.questions||[]).length?`<p><b>Only you can answer:</b></p><ul>${a.questions.map(q=>`<li>${esc(q)}</li>`).join('')}</ul>`:''}${docs}${fa}
${a.coverText?`<details><summary>Cover letter</summary><pre>${esc(a.coverText)}</pre></details>`:''}${a.notes?`<p class="muted">${esc(a.notes)}</p>`:''}`}
function render(){const q=document.getElementById('q').value.toLowerCase();
document.getElementById('rows').innerHTML=D.apps.filter(a=>JSON.stringify([a.role,a.company,a.status,a.notes,a.location]).toLowerCase().includes(q))
.sort((x,y)=>(y.fitScore||0)-(x.fitScore||0)).map(a=>`<tr class="row" data-id="${esc(a.id)}"><td>${esc(a.role)}</td><td>${esc(a.company)}</td><td>${esc(a.status)}${a.approval?' · '+esc(a.approval):''}</td><td class="score">${a.fitScore??''}</td><td>${esc(a.deadline)}</td></tr><tr class="detail" id="d-${esc(a.id)}"><td colspan="5">${detail(a)}</td></tr>`).join('');}
document.getElementById('rows').addEventListener('click',e=>{const r=e.target.closest('tr.row');if(!r)return;const d=document.getElementById('d-'+r.dataset.id);d.style.display=d.style.display==='table-row'?'none':'table-row'});
document.getElementById('q').addEventListener('input',render);render();
document.getElementById('answers').innerHTML=D.answers.sort((a,b)=>(a.order||0)-(b.order||0)).map((a,i)=>`<div class="card"><b>${esc(a.question)}</b><div id="ans${i}">${esc(a.answer)}</div><button data-i="${i}">Copy</button></div>`).join('');
document.getElementById('answers').addEventListener('click',e=>{const i=e.target.dataset.i;if(i==null)return;navigator.clipboard?.writeText(document.getElementById('ans'+i).textContent);e.target.textContent='Copied'});
</script></body></html>
"""
