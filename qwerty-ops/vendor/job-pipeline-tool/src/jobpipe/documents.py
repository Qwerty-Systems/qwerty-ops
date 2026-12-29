"""Writer: tailored CV and cover letter from the profile, plus Markdown -> DOCX/PDF rendering.

Every sentence comes from the profile or the listing's own words. Nothing is
invented: a gap is framed honestly with the closest real experience, and facts
only the candidate knows are returned as `needs_candidate` instead of placeholders.
"""

from __future__ import annotations

import re
from pathlib import Path

from .profile import format_period, years_of_experience
from .skills import NEAREST, find_skills

VERB_START = re.compile(
    r"^(own|owned|run|ran|built|build|led|lead|designed|design|worked|helped|integrated|rebuilt|set up|"
    r"semi-automated|co-founded|taught|shipped|architected|delivered|created|migrated|implemented|"
    r"developed|managed|maintained|launched)\b",
    re.I,
)


def _relevance(text: str, keywords: set[str]) -> int:
    found = set(find_skills(text))
    words = set(re.findall(r"[a-z][a-z+#.-]{2,}", text.lower()))
    return 3 * len(found & keywords) + len(words & {k.lower() for k in keywords})


def _keywords(app: dict) -> set[str]:
    text = " ".join(str(app.get(k) or "") for k in ("role", "listing", "fitNotes"))
    text += " " + " ".join(r.get("text", "") for r in app.get("requirements") or [])
    return set(find_skills(text))


def build_cv(profile: dict, app: dict) -> str:
    """One-page-of-substance CV in Markdown, ordered by what the listing stresses."""
    keys = _keywords(app)
    links = profile.get("links") or {}
    contact = " | ".join(x for x in [profile.get("location"), profile.get("email"), profile.get("phone")] if x)
    link_line = " | ".join(v.replace("https://", "").replace("www.", "") for v in links.values())
    out = [f"# {profile['name']}", f"**{profile.get('headline', '')}**", "", contact, link_line, ""]

    out += ["## Summary", profile.get("summary", "").strip()]
    matched = [s for group in (profile.get("skills") or {}).values() for s in group if s in keys]
    matched = list(dict.fromkeys(matched))
    if matched:
        out.append(f"Most relevant to this role: {', '.join(matched[:8])}.")
    out.append("")

    out.append("## Skills")
    for group, items in (profile.get("skills") or {}).items():
        ordered = sorted(items, key=lambda s: (s not in keys, items.index(s)))
        out.append(f"- **{group}:** {', '.join(ordered)}")
    out.append("")

    out.append("## Experience")
    for job in profile.get("experience") or []:
        period = format_period(job.get("start", ""), job.get("end", ""))
        out.append(f"### {job['title']}, {job['company']}")
        out.append(f"*{job.get('location', '')} | {period}*")
        bullets = job.get("bullets") or []
        ranked = sorted(bullets, key=lambda b: -_relevance(b, keys))
        limit = 2 if "intern" in job["title"].lower() else 5
        for bullet in ranked[:limit]:
            out.append(f"- {bullet}")
        out.append("")

    projects = sorted(profile.get("projects") or [], key=lambda p: -_relevance(p.get("summary", "") + " " + " ".join(p.get("skills", [])), keys))
    if projects:
        out.append("## Projects")
        for project in projects[:3]:
            url = f" ({project['url'].replace('https://', '')})" if project.get("url") else ""
            out.append(f"- **{project['name']}**{url}: {project.get('summary', '')}")
        out.append("")

    out.append("## Education")
    for edu in profile.get("education") or []:
        period = format_period(edu.get("start", ""), edu.get("end", "")) if edu.get("start") else ""
        out.append(f"- {edu['title']}, {edu['institution']}" + (f" ({period})" if period else ""))
    for cert in profile.get("certifications") or []:
        out.append(f"- Certificate: {cert['title']}, {cert['institution']}")
    out.append("")
    if profile.get("languages"):
        out += ["## Languages", ", ".join(profile["languages"]), ""]
    return "\n".join(out).strip() + "\n"


