"""Browser assist for an APPROVED application. Runs only on the candidate's own machine.

It opens the application page in a visible browser using a persistent profile
(so the candidate's own logins are used), fills fields it can match to recorded
answers, attaches the CV PDF if there is a file input, and then STOPS. It never
clicks submit. The candidate reviews, submits, and then confirms with
`jobpipe applied <id>`.
"""

from __future__ import annotations

import os
import re
import sys
from pathlib import Path

from .api import ApprovalRequired, JobPipe
from .forms import draft_answer


def _label_for(page, element) -> str:
    return element.evaluate(
        """el => {
            const byFor = el.id && document.querySelector(`label[for="${CSS.escape(el.id)}"]`);
            const wrap = el.closest('label, [role=listitem], .form-group, .field, fieldset, div');
            return [el.getAttribute('aria-label'), byFor && byFor.innerText, el.placeholder, el.name,
                    wrap && wrap.innerText].filter(Boolean).join(' | ').slice(0, 300);
        }"""
    )


def assist(app_id: str, home: str | None = None, browser_profile: str | None = None) -> dict:
    jp = JobPipe(home)
    package = jp.prepare_submission(app_id)  # raises ApprovalRequired unless approved
    if not package.get("link"):
        raise ValueError("this application has no link to open")
    if sys.platform.startswith("linux") and not os.environ.get("DISPLAY") and not os.environ.get("WAYLAND_DISPLAY"):
        raise RuntimeError("No display found. Browser assist must run on the candidate's own desktop.")
    try:
        from playwright.sync_api import sync_playwright
    except ImportError as exc:
        raise RuntimeError("Browser assist needs Playwright: pip install 'jobpipe[browser]' && playwright install chromium") from exc

    answers = {fa["q"]: fa["a"] for fa in package["formAnswers"]}
    bank = jp.list_answers()
    cv_pdf = next((f for f in package["files"] if f.endswith("_CV.pdf")), None)
    filled, skipped = [], []
    user_dir = browser_profile or str(Path(jp.home) / "browser-profile")
    with sync_playwright() as pw:
        context = pw.chromium.launch_persistent_context(user_dir, headless=False)
        page = context.pages[0] if context.pages else context.new_page()
        page.goto(package["link"])
        page.wait_for_load_state("domcontentloaded")
        for element in page.query_selector_all("input[type=text], input[type=email], input[type=url], input[type=tel], input:not([type]), textarea"):
            if not element.is_visible() or element.input_value():
                continue
            label = _label_for(page, element)
            answer = next((a for q, a in answers.items() if q.lower()[:40] in label.lower()), None)
            if answer is None:
                drafted = draft_answer(label, jp.profile, bank)
                answer = None if drafted["needs_candidate"] else drafted["a"]
            if answer:
                element.fill(answer)
                filled.append(re.sub(r"\s+", " ", label)[:80])
            else:
                skipped.append(re.sub(r"\s+", " ", label)[:80])
        if cv_pdf:
            for file_input in page.query_selector_all("input[type=file]"):
                try:
                    file_input.set_input_files(cv_pdf)
                    filled.append(f"file: {Path(cv_pdf).name}")
                    break
                except Exception:
                    continue
        print("\nFilled what could be matched. Review every field, answer the rest yourself, and press Submit.")
        print("Close the browser when you are done. jobpipe will not submit anything.\n")
        try:
            page.wait_for_event("close", timeout=0)
        except Exception:
            pass
        context.close()
    return {"filled": filled, "left_for_you": skipped,
            "next": f"After submitting, run: jobpipe applied {app_id} --confirmed-by confirmation-page"}


__all__ = ["assist", "ApprovalRequired"]
