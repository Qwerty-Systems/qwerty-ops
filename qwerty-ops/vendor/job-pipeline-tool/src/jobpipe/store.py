"""SQLite store with the hub's four collections plus an audit log.

Each record is a JSON document with an optimistic-concurrency `version`, so
several agents can share one database without silently overwriting each other.
"""

from __future__ import annotations

import json
import sqlite3
from pathlib import Path
from typing import Any

from .models import now_iso

COLLECTIONS = ("applications", "answers", "runs", "routine")


class VersionConflict(Exception):
    """Raised when a write is pinned to a version that is no longer current."""


class Store:
    def __init__(self, path: str | Path):
        self.path = str(path)
        self.db = sqlite3.connect(self.path, check_same_thread=False)
        self.db.row_factory = sqlite3.Row
        self.db.execute("PRAGMA journal_mode=WAL")
        for name in COLLECTIONS:
            self.db.execute(
                f"CREATE TABLE IF NOT EXISTS {name} ("
                "id TEXT PRIMARY KEY, doc TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1)"
            )
        self.db.execute(
            "CREATE TABLE IF NOT EXISTS events ("
            "seq INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT, collection TEXT, doc_id TEXT, "
            "action TEXT, actor TEXT, detail TEXT)"
        )
        self.db.commit()

    def close(self) -> None:
        self.db.close()

    @staticmethod
    def _check(collection: str) -> None:
        if collection not in COLLECTIONS:
            raise ValueError(f"unknown collection {collection!r}; use one of {COLLECTIONS}")

    def get(self, collection: str, doc_id: str) -> dict | None:
        self._check(collection)
        row = self.db.execute(f"SELECT doc, version FROM {collection} WHERE id=?", (doc_id,)).fetchone()
        if not row:
            return None
        doc = json.loads(row["doc"])
        doc["id"] = doc_id
        doc["_version"] = row["version"]
        return doc

    def list(self, collection: str) -> list[dict]:
        self._check(collection)
        out = []
        for row in self.db.execute(f"SELECT id, doc, version FROM {collection} ORDER BY id"):
            doc = json.loads(row["doc"])
            doc["id"] = row["id"]
            doc["_version"] = row["version"]
            out.append(doc)
        return out

    def put(self, collection: str, doc_id: str, doc: dict, *, if_version: int | None = None,
            actor: str = "system", action: str = "set") -> dict:
        """Create or replace a document. Pin `if_version` to refuse stale overwrites."""
        self._check(collection)
        clean = {k: v for k, v in doc.items() if k not in ("id", "_version")}
        current = self.db.execute(f"SELECT version FROM {collection} WHERE id=?", (doc_id,)).fetchone()
        if current and if_version is not None and current["version"] != if_version:
            raise VersionConflict(
                f"{collection}/{doc_id} is at version {current['version']}, not {if_version}; re-read and retry"
            )
        version = current["version"] + 1 if current else 1
        self.db.execute(
            f"INSERT INTO {collection}(id, doc, version) VALUES(?,?,?) "
            "ON CONFLICT(id) DO UPDATE SET doc=excluded.doc, version=excluded.version",
            (doc_id, json.dumps(clean, ensure_ascii=False), version),
        )
        self.log(collection, doc_id, action, actor)
        self.db.commit()
        return self.get(collection, doc_id)

    def update(self, collection: str, doc_id: str, fields: dict, *, if_version: int | None = None,
               actor: str = "system", action: str = "update") -> dict:
        doc = self.get(collection, doc_id)
        if doc is None:
            raise KeyError(f"{collection}/{doc_id} not found")
        version = doc["_version"]
        if if_version is not None and if_version != version:
            raise VersionConflict(f"{collection}/{doc_id} is at version {version}, not {if_version}")
        for key, value in fields.items():
            if value is None:
                doc.pop(key, None)
            else:
                doc[key] = value
        return self.put(collection, doc_id, doc, if_version=version, actor=actor, action=action)

    def delete(self, collection: str, doc_id: str, actor: str = "system") -> bool:
        self._check(collection)
        cur = self.db.execute(f"DELETE FROM {collection} WHERE id=?", (doc_id,))
        self.log(collection, doc_id, "delete", actor)
        self.db.commit()
        return cur.rowcount > 0

    def log(self, collection: str, doc_id: str, action: str, actor: str, detail: Any = None) -> None:
        self.db.execute(
            "INSERT INTO events(at, collection, doc_id, action, actor, detail) VALUES(?,?,?,?,?,?)",
            (now_iso(), collection, doc_id, action, actor, json.dumps(detail) if detail is not None else None),
        )

    def history(self, doc_id: str | None = None, limit: int = 50) -> list[dict]:
        sql = "SELECT * FROM events"
        args: tuple = ()
        if doc_id:
            sql += " WHERE doc_id=?"
            args = (doc_id,)
        sql += " ORDER BY seq DESC LIMIT ?"
        rows = self.db.execute(sql, args + (limit,)).fetchall()
        return [
            {**dict(r), "detail": json.loads(r["detail"]) if r["detail"] else None}
            for r in rows
        ]
