"""The sms_stat -> qwerty-ops Finance bridge.

sms_stat (the Flutter app, Android-only, parses M-Pesa SMS on-device) has
its own CSV export matching `MpesaTransaction.csvHeader`:
    Date, Time, Code, Type, Amount, Fee, BalanceAfter, Counterparty,
    AccountOrPhone, SenderAddress, RawMessage

That CSV is the bridge: sms_stat exports it (Share -> Save/send the file),
and `import_csv` here ingests it into `finance_transactions`, matching it
to a business category by M-Pesa transaction type. Re-importing the same
export (or an overlapping later one) is safe — rows are deduplicated by
`mpesa_code`.
"""
from __future__ import annotations

import csv
import io
from datetime import datetime
from typing import Optional

from sqlalchemy import text

from .models import ENGINE, _row, _rows, log, new_id, now

CSV_HEADER = [
    "Date", "Time", "Code", "Type", "Amount", "Fee", "BalanceAfter",
    "Counterparty", "AccountOrPhone", "SenderAddress", "RawMessage",
]

# sms_stat's MpesaType.label -> (direction, category). Direction mirrors
# MpesaType.isInflow/isOutflow in mpesa_transaction.dart; a type that's
# neither (Fuliza, Reversal, Other) is filed as "other" so it still shows
# up in totals without skewing in/out.
TYPE_MAP: dict[str, tuple[str, str]] = {
    "Received": ("in", "P2P In"),
    "Salary": ("in", "Salary"),
    "Deposit": ("in", "Deposit"),
    "Sent": ("out", "P2P Out"),
    "Paybill": ("out", "Paybill"),
    "Till / Buy Goods": ("out", "Till"),
    "Withdrawal": ("out", "Withdrawal"),
    "Bank transfer": ("out", "Bank Transfer"),
    "Airtime": ("out", "Airtime"),
    "Bundles": ("out", "Bundles"),
    "Fuliza": ("other", "Fuliza"),
    "Reversal": ("other", "Reversal"),
    "Other": ("other", "Uncategorized"),
}

# Every category a transaction can actually be re-filed under from the
# Finance screen -- the same set TYPE_MAP ever assigns, so re-categorizing
# never introduces a category sms_stat itself wouldn't recognize.
CATEGORIES = sorted({v[1] for v in TYPE_MAP.values()})


def _parse_amount(value: str) -> Optional[float]:
    value = (value or "").strip()
    if not value:
        return None
    try:
        return float(value)
    except ValueError:
        return None


def _parse_occurred_at(date_str: str, time_str: str) -> Optional[float]:
    date_str = (date_str or "").strip()
    if not date_str:
        return None
    time_str = (time_str or "").strip() or "00:00:00"
    try:
        dt = datetime.strptime(f"{date_str} {time_str}", "%Y-%m-%d %H:%M:%S")
        return dt.timestamp()
    except ValueError:
        return None


def import_csv(csv_text: str) -> dict:
    """Import an sms_stat CSV export. Returns
    {"imported": n, "skipped_duplicates": n, "skipped_invalid": n, "errors": [...]}.
    A row is a duplicate if its Code matches a transaction already stored
    (codes are the one thing M-Pesa guarantees is unique per transaction);
    rows with no Code are never deduplicated and always imported."""
    reader = csv.DictReader(io.StringIO(csv_text))
    missing = [col for col in CSV_HEADER if col not in (reader.fieldnames or [])]
    if missing:
        raise ValueError(f"CSV is missing expected column(s): {', '.join(missing)}")

    imported = skipped_duplicates = skipped_invalid = 0
    errors: list[str] = []

    with ENGINE.begin() as c:
        for i, row in enumerate(reader, start=2):  # row 1 is the header
            amount = _parse_amount(row.get("Amount", ""))
            if amount is None:
                skipped_invalid += 1
                errors.append(f"row {i}: unparseable Amount {row.get('Amount')!r}")
                continue

            code = (row.get("Code") or "").strip()
            if code:
                existing = c.execute(
                    text("SELECT 1 FROM finance_transactions WHERE mpesa_code=:code"),
                    {"code": code},
                ).first()
                if existing:
                    skipped_duplicates += 1
                    continue

            mpesa_type = (row.get("Type") or "").strip()
            direction, category = TYPE_MAP.get(mpesa_type, ("other", "Uncategorized"))

            c.execute(
                text("""INSERT INTO finance_transactions
                   (id, occurred_at, mpesa_type, counterparty, account_or_phone,
                    mpesa_code, amount_kes, fee_kes, balance_after_kes, direction,
                    category, source, sender_address, raw_sms, created_at)
                   VALUES
                   (:id, :occurred_at, :mpesa_type, :counterparty, :account_or_phone,
                    :mpesa_code, :amount_kes, :fee_kes, :balance_after_kes, :direction,
                    :category, :source, :sender_address, :raw_sms, :created_at)"""),
                {
                    "id": new_id("txn"),
                    "occurred_at": _parse_occurred_at(row.get("Date", ""), row.get("Time", "")),
                    "mpesa_type": mpesa_type,
                    "counterparty": (row.get("Counterparty") or "").strip(),
                    "account_or_phone": (row.get("AccountOrPhone") or "").strip(),
                    "mpesa_code": code,
                    "amount_kes": amount,
                    "fee_kes": _parse_amount(row.get("Fee", "")),
                    "balance_after_kes": _parse_amount(row.get("BalanceAfter", "")),
                    "direction": direction,
                    "category": category,
                    "source": "sms_stat",
                    "sender_address": (row.get("SenderAddress") or "").strip(),
                    "raw_sms": row.get("RawMessage") or "",
                    "created_at": now(),
                },
            )
            imported += 1

    log("finance", "import", "sms_stat_csv",
        f"imported={imported} duplicates={skipped_duplicates} invalid={skipped_invalid}")
    return {
        "imported": imported,
        "skipped_duplicates": skipped_duplicates,
        "skipped_invalid": skipped_invalid,
        "errors": errors,
    }