def _as_sentence(company: str, title: str, bullet: str) -> str:
    bullet = bullet.rstrip(".")
    if bullet.lower().startswith("responsible for"):
        return f"At {company}, as {title}, I was {bullet[0].lower()}{bullet[1:]}."
    if VERB_START.match(bullet):
        return f"At {company}, as {title}, I {bullet[0].lower()}{bullet[1:]}."
    return f"At {company}, as {title}: {bullet}."


def build_cover_letter(profile: dict, app: dict) -> dict:
    """Short, specific cover letter. Returns {text, needs_candidate}."""
    keys = _keywords(app)
    role, company = app.get("role", "the role"), app.get("company", "your team")
    years = years_of_experience(profile)
    matched = [s for group in (profile.get("skills") or {}).values() for s in group if s in keys]
    matched = list(dict.fromkeys(matched))[:5]
    needs: list[str] = []

    paras = []
    opener = (f"I am applying for the {role} role at {company}. I am a {profile.get('headline', 'software engineer')} "
              f"based in {profile.get('location', '')}, with about {years} years of professional experience")
    if matched:
        opener += f", and the {', '.join(matched[:-1]) + ' and ' + matched[-1] if len(matched) > 1 else matched[0]} work in your listing is work I do every day."
    else:
        opener += "."
    paras.append(opener)

    # two concrete examples from different employers, most relevant first
    candidates = []
    for job in profile.get("experience") or []:
        if "intern" in job["title"].lower():
            continue
        for bullet in job.get("bullets") or []:
            candidates.append((_relevance(bullet, keys), job, bullet))
    candidates.sort(key=lambda c: -c[0])
    used, examples = set(), []
    for _, job, bullet in candidates:
        if job["company"] in used:
            continue
        used.add(job["company"])
        examples.append(_as_sentence(job["company"], job["title"], bullet))
        if len(examples) == 2:
            break
    if examples:
        paras.append(" ".join(examples))

    gaps = []
    for skill in find_skills(app.get("gaps") or "") or []:
        nearest = NEAREST.get(skill)
        if skill == "LLM":
            needs.append("Any LLM or generative AI work you can point to (the listing mentions it)")
            continue
        if nearest:
            gaps.append(f"I have not used {skill} in production; my closest experience is {nearest}, and I expect to pick it up quickly.")
    if gaps:
        paras.append(" ".join(gaps[:2]))

    links = profile.get("links") or {}
    closing = f"I work from {profile.get('location', '')} ({profile.get('timezone', '')})."
    if profile.get("work_preferences"):
        closing += f" {profile['work_preferences']}"
    if links:
        closing += f" You can see my work at {links.get('portfolio', '')} and {links.get('github', '')}".rstrip(" and") + "."
    closing += " I would welcome a conversation about the role."
    paras.append(closing)

    if not app.get("listing"):
        needs.append("Paste the listing so the letter can name the company's mission and stack")
    else:
        needs.append("Optional: one sentence on why this company's mission matters to you (only you can say this)")

    text = "Dear Hiring Team,\n\n" + "\n\n".join(paras) + f"\n\nKind regards,\n{profile['name']}\n{profile.get('email', '')} | {profile.get('phone', '')}\n"
    return {"text": text, "needs_candidate": needs}


# ---------- rendering ----------

def _inline_runs(text: str):
    """Split **bold** and *italic* markers into (text, bold, italic) runs."""
    parts = re.split(r"(\*\*[^*]+\*\*|\*[^*]+\*)", text)
    for part in parts:
        if part.startswith("**") and part.endswith("**"):
            yield part[2:-2], True, False
        elif part.startswith("*") and part.endswith("*") and len(part) > 1:
            yield part[1:-1], False, True
        elif part:
            yield part, False, False


