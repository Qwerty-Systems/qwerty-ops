"""The idea one-pager PDF that IdeaDetail.dc.html's "Export one-pager
(PDF)" button always showed, but nothing behind it generated until now.

Built entirely from an idea's own real columns and the same viability
breakdown app/api.py's _idea_breakdown() computes for the live page --
no invented figures (no "break-even" estimate, no "partner share": the
mock had both, but idea_detail.html already dropped them for the same
reason this PDF does, see app/templates/idea_detail.html).
"""

from __future__ import annotations

from fpdf import FPDF

TEAL = (100, 255, 218)
MUTED = (136, 146, 176)
INK = (10, 25, 47)


def _kes(amount) -> str:
    if amount is None:
        return "-"
    return f"KES {amount:,.0f}"


def _safe(text: str) -> str:
    """Free-text fields (title/description/notes/target_client_type) are
    whatever the person typed -- core Helvetica only supports latin-1, so
    anything outside it (curly quotes, emoji, non-Latin scripts) would
    otherwise crash PDF generation outright. Degrade the odd unsupported
    character rather than fail the whole export."""
    return text.encode("latin-1", errors="replace").decode("latin-1")


def build_one_pager(idea: dict, breakdown: list[tuple[str, float]]) -> bytes:
    pdf = FPDF(unit="mm", format="A4")
    pdf.set_margin(18)
    # It's a one-pager by design (IdeaDetail.dc.html's "Export one-pager"
    # label) -- without this, printing the footer near the bottom edge
    # via set_y(-20) below trips FPDF's auto page-break and spills it onto
    # a near-empty second page.
    pdf.set_auto_page_break(False)
    pdf.add_page()

    pdf.set_font("Helvetica", "B", 20)
    pdf.set_text_color(*INK)
    pdf.multi_cell(0, 9, _safe(idea["title"]), new_x="LMARGIN", new_y="NEXT")

    pdf.set_font("Helvetica", "", 11)
    pdf.set_text_color(*MUTED)
    pdf.multi_cell(0, 6, _safe(idea.get("description") or "No description yet."), new_x="LMARGIN", new_y="NEXT")
    pdf.ln(4)

    score = idea.get("viability_score")
    verdict = idea.get("viability_verdict") or "Unscored"
    pdf.set_font("Helvetica", "B", 14)
    pdf.set_text_color(*INK)
    score_text = f"{round(score)}/100" if score is not None else "-"
    pdf.cell(0, 8, f"Viability: {score_text} ({verdict})", new_x="LMARGIN", new_y="NEXT")
    pdf.ln(2)

    if breakdown:
        pdf.set_font("Helvetica", "B", 11)
        pdf.cell(0, 7, "Viability breakdown", new_x="LMARGIN", new_y="NEXT")
        pdf.set_font("Helvetica", "", 10)
        bar_max_w = 90.0
        for label, pct in breakdown:
            y_start = pdf.get_y()
            pdf.set_text_color(*INK)
            pdf.cell(55, 6, label)
            pdf.set_fill_color(*TEAL)
            fill_w = max(0.0, min(100.0, pct)) / 100 * bar_max_w
            x = pdf.get_x()
            pdf.set_fill_color(230, 230, 230)
            pdf.cell(bar_max_w, 5, "", fill=True)
            pdf.set_xy(x, y_start + 0.5)
            pdf.set_fill_color(*TEAL)
            pdf.cell(fill_w, 4, "", fill=True)
            pdf.set_xy(x + bar_max_w + 4, y_start)
            pdf.cell(0, 6, f"{round(pct)}%", new_x="LMARGIN", new_y="NEXT")
        pdf.set_font("Helvetica", "", 8)
        pdf.set_text_color(*MUTED)
        pdf.cell(0, 6, "Weights: market 30% . strategic 20% . technical 20% . ROI 20% . effort 10%",
                  new_x="LMARGIN", new_y="NEXT")
        pdf.ln(4)

    pdf.set_font("Helvetica", "B", 11)
    pdf.set_text_color(*INK)
    pdf.cell(0, 7, "Financial scenario", new_x="LMARGIN", new_y="NEXT")
    pdf.set_font("Helvetica", "", 10)
    rows = [
        ("Est. build cost", _kes(idea.get("est_cost_kes"))),
        ("Year 1 revenue", _kes(idea.get("est_revenue_year1_kes"))),
        ("Est. effort", f"{idea['est_effort_days']} days" if idea.get("est_effort_days") else "-"),
        ("Target client type", _safe(idea.get("target_client_type") or "-")),
    ]
    for label, value in rows:
        pdf.set_text_color(*MUTED)
        pdf.cell(55, 6.5, label)
        pdf.set_text_color(*INK)
        pdf.cell(0, 6.5, value, new_x="LMARGIN", new_y="NEXT")
    pdf.ln(4)

    pdf.set_font("Helvetica", "B", 11)
    pdf.set_text_color(*INK)
    pdf.cell(0, 7, "Notes", new_x="LMARGIN", new_y="NEXT")
    pdf.set_font("Helvetica", "", 10)
    pdf.set_text_color(*MUTED)
    pdf.multi_cell(0, 6, _safe(idea.get("notes") or "No notes."), new_x="LMARGIN", new_y="NEXT")

    pdf.set_y(-20)
    pdf.set_font("Helvetica", "", 8)
    pdf.set_text_color(*MUTED)
    pdf.cell(0, 6, f"qwerty-ops . idea {idea['id']} . status {idea.get('status', '-')}")

    out = pdf.output()
    return bytes(out)
