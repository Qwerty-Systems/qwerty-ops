"""Job board adapters. Each adapter reads a public API or RSS feed that allows automated access.

Boards that forbid automation (LinkedIn, Indeed, Glassdoor, ReliefWeb...) are never
fetched: `fetch_listing` refuses them and asks for pasted text instead.
"""

from .base import BLOCKED_DOMAINS, SourceError, fetch_listing, html_to_text, is_blocked
from .boards import ADAPTERS, search_all

__all__ = ["ADAPTERS", "BLOCKED_DOMAINS", "SourceError", "fetch_listing", "html_to_text", "is_blocked", "search_all"]