def render_docx(markdown: str, path: str | Path) -> Path:
    try:
        from docx import Document
        from docx.shared import Pt
    except ImportError as exc:  # pragma: no cover - optional dependency
        raise RuntimeError("DOCX output needs python-docx: pip install 'jobpipe[docs]'") from exc
    doc = Document()
    style = doc.styles["Normal"]
    style.font.name = "Calibri"
    style.font.size = Pt(10.5)
    for line in markdown.splitlines():
        if line.startswith("# "):
            doc.add_heading(line[2:], level=0)
        elif line.startswith("## "):
            doc.add_heading(line[3:], level=1)
        elif line.startswith("### "):
            doc.add_heading(line[4:], level=2)
        elif line.startswith("- "):
            para = doc.add_paragraph(style="List Bullet")
            for text, bold, italic in _inline_runs(line[2:]):
                run = para.add_run(text)
                run.bold, run.italic = bold, italic
        elif line.strip():
            para = doc.add_paragraph()
            for text, bold, italic in _inline_runs(line):
                run = para.add_run(text)
                run.bold, run.italic = bold, italic
    path = Path(path)
    doc.save(path)
    return path


def render_pdf(markdown: str, path: str | Path) -> Path:
    try:
        from reportlab.lib.pagesizes import A4
        from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
        from reportlab.lib.units import mm
        from reportlab.platypus import ListFlowable, ListItem, Paragraph, SimpleDocTemplate, Spacer
    except ImportError as exc:  # pragma: no cover - optional dependency
        raise RuntimeError("PDF output needs reportlab: pip install 'jobpipe[docs]'") from exc
    styles = getSampleStyleSheet()
    body = ParagraphStyle("body", parent=styles["BodyText"], fontSize=9.5, leading=12.5, spaceAfter=3)
    h1 = ParagraphStyle("h1", parent=styles["Title"], fontSize=18, leading=22, spaceAfter=2, alignment=0)
    h2 = ParagraphStyle("h2", parent=styles["Heading2"], fontSize=11.5, leading=14, spaceBefore=8, spaceAfter=3,
                        textColor="#1f3a5f")
    h3 = ParagraphStyle("h3", parent=styles["Heading3"], fontSize=10, leading=12.5, spaceBefore=4, spaceAfter=1)

    def fmt(text: str) -> str:
        text = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
        text = re.sub(r"\*\*([^*]+)\*\*", r"<b>\1</b>", text)
        return re.sub(r"\*([^*]+)\*", r"<i>\1</i>", text)

    flow, bullets = [], []

    def flush():
        if bullets:
            flow.append(ListFlowable([ListItem(Paragraph(fmt(b), body), leftIndent=10) for b in bullets],
                                     bulletType="bullet", start="•", leftIndent=10, bulletFontSize=7))
            bullets.clear()

    for line in markdown.splitlines():
        if line.startswith("- "):
            bullets.append(line[2:])
            continue
        flush()
        if line.startswith("# "):
            flow.append(Paragraph(fmt(line[2:]), h1))
        elif line.startswith("## "):
            flow.append(Paragraph(fmt(line[3:]), h2))
        elif line.startswith("### "):
            flow.append(Paragraph(fmt(line[4:]), h3))
        elif line.strip():
            flow.append(Paragraph(fmt(line), body))
        else:
            flow.append(Spacer(1, 3))
    flush()
    path = Path(path)
    SimpleDocTemplate(str(path), pagesize=A4, leftMargin=16 * mm, rightMargin=16 * mm,
                      topMargin=14 * mm, bottomMargin=14 * mm, title=path.stem).build(flow)
    return path


def render(markdown: str, stem: str | Path, formats: list[str]) -> dict[str, str]:
    """Write markdown to stem.md and any of docx/pdf. Returns {format: path}; failures are reported, not raised."""
    stem = Path(stem)
    stem.parent.mkdir(parents=True, exist_ok=True)
    out = {}
    for fmt in formats:
        try:
            if fmt == "md":
                p = stem.with_suffix(".md")
                p.write_text(markdown, encoding="utf-8")
            elif fmt == "docx":
                p = render_docx(markdown, stem.with_suffix(".docx"))
            elif fmt == "pdf":
                p = render_pdf(markdown, stem.with_suffix(".pdf"))
            else:
                continue
            out[fmt] = str(p)
        except RuntimeError as exc:
            out[fmt] = f"error: {exc}"
    return out
