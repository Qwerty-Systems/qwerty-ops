#!/usr/bin/env python3
"""Seed the Ideas board with a couple of real starting points instead of
leaving it empty on a fresh deploy.

These are two concepts Cornelius has actually named and started branding
(Kasi, Niajiri) -- not invented filler. What's NOT real here: the
effort/cost/revenue estimates and fit scores below, which nobody has
assessed yet. Those are clearly-labeled starting guesses (see each
idea's notes field) meant to be opened and edited on the Ideas screen,
the same way you'd rough out a new idea before refining it -- not a
claim about what these are actually worth. Safe to re-run: skips any
title that's already in the ideas table.

Usage:
    export DATABASE_URL=...   # or QWERTYOPS_HOME for the SQLite default
    python3 scripts/seed_ideas.py
"""
from __future__ import annotations

import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from app import models  # noqa: E402

SEED_IDEAS = [
    models.Idea(
        title="Kasi",
        description=(
            "Large-scale African SME operations platform -- Swahili/Sheng "
            "for \"speed\". Name already chosen (over Vela and Kanzu, both "
            "ruled out by naming conflicts) and a first brand asset pack "
            "started, ahead of any build."
        ),
        target_client_type="African SMEs",
        est_effort_days=None,
        est_cost_kes=None,
        est_revenue_year1_kes=None,
        market_signal=5,
        strategic_fit=5,
        technical_fit=5,
        notes=(
            "Seed estimate -- nothing scored yet. Scope, effort, and revenue "
            "still need real numbers before this verdict means anything; "
            "edit every field here rather than trusting the starting 5s."
        ),
    ),
    models.Idea(
        title="Niajiri",
        description=(
            "Service marketplace platform. Stack already chosen: Spring "
            "Boot microservices + Flutter + React, fronted by Kong. Also "
            "doubled as the codebase for an Anthropic SWE-bench task-"
            "authoring exploration (Dockerfile/.dockerignore compliance "
            "work), so parts of the repo already exist."
        ),
        target_client_type="Service providers and their customers",
        est_effort_days=None,
        est_cost_kes=None,
        est_revenue_year1_kes=None,
        market_signal=5,
        strategic_fit=5,
        technical_fit=5,
        notes=(
            "Seed estimate -- nothing scored yet. The stack is picked and "
            "some scaffolding exists, but effort/cost/revenue and the fit "
            "scores below are starting guesses, not an assessment -- edit "
            "before trusting the verdict."
        ),
    ),
]


def main() -> None:
    existing_titles = {row["title"] for row in models.list_ideas()}
    created, skipped = [], []
    for idea in SEED_IDEAS:
        if idea.title in existing_titles:
            skipped.append(idea.title)
            continue
        models.create_idea(idea)
        created.append(idea.title)

    if created:
        print(f"seed_ideas: created {len(created)}: {', '.join(created)}")
    if skipped:
        print(f"seed_ideas: skipped {len(skipped)} (already present): {', '.join(skipped)}")
    if not created and not skipped:
        print("seed_ideas: nothing to do")


if __name__ == "__main__":
    main()
