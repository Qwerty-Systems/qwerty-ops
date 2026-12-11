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


def test_leads_lifecycle():
    lead = models.create_lead(name="Acme Sacco", source="referral", interest="M-Pesa integration")
    models.set_lead_status(lead["id"], "Won", itflow_client_id="itflow-123")
    refreshed = models.get_lead(lead["id"])
    assert refreshed["status"] == "Won"
    assert refreshed["itflow_client_id"] == "itflow-123"
