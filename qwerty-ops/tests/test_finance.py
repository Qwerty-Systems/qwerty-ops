import os
import tempfile

tmp = tempfile.mkdtemp()
os.environ["QWERTYOPS_HOME"] = tmp

from app import finance  # noqa: E402
from app import models  # noqa: E402

models.init_db()

SAMPLE_CSV = """Date,Time,Code,Type,Amount,Fee,BalanceAfter,Counterparty,AccountOrPhone,SenderAddress,RawMessage
2026-11-01,09:15:00,TBI8XYZQ1,Received,5000.00,,15230.50,John Mwangi,,MPESA,Raw sms 1
2026-11-03,14:02:10,TBI8XYZQ2,Paybill,1200.00,22.00,14008.50,Kenya Power,888880,MPESA,Raw sms 2
2026-11-05,08:30:00,TBI8XYZQ3,Sent,500.00,11.00,13497.50,Jane Wanjiru,,MPESA,Raw sms 3
2026-12-01,10:00:00,TBI8XYZQ4,Airtime,100.00,,13397.50,Safaricom,,MPESA,Raw sms 4
"""


def test_import_csv_parses_and_categorizes():
    result = finance.import_csv(SAMPLE_CSV)
    assert result["imported"] == 4
    assert result["skipped_duplicates"] == 0
    assert result["skipped_invalid"] == 0

    txns = finance.list_transactions(limit=100)
    by_code = {t["mpesa_code"]: t for t in txns}
    assert by_code["TBI8XYZQ1"]["direction"] == "in"
    assert by_code["TBI8XYZQ1"]["category"] == "P2P In"
    assert by_code["TBI8XYZQ2"]["direction"] == "out"
    assert by_code["TBI8XYZQ2"]["category"] == "Paybill"
    assert by_code["TBI8XYZQ2"]["fee_kes"] == 22.0


def test_reimport_same_csv_is_a_noop():
    before = len(finance.list_transactions(limit=1000))
    result = finance.import_csv(SAMPLE_CSV)
    assert result["imported"] == 0
    assert result["skipped_duplicates"] == 4
    after = len(finance.list_transactions(limit=1000))
    assert after == before


def test_import_rejects_csv_missing_columns():
    try:
        finance.import_csv("Date,Time,Code\n2026-01-01,10:00:00,ABC\n")
        assert False, "expected ValueError"
    except ValueError:
        pass


def test_import_skips_invalid_amount_row():
    csv_text = (
        "Date,Time,Code,Type,Amount,Fee,BalanceAfter,Counterparty,"
        "AccountOrPhone,SenderAddress,RawMessage\n"
        "2026-11-10,09:00:00,TBI8BAD01,Received,not-a-number,,,,,MPESA,bad row\n"
    )
    result = finance.import_csv(csv_text)
    assert result["imported"] == 0
    assert result["skipped_invalid"] == 1
    assert "row 2" in result["errors"][0]


def test_summary_totals_and_categories():
    s = finance.summary(months=6)
    assert s["total_in"] == 5000.0
    assert s["total_out"] == 1200.0 + 500.0 + 100.0
    assert s["net"] == s["total_in"] - s["total_out"]
    cat_names = {c["category"] for c in s["by_category"]}
    assert {"P2P In", "Paybill", "P2P Out", "Airtime"} <= cat_names

    months = {m["month"] for m in s["monthly"]}
    assert "2026-11" in months and "2026-12" in months


def test_set_transaction_category_overrides():
    txns = finance.list_transactions(category="Airtime", limit=10)
    assert txns, "expected the Airtime transaction from the sample CSV"
    txn_id = txns[0]["id"]
    updated = finance.set_transaction_category(txn_id, "Business Expense")
    assert updated["category"] == "Business Expense"
    assert finance.get_transaction(txn_id)["category"] == "Business Expense"


def test_export_csv_round_trips_header_and_rows():
    out = finance.export_csv()
    lines = out.strip().splitlines()
    assert lines[0].startswith("Date,Time,Code,Type,Amount")
    assert len(lines) == 1 + len(finance.list_transactions(limit=1000))
