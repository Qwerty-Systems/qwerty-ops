import os
import tempfile

tmp = tempfile.mkdtemp()
os.environ["QWERTYOPS_HOME"] = tmp

from app import models  # noqa: E402

models.init_db()


def test_request_approval_rejects_unregistered_apply_fn():
    try:
        models.request_approval(
            kind="test", summary="should fail", diff="n/a",
            apply_fn="delete_everything", apply_args={},
        )
        assert False, "expected ValueError"
    except ValueError:
        pass


def test_approve_runs_the_registered_action():
    idea = models.create_idea(models.Idea(title="Approvals test idea"))
    approval = models.request_approval(
        kind="idea_status", summary="Mark idea as Reviewing",
        diff=f"status: New -> Reviewing", apply_fn="set_idea_status",
        apply_args={"idea_id": idea["id"], "status": "Reviewing"},
        entity="idea", entity_id=idea["id"],
    )
    assert approval["status"] == "pending"
    assert approval["apply_args"] == {"idea_id": idea["id"], "status": "Reviewing"}

    decided = models.decide_approval(approval["id"], "approve")
    assert decided["status"] == "applied"

    refreshed = models.get_idea(idea["id"])
    assert refreshed["status"] == "Reviewing"


def test_reject_does_not_run_the_action():
    idea = models.create_idea(models.Idea(title="Rejected approval idea"))
    approval = models.request_approval(
        kind="idea_status", summary="Mark idea as Park",
        diff="status: New -> Park", apply_fn="set_idea_status",
        apply_args={"idea_id": idea["id"], "status": "Park"},
    )
    decided = models.decide_approval(approval["id"], "reject", note="not yet")
    assert decided["status"] == "rejected"

    refreshed = models.get_idea(idea["id"])
    assert refreshed["status"] == "New"  # untouched


def test_decide_is_not_retroactive():
    idea = models.create_idea(models.Idea(title="Already decided idea"))
    approval = models.request_approval(
        kind="idea_status", summary="x", diff="x", apply_fn="set_idea_status",
        apply_args={"idea_id": idea["id"], "status": "Park"},
    )
    models.decide_approval(approval["id"], "reject")
    second = models.decide_approval(approval["id"], "approve")
    assert second["status"] == "rejected"  # the reject stands; approve had no effect
    assert models.get_idea(idea["id"])["status"] == "New"


def test_expired_approvals_are_never_applied():
    idea = models.create_idea(models.Idea(title="Expiring idea"))
    approval = models.request_approval(
        kind="idea_status", summary="x", diff="x", apply_fn="set_idea_status",
        apply_args={"idea_id": idea["id"], "status": "Park"},
        expires_in_days=-1,  # already in the past
    )
    # list_approvals / get_approval sweep expired pending ones on every call
    refreshed = models.get_approval(approval["id"])
    assert refreshed["status"] == "expired"

    decided = models.decide_approval(approval["id"], "approve")
    assert decided["status"] == "expired"
    assert models.get_idea(idea["id"])["status"] == "New"


def test_list_approvals_filters_by_status():
    before = len(models.list_approvals("pending"))
    idea = models.create_idea(models.Idea(title="Listed idea"))
    models.request_approval(
        kind="idea_status", summary="x", diff="x", apply_fn="set_idea_status",
        apply_args={"idea_id": idea["id"], "status": "Park"},
    )
    after = len(models.list_approvals("pending"))
    assert after == before + 1