def list_transactions(
    direction: Optional[str] = None,
    category: Optional[str] = None,
    since: Optional[float] = None,
    until: Optional[float] = None,
    limit: int = 500,
) -> list[dict]:
    clauses, params = [], {"limit": limit}
    if direction:
        clauses.append("direction=:direction")
        params["direction"] = direction
    if category:
        clauses.append("category=:category")
        params["category"] = category
    if since is not None:
        clauses.append("occurred_at >= :since")
        params["since"] = since
    if until is not None:
        clauses.append("occurred_at <= :until")
        params["until"] = until
    where = f"WHERE {' AND '.join(clauses)}" if clauses else ""
    with ENGINE.connect() as c:
        result = c.execute(
            text(f"SELECT * FROM finance_transactions {where} ORDER BY created_at DESC LIMIT :limit"),
            params,
        )
        return _rows(result)


def get_transaction(txn_id: str) -> Optional[dict]:
    with ENGINE.connect() as c:
        return _row(c.execute(text("SELECT * FROM finance_transactions WHERE id=:id"), {"id": txn_id}))


def set_transaction_category(txn_id: str, category: str) -> Optional[dict]:
    with ENGINE.begin() as c:
        c.execute(
            text("UPDATE finance_transactions SET category=:category WHERE id=:id"),
            {"category": category, "id": txn_id},
        )
    log("finance", txn_id, "recategorized", category)
    return get_transaction(txn_id)


def summary(months: int = 6) -> dict:
    """Monthly in/out/net/fees for the last `months` months that have any
    transactions, plus an all-time category breakdown and totals — the
    numbers the Finance screen's stat cards and category bars need."""
    txns = list_transactions(limit=100_000)

    by_month: dict[str, dict] = {}
    by_category: dict[str, dict] = {}
    total_in = total_out = total_fees = 0.0

    for t in txns:
        if t["direction"] == "in":
            total_in += t["amount_kes"]
        elif t["direction"] == "out":
            total_out += t["amount_kes"]
        if t["fee_kes"]:
            total_fees += t["fee_kes"]

        if t["occurred_at"]:
            key = datetime.fromtimestamp(t["occurred_at"]).strftime("%Y-%m")
            m = by_month.setdefault(key, {"month": key, "in": 0.0, "out": 0.0, "fees": 0.0, "count": 0})
            if t["direction"] == "in":
                m["in"] += t["amount_kes"]
            elif t["direction"] == "out":
                m["out"] += t["amount_kes"]
            if t["fee_kes"]:
                m["fees"] += t["fee_kes"]
            m["count"] += 1

        cat = by_category.setdefault(t["category"], {"category": t["category"], "amount": 0.0, "count": 0})
        cat["amount"] += t["amount_kes"]
        cat["count"] += 1

    months_sorted = sorted(by_month.values(), key=lambda m: m["month"])[-months:]
    for m in months_sorted:
        m["net"] = m["in"] - m["out"]
    categories_sorted = sorted(by_category.values(), key=lambda c: -c["amount"])

    return {
        "total_in": round(total_in, 2),
        "total_out": round(total_out, 2),
        "net": round(total_in - total_out, 2),
        "total_fees": round(total_fees, 2),
        "transaction_count": len(txns),
        "monthly": months_sorted,
        "by_category": categories_sorted,
    }


def export_csv(direction: Optional[str] = None, category: Optional[str] = None) -> str:
    """Re-export stored transactions as CSV, same column order as sms_stat's
    own export, for the Finance screen's "CSV export" button."""
    txns = list_transactions(direction=direction, category=category, limit=100_000)
    buf = io.StringIO()
    writer = csv.writer(buf)
    writer.writerow(CSV_HEADER + ["Category", "Direction"])
    for t in txns:
        dt = datetime.fromtimestamp(t["occurred_at"]) if t["occurred_at"] else None
        writer.writerow([
            dt.strftime("%Y-%m-%d") if dt else "",
            dt.strftime("%H:%M:%S") if dt else "",
            t["mpesa_code"] or "",
            t["mpesa_type"] or "",
            f"{t['amount_kes']:.2f}",
            f"{t['fee_kes']:.2f}" if t["fee_kes"] else "",
            f"{t['balance_after_kes']:.2f}" if t["balance_after_kes"] else "",
            t["counterparty"] or "",
            t["account_or_phone"] or "",
            t["sender_address"] or "",
            (t["raw_sms"] or "").replace("\r", " ").replace("\n", " "),
            t["category"],
            t["direction"],
        ])
    return buf.getvalue()
