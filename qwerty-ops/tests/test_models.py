import os
import tempfile

tmp = tempfile.mkdtemp()
os.environ["QWERTYOPS_HOME"] = tmp

from app import models  # noqa: E402

models.init_db()


def test_viability_scoring_pursue():
    idea = models.create_idea(models.Idea(
        title="AI readiness audit package",
        market_signal=8, strategic_fit=9, technical_fit=9,
        est_effort_days=10, est_cost_kes=50000, est_revenue_year1_kes=400000,
    ))
    assert idea["viability_verdict"] == "Pursue"
    assert idea["viability_score"] > 70


def test_viability_scoring_park():
    idea = models.create_idea(models.Idea(
        title="Build a new social network",
        market_signal=1, strategic_fit=2, technical_fit=3,
        est_effort_days=365, est_cost_kes=5_000_000, est_revenue_year1_kes=0,
    ))
    assert idea["viability_verdict"] == "Park"


def test_promote_idea_creates_project_and_updates_status():
    idea = models.create_idea(models.Idea(title="Client X dashboard revamp"))
    project = models.create_project(name=idea["title"], idea_id=idea["id"], client_name="Client X")
    models.set_idea_status(idea["id"], "Promoted")
    refreshed = models.get_idea(idea["id"])
    assert refreshed["status"] == "Promoted"
    assert project["idea_id"] == idea["id"]


def test_project_tasks_and_digest():
    project = models.create_project(name="Internal tooling")
    models.add_task(project["id"], "Write spec")
    models.set_project_status(project["id"], "Active")
    full = models.get_project(project["id"])
    assert len(full["tasks"]) == 1
    d = models.digest()
    assert project["id"] in [p["id"] for p in d["active_projects"]]


def test_add_task_returns_the_task_not_its_parent_project():
    """Regression test: add_task used to `return get_project(project_id)`
    -- every other create_* function (create_idea, create_lead,
    create_project) returns the row it just created, so a caller reading
    ["id"] off add_task's result got the *project's* id back instead of
    the new task's. Anything that then called set_task_status with that
    id silently updated zero rows. Found by hand while checking the
    dashboard's per-project progress bar against a freshly completed
    task; see app/models.py's add_task for the full story."""
    project = models.create_project(name="Regression check")
    task = models.add_task(project["id"], "Do the thing")
    assert task["id"] != project["id"]
    assert task["title"] == "Do the thing"
    assert task["status"] == "Todo"

    models.set_task_status(task["id"], "Done")
    refreshed = models.get_project(project["id"])
    assert refreshed["tasks"][0]["status"] == "Done"


def test_leads_lifecycle():
    lead = models.create_lead(name="Acme Sacco", source="referral", interest="M-Pesa integration")
    models.set_lead_status(lead["id"], "Won", itflow_client_id="itflow-123")
    refreshed = models.get_lead(lead["id"])
    assert refreshed["status"] == "Won"
    assert refreshed["itflow_client_id"] == "itflow-123"


def test_notes_are_freestanding_and_listed_newest_first():
    older = models.create_note("First note", "body one")
    newer = models.create_note("Second note", "body two")
    notes = models.list_notes()
    ids = [n["id"] for n in notes]
    assert ids.index(newer["id"]) < ids.index(older["id"])
    assert models.get_note(older["id"])["body"] == "body one"


def test_time_entries_roll_up_to_task_and_project():
    project = models.create_project(name="Time tracking check")
    task = models.add_task(project["id"], "Build the thing")
    models.log_time(task["id"], 30, note="morning session")
    models.log_time(task["id"], 45)

    entries = models.list_time_entries(task["id"])
    assert len(entries) == 2
    assert models.task_time_total_minutes(task["id"]) == 75
    assert models.project_time_total_minutes(project["id"]) == 75

    full = models.get_project(project["id"])
    assert full["time_minutes"] == 75
    assert full["tasks"][0]["time_minutes"] == 75
