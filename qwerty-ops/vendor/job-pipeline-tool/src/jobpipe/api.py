"""JobPipe: the one object every interface (Python, CLI, MCP, tool schemas) drives.

Hard rules enforced here, not left to the caller:
- Nothing is ever submitted by this code. `prepare_submission` and the browser
  helper refuse unless the candidate recorded approval for that exact role.
- Approving changes only `approval` and `decidedAt`.
- Status "Applied" is set only through `mark_applied`, which needs a confirmation source.
- Facts the profile lacks are returned as questions, never filled with placeholders.
"""

from __future__ import annotations

import json
import re
import shutil
from pathlib import Path

from . import analysis, documents, followups, forms, hubio, report
from .config import data_dir
from .models import (FOLLOW_UP_DAYS, STATUSES, add_days, now_iso, parse_date, slugify, today,
                     validate_application)
from .profile import FACT_KEYS, load_profile, save_profile
from .review import review
from .sources import fetch_listing, is_blocked, search_all
from .sources.base import SourceError
from .store import Store, VersionConflict  # noqa: F401  (re-exported for callers)


class ApprovalRequired(PermissionError):
    """Raised when an outward action is attempted without the candidate's approval."""


class JobPipe:
    def __init__(self, home: str | Path | None = None):
        self.home = data_dir(home)
        self.store = Store(self.home / "jobpipe.db")
        self.profile_path = self.home / "profile.json"
        self._profile: dict | None = None

    # ------------------------------------------------------------------ setup
    def init(self, profile: str | Path | None = None, hub: str | Path | None = None) -> dict:
        """Copy a profile.json into the data dir and optionally import hub data."""
        result = {"home": str(self.home)}
        if profile:
            shutil.copyfile(profile, self.profile_path)
            self._profile = None
            result["profile"] = str(self.profile_path)
        if hub:
            result["imported"] = self.import_hub(hub)
        return result

    @property
    def profile(self) -> dict:
        if self._profile is None:
            self._profile = load_profile(self.profile_path)
        return self._profile

    def get_profile(self) -> dict:
        return self.profile

    def set_fact(self, key: str, value: str) -> dict:
        """Record a fact only the candidate knows (salary, notice period...). Stays local in the data dir."""
        if key not in FACT_KEYS:
            raise ValueError(f"unknown fact {key!r}; known facts: {sorted(FACT_KEYS)}")
        profile = self.profile
        profile.setdefault("facts", {})[key] = value
        save_profile(self.profile_path, profile)
        return {"facts": profile["facts"], "known_fact_keys": FACT_KEYS}

    def missing_facts(self) -> dict:
        facts = self.profile.get("facts") or {}
        return {k: label for k, label in FACT_KEYS.items() if not facts.get(k)}

    # ----------------------------------------------------------- applications
    def list_applications(self, status: str | None = None, approval: str | None = None,
                          query: str | None = None, min_fit: int | None = None, brief: bool = True) -> list[dict]:
        apps = self.store.list("applications")
        if status:
            wanted = {s.strip().lower() for s in status.split(",")}
            apps = [a for a in apps if (a.get("status") or "").lower() in wanted]
        if approval is not None:
            apps = [a for a in apps if (a.get("approval") or "") == approval]
        if min_fit is not None:
            apps = [a for a in apps if (a.get("fitScore") or 0) >= min_fit]
        if query:
            q = query.lower()
            apps = [a for a in apps if q in json.dumps(a, ensure_ascii=False).lower()]
        apps.sort(key=lambda a: (-(a.get("fitScore") or 0), a.get("company") or ""))
        if brief:
            keep = ("id", "role", "company", "status", "approval", "fitScore", "deadline", "dateApplied",
                    "followUp", "location", "salary", "link", "source")
            return [{k: a.get(k) for k in keep if a.get(k) not in (None, "")} for a in apps]
        return apps

    def get_application(self, app_id: str) -> dict:
        app = self.store.get("applications", app_id)
        if app is None:
            raise KeyError(f"no application {app_id!r}")
        return app

    def find_duplicate(self, role: str = "", company: str = "", link: str = "") -> dict | None:
        """Duplicate = same link, or same company plus role (case-insensitive)."""
        norm = lambda s: re.sub(r"\W+", " ", (s or "").lower()).strip()  # noqa: E731
        for app in self.store.list("applications"):
            if link and app.get("link") and app["link"].rstrip("/") == link.rstrip("/"):
                return app
            if company and role and norm(app.get("company")) == norm(company) and norm(app.get("role")) == norm(role):
                return app
        return None

    def add_application(self, role: str, company: str, *, actor: str = "manual", allow_duplicate: bool = False,
                        **fields) -> dict:
        """Create a record (status Saved). Returns {created, id, application} or the existing duplicate."""
        dup = self.find_duplicate(role, company, fields.get("link", ""))
        if dup and not allow_duplicate:
            return {"created": False, "duplicate_of": dup["id"], "application": dup}
        stamp = now_iso()
        doc = {"role": role, "company": company, "status": "Saved", "approval": "",
               "addedBy": "automation" if actor == "automation" else "manual",
               "createdAt": stamp, "updatedAt": stamp, **{k: v for k, v in fields.items() if v not in (None, "")}}
        problems = validate_application(doc)
        if problems:
            raise ValueError("; ".join(problems))
        base = slugify(company, role)
        app_id, n = base, 2
        while self.store.get("applications", app_id):
            app_id, n = f"{base}-{n}", n + 1
        saved = self.store.put("applications", app_id, doc, actor=actor, action="create")
        return {"created": True, "id": app_id, "application": saved}

    def update_application(self, app_id: str, fields: dict, if_version: int | None = None,
                           actor: str = "agent") -> dict:
        """Merge fields into a record. Guarded fields must go through their own methods."""
        guarded = {"approval", "decidedAt", "dateApplied"}
        if guarded & set(fields):
            raise ApprovalRequired(f"{sorted(guarded & set(fields))} can only change via approve/reject/mark_applied")
        if fields.get("status") == "Applied":
            raise ApprovalRequired("use mark_applied to record a confirmed submission")
        app = self.get_application(app_id)
        merged = {**app, **fields}
        problems = validate_application({k: v for k, v in merged.items() if k not in ("id", "_version")})
        if problems:
            raise ValueError("; ".join(problems))
        fields = {**fields, "updatedAt": now_iso()}
        return self.store.update("applications", app_id, fields, if_version=if_version, actor=actor)

    def delete_application(self, app_id: str) -> bool:
        return self.store.delete("applications", app_id, actor="manual")

    def add_from_text(self, text: str, role: str = "", company: str = "", link: str = "", source: str = "Pasted",
                      location: str = "", deadline: str = "", salary: str = "", analyse: bool = True) -> dict:
        """Create a record from pasted listing text (the route for LinkedIn, Indeed, screenshots...)."""
        lines = [ln.strip() for ln in text.splitlines() if ln.strip()]
        if not role and lines:
            role = lines[0][:120]
        if not company:
            m = re.search(r"(?im)^(?:company|employer|organi[sz]ation)\s*[:\-]\s*(.+)$", text) or \
                re.search(r"\b(?:at|join)\s+([A-Z][\w&.\- ]{1,40}?)(?:[,.!]|\s+(?:as|is|we|and)\b)", text)
            company = m.group(1).strip() if m else "To confirm"
        if not deadline:
            m = re.search(r"(?i)(?:deadline|closing date|apply by|closes)\D{0,12}(\d{4}-\d{2}-\d{2})", text)
            deadline = m.group(1) if m else ""
        result = self.add_application(role, company, link=link, source=source, location=location,
                                      deadline=deadline, salary=salary, listing=text[:12000])
        if result["created"] and analyse:
            result["analysis"] = self.analyse(result["id"])
        return result

    def add_from_url(self, url: str, role: str = "", company: str = "", analyse: bool = True) -> dict:
        """Fetch a listing when the site allows it; otherwise save the link and ask for pasted text."""
        if is_blocked(url):
            res = self.add_application(role or f"Listing at {url}", company or "To confirm", link=url,
                                       notes="This site blocks automated reading. Paste the listing text "
                                             "(add_listing_text) to analyse it.")
            res["needs_candidate"] = ["Paste the listing text or a screenshot; the site blocks automated reading."]
            return res
        try:
            page = fetch_listing(url)
        except SourceError as exc:
            res = self.add_application(role or f"Listing at {url}", company or "To confirm", link=url,
                                       notes=f"Could not read the page ({exc}). Paste the listing text.")
            res["needs_candidate"] = [str(exc)]
            return res
        title = role or page["title"].split("|")[0].split(" - ")[0].strip()
        return self.add_from_text(page["text"], role=title, company=company, link=url, source="Web", analyse=analyse)

    def add_listing_text(self, app_id: str, text: str, analyse: bool = True) -> dict:
        """Attach pasted listing text to an existing record (e.g. a LinkedIn link saved earlier)."""
        app = self.update_application(app_id, {"listing": text[:12000]})
        return {"application": app, "analysis": self.analyse(app_id) if analyse else None}

    # ---------------------------------------------------------------- analyst
    def analyse(self, app_id: str, save: bool = True) -> dict:
        app = self.get_application(app_id)
        if not app.get("listing"):
            return {"id": app_id, "error": "no listing text yet; paste it with add_listing_text"}
        result = analysis.analyse(self.profile, app.get("role", ""), app["listing"], app.get("location", ""),
                                  app.get("company", ""))
        if save:
            fields = {k: result[k] for k in ("fitScore", "requirements", "gaps", "fitNotes")}
            fields["questions"] = list(dict.fromkeys((app.get("questions") or []) + result["questions"]))
            self.update_application(app_id, fields, actor="analyst")
        return {"id": app_id, **result}

    # ----------------------------------------------------------------- writer
    def draft_documents(self, app_id: str, formats: list[str] | None = None) -> dict:
        """Tailored CV + cover letter, fact-checked, saved under <home>/documents/<id>/."""
        formats = formats or ["md", "docx", "pdf"]
        app = self.get_application(app_id)
        cv = documents.build_cv(self.profile, app)
        letter = documents.build_cover_letter(self.profile, app)
        allowed = [app.get("role", ""), app.get("company", ""), app.get("listing", ""), app.get("gaps", "")]
        cv_review = review(cv, self.profile, kind="cv", allowed_terms=allowed)
        letter_review = review(letter["text"], self.profile, kind="cover", allowed_terms=allowed)
        folder = self.home / "documents" / app_id
        stem = re.sub(r"\W+", "_", self.profile.get("name", "Candidate")).strip("_")
        files = {
            "cv": documents.render(cv, folder / f"{stem}_CV", formats),
            "cover": documents.render(letter["text"], folder / f"{stem}_Cover_Letter", formats),
        }
        docs = [d for d in app.get("docs") or [] if not str(d.get("url", "")).startswith("file://")]
        for kind, paths in files.items():
            for fmt, path in paths.items():
                if not path.startswith("error"):
                    docs.append({"label": f"{'CV' if kind == 'cv' else 'Cover letter'} ({fmt})",
                                 "url": Path(path).resolve().as_uri()})
        fields = {"cvText": cv, "coverText": letter["text"], "docs": docs}
        questions = list(dict.fromkeys((app.get("questions") or []) + letter["needs_candidate"]))
        fields["questions"] = questions
        passed = cv_review["passed"] and letter_review["passed"]
        if passed and app.get("status") == "Saved":
            fields["status"] = "Ready"
        self.update_application(app_id, fields, actor="writer")
        if passed and not app.get("approval"):
            self._set_approval(app_id, "pending", note="drafts ready for your decision")
        return {"id": app_id, "files": files, "review": {"cv": cv_review, "cover": letter_review},
                "needs_candidate": letter["needs_candidate"], "passed": passed}

    def save_document_text(self, app_id: str, kind: str, text: str, formats: list[str] | None = None) -> dict:
        """Store an AI- or human-edited CV/letter after it passes the fact check. Failing text is not saved."""
        if kind not in ("cv", "cover"):
            raise ValueError("kind must be 'cv' or 'cover'")
        app = self.get_application(app_id)
        allowed = [app.get("role", ""), app.get("company", ""), app.get("listing", ""), app.get("gaps", "")]
        result = review(text, self.profile, kind=kind, allowed_terms=allowed)
        if not result["passed"]:
            return {"saved": False, "review": result}
        stem = re.sub(r"\W+", "_", self.profile.get("name", "Candidate")).strip("_")
        name = f"{stem}_CV" if kind == "cv" else f"{stem}_Cover_Letter"
        paths = documents.render(text, self.home / "documents" / app_id / name, formats or ["md", "docx", "pdf"])
        self.update_application(app_id, {"cvText" if kind == "cv" else "coverText": text}, actor="writer")
        return {"saved": True, "review": result, "files": paths}

    def review_text(self, text: str, kind: str = "cv", app_id: str | None = None) -> dict:
        allowed = []
        if app_id:
            app = self.get_application(app_id)
            allowed = [app.get("role", ""), app.get("company", ""), app.get("listing", ""), app.get("gaps", "")]
        return review(text, self.profile, kind=kind, allowed_terms=allowed)

    # ------------------------------------------------------------------ forms
    def draft_form_answers(self, questions: list[str] | str, app_id: str | None = None, save: bool = True) -> dict:
        """Answer form questions from facts, profile and answer bank. Unknowns come back as needs_candidate."""
        if isinstance(questions, str):
            questions = forms.split_questions(questions)
        bank = self.store.list("answers")
        drafted = [forms.draft_answer(q, self.profile, bank) for q in questions]
        answered = [{"q": d["q"], "a": d["a"]} for d in drafted if not d["needs_candidate"]]
        needs = [{"q": d["q"], "ask": d.get("ask", "")} for d in drafted if d["needs_candidate"]]
        if app_id and save:
            app = self.get_application(app_id)
            existing = {fa["q"]: fa for fa in app.get("formAnswers") or []}
            for fa in answered:
                existing[fa["q"]] = fa
            q_list = list(dict.fromkeys((app.get("questions") or []) + [f"{n['q']} ({n['ask']})" for n in needs]))
            self.update_application(app_id, {"formAnswers": list(existing.values()), "questions": q_list}, actor="writer")
        return {"answers": drafted, "answered": len(answered), "needs_candidate": needs}

    def record_form_answer(self, app_id: str, question: str, answer: str) -> dict:
        """Save one answer (written by the candidate or an AI) after a fact check."""
        app = self.get_application(app_id)
        allowed = [app.get("role", ""), app.get("company", ""), app.get("listing", "")]
        result = review(answer, self.profile, kind="answer", allowed_terms=allowed)
        if not result["passed"]:
            return {"saved": False, "review": result}
        existing = [fa for fa in app.get("formAnswers") or [] if fa.get("q") != question]
        existing.append({"q": question, "a": answer})
        self.update_application(app_id, {"formAnswers": existing}, actor="writer")
        return {"saved": True, "review": result}

    # ----------------------------------------------------------- answer bank
    def list_answers(self) -> list[dict]:
        return sorted(self.store.list("answers"), key=lambda a: a.get("order", 999))

    def upsert_answer(self, question: str, answer: str, tags: str = "", answer_id: str | None = None,
                      order: int | None = None) -> dict:
        result = review(answer, self.profile, kind="answer")
        if not result["passed"]:
            return {"saved": False, "review": result}
        answer_id = answer_id or slugify(question)[:60]
        existing = self.store.get("answers", answer_id) or {}
        doc = {"question": question, "answer": answer, "tags": tags or existing.get("tags", ""),
               "order": order if order is not None else existing.get("order", len(self.store.list("answers")) + 1),
               "updatedAt": now_iso()}
        return {"saved": True, "answer": self.store.put("answers", answer_id, doc, actor="manual")}

    def delete_answer(self, answer_id: str) -> bool:
        return self.store.delete("answers", answer_id, actor="manual")

    # --------------------------------------------------------- approval gate
    def _set_approval(self, app_id: str, value: str, note: str = "") -> dict:
        fields = {"approval": value, "updatedAt": now_iso()}
        if value in ("approved", "rejected"):
            fields["decidedAt"] = now_iso()
        actor = "system" if value == "pending" else "candidate"
        action = f"approval:{value}" + (f" ({note})" if note else "")
        return self.store.update("applications", app_id, fields, actor=actor, action=action)

    def request_approval(self, app_id: str) -> dict:
        return self._set_approval(app_id, "pending")

    def approve(self, app_id: str, note: str = "") -> dict:
        """The candidate's yes for one role. Changes only approval and decidedAt; submits nothing."""
        self.get_application(app_id)
        return self._set_approval(app_id, "approved", note)

    def reject(self, app_id: str, note: str = "", skip: bool = True) -> dict:
        self.get_application(app_id)
        app = self._set_approval(app_id, "rejected", note)
        if skip and app.get("status") in ("Saved", "Ready"):
            app = self.store.update("applications", app_id, {"status": "Skipped"}, actor="approval")
        return app

    def prepare_submission(self, app_id: str) -> dict:
        """Everything needed to submit one approved application. Refuses without approval."""
        app = self.get_application(app_id)
        if app.get("approval") != "approved":
            raise ApprovalRequired(f"{app_id} is not approved (approval={app.get('approval')!r}). "
                                   "Ask the candidate, then call approve().")
        folder = self.home / "documents" / app_id
        files = sorted(str(p) for p in folder.glob("*")) if folder.exists() else []
        return {
            "id": app_id, "role": app.get("role"), "company": app.get("company"), "link": app.get("link"),
            "files": files, "cvText": app.get("cvText", ""), "coverText": app.get("coverText", ""),
            "formAnswers": app.get("formAnswers") or [],
            "open_questions": app.get("questions") or [],
            "instructions": "Submit only through the candidate's own session. After a confirmation page or email, "
                            "call mark_applied with confirmed_by set to how it was confirmed.",
        }

    def mark_applied(self, app_id: str, confirmed_by: str = "candidate", applied_on: str | None = None) -> dict:
        """Record a confirmed submission: status Applied, dateApplied, followUp +7 days."""
        if confirmed_by not in ("candidate", "confirmation-page", "confirmation-email"):
            raise ValueError("confirmed_by must be candidate, confirmation-page or confirmation-email")
        app = self.get_application(app_id)
        if app.get("approval") != "approved" and confirmed_by != "candidate":
            raise ApprovalRequired("only the candidate can confirm a submission that was never approved")
        day = applied_on or today().isoformat()
        if parse_date(day) is None:
            raise ValueError("applied_on must be YYYY-MM-DD")
        if app.get("approval") != "approved":
            self._set_approval(app_id, "approved", "candidate applied directly")
        return self.store.update("applications", app_id, {
            "status": "Applied", "dateApplied": day, "followUp": add_days(day, FOLLOW_UP_DAYS), "updatedAt": now_iso(),
        }, actor=confirmed_by, action="applied")

    def set_status(self, app_id: str, status: str, note: str = "") -> dict:
        """Move a role along (Screening, Interview, Offer, Rejected, Withdrawn...). Use mark_applied for Applied."""
        if status not in STATUSES:
            raise ValueError(f"status must be one of {STATUSES}")
        app = self.get_application(app_id)
        fields: dict = {"status": status}
        if note:
            fields["followUps"] = (app.get("followUps") or []) + [{"date": today().isoformat(), "note": f"{status}: {note}"}]
        if status in ("Screening", "Interview"):
            fields["followUp"] = add_days(today(), FOLLOW_UP_DAYS)
        return self.update_application(app_id, fields, actor="tracker")

    # ------------------------------------------------------------- follow-ups
    def log_follow_up(self, app_id: str, note: str, next_in_days: int = FOLLOW_UP_DAYS) -> dict:
        app = self.get_application(app_id)
        entries = (app.get("followUps") or []) + [{"date": today().isoformat(), "note": note}]
        fields = {"followUps": entries}
        if next_in_days:
            fields["followUp"] = add_days(today(), next_in_days)
        return self.update_application(app_id, fields, actor="chaser")

    def follow_ups(self, on: str | None = None) -> dict:
        day = parse_date(on) or today()
        due = followups.due_follow_ups(self.store.list("applications"), day)
        return {"date": day.isoformat(), "due": [
            {"id": a["id"], "role": a.get("role"), "company": a.get("company"), "daysOverdue": a["daysOverdue"],
             "contact": a.get("contact", ""), "draft": followups.draft_check_in(a, self.profile)} for a in due
        ], "note": "Drafts only. Nothing is sent; the candidate sends or approves each one."}

    def weekly(self, on: str | None = None, apply: bool = True) -> dict:
        """Monday routine: mark 21-day-silent roles Ghosted, then list follow-ups with drafts."""
        day = parse_date(on) or today()
        ghosted = []
        for app in self.store.list("applications"):
            if followups.is_ghosted(app, day):
                ghosted.append(app["id"])
                if apply:
                    self.store.update("applications", app["id"], {
                        "status": "Ghosted", "updatedAt": now_iso(),
                        "followUps": (app.get("followUps") or []) + [{"date": day.isoformat(),
                                                                      "note": "Marked Ghosted: 21 days without a reply"}],
                    }, actor="chaser", action="ghosted")
        return {"ghosted": ghosted, "applied": apply, **self.follow_ups(day.isoformat())}

    # ---------------------------------------------------------------- scout
    def search(self, terms: list[str] | None = None, sources: list[str] | None = None, per_source: int = 20,
               score: bool = True) -> dict:
        """Search boards (read-only). Marks results already in the tracker and scores the rest."""
        terms = terms or (self.profile.get("targets") or {}).get("search_terms") or ["software engineer"]
        found = search_all(terms, sources, per_source)
        for job in found["jobs"]:
            dup = self.find_duplicate(job.get("role", ""), job.get("company", ""), job.get("link", ""))
            job["inTracker"] = dup["id"] if dup else None
            if score and not dup:
                res = analysis.analyse(self.profile, job.get("role", ""), job.get("listing", ""), job.get("location", ""))
                job["fitScore"] = res["fitScore"]
                job["fitNotes"] = res["fitNotes"]
        found["jobs"].sort(key=lambda j: -(j.get("fitScore") or 0))
        return found

    def daily_run(self, terms: list[str] | None = None, sources: list[str] | None = None, keep: int | None = None,
                  min_fit: int | None = None, jobs: list[dict] | None = None, draft: bool = True,
                  formats: list[str] | None = None) -> dict:
        """Scout -> Analyst -> Writer -> Reviewer -> Tracker. New roles land as Saved/pending. Nothing is submitted."""
        targets = self.profile.get("targets") or {}
        keep = keep or targets.get("keep_per_run", 5)
        min_fit = min_fit if min_fit is not None else targets.get("min_fit_to_keep", 55)
        if jobs is None:
            found = self.search(terms, sources)
        else:  # caller (e.g. an AI that browsed elsewhere) supplies candidate jobs
            found = {"jobs": jobs, "errors": {}, "searched": ["supplied"]}
            for job in jobs:
                dup = self.find_duplicate(job.get("role", ""), job.get("company", ""), job.get("link", ""))
                job["inTracker"] = dup["id"] if dup else None
                job["fitScore"] = analysis.analyse(self.profile, job.get("role", ""), job.get("listing", ""),
                                                   job.get("location", ""))["fitScore"]
        fresh = [j for j in found["jobs"] if not j.get("inTracker") and (j.get("fitScore") or 0) >= min_fit]
        fresh.sort(key=lambda j: -(j.get("fitScore") or 0))
        added = []
        for job in fresh[:keep]:
            fields = {k: job.get(k, "") for k in ("link", "source", "location", "salary", "listing", "deadline")}
            res = self.add_application(job.get("role") or "Untitled role", job.get("company") or "To confirm",
                                       actor="automation", notes=f"Found by daily run ({job.get('source', '')}).", **fields)
            if not res["created"]:
                continue
            self.analyse(res["id"])
            if draft:
                self.draft_documents(res["id"], formats or ["md", "pdf"])
            app = self.get_application(res["id"])
            if app.get("approval") != "pending":
                self._set_approval(res["id"], "pending", "daily run")
            added.append(res["id"])
        day = today().isoformat()
        summary = (f"Searched {', '.join(found['searched'])}: {len(found['jobs'])} results, "
                   f"{sum(1 for j in found['jobs'] if j.get('inTracker'))} already tracked, "
                   f"{len(fresh)} at fit {min_fit}+, added {len(added)}.")
        if found["errors"]:
            summary += " Unreachable: " + "; ".join(f"{k} ({v})" for k, v in found["errors"].items())
        run_id = day
        n = 2
        while self.store.get("runs", run_id):
            run_id, n = f"{day}-{n}", n + 1
        self.store.put("runs", run_id, {"date": day, "summary": summary, "searched": found["searched"], "added": added},
                       actor="automation")
        return {"run": run_id, "summary": summary, "added": added, "errors": found["errors"],
                "digest": self.digest()}

    # --------------------------------------------------------------- reports
    def status_report(self, on: str | None = None) -> dict:
        day = parse_date(on) or today()
        return report.build_report(self.store.list("applications"), self.store.list("runs"), day)

    def digest(self, on: str | None = None) -> str:
        return report.digest_markdown(self.status_report(on))

    def dashboard(self, path: str | Path | None = None) -> str:
        path = Path(path or self.home / "dashboard.html")
        apps = [{k: v for k, v in a.items() if k not in ("_version", "cvText", "listing")}
                for a in self.store.list("applications")]
        path.write_text(report.dashboard_html(apps, self.list_answers(), self.status_report()), encoding="utf-8")
        return str(path)

    def history(self, app_id: str | None = None, limit: int = 50) -> list[dict]:
        return self.store.history(app_id, limit)

    # ------------------------------------------------------------ import/export
    def import_hub(self, path: str | Path, mode: str = "newer") -> dict:
        return hubio.import_records(self.store, hubio.read_hub(path), mode)

    def export_hub(self, path: str | Path, bundle: bool = False) -> dict:
        return hubio.export_hub(self.store, path, bundle)

    def export_csv(self, path: str | Path | None = None) -> str:
        return str(hubio.export_csv(self.store.list("applications"), path or self.home / "applications.csv"))

    def export_ics(self, path: str | Path | None = None) -> str:
        return str(hubio.export_ics(self.store.list("applications"), path or self.home / "job-dates.ics"))

