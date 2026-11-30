"""Writes a small Parquet file with the kinds of columns the viewer shows (numbers, text, a timestamp, a decimal, a list, a struct and a map),
for trying the viewer and for the smoke test of its Windows build in CI.

  python build/gui-sample.py sample.parquet [rows]

It needs pyarrow (pip install pyarrow).
"""
import datetime
import decimal
import sys

import pyarrow as pa
import pyarrow.parquet as pq

path = sys.argv[1] if len(sys.argv) > 1 else "sample.parquet"
rows = int(sys.argv[2]) if len(sys.argv) > 2 else 20000

table = pa.table(
    {
        "id": pa.array(range(rows), pa.int64()),
        "name": pa.array([None if i % 11 == 0 else f"user-{i}" for i in range(rows)]),
        "score": pa.array([i / 3 for i in range(rows)]),
        "created": pa.array([datetime.datetime(2020, 1, 1) + datetime.timedelta(seconds=i * 37) for i in range(rows)], pa.timestamp("ms")),
        "price": pa.array([decimal.Decimal(i) / 100 for i in range(rows)], pa.decimal128(12, 2)),
        "tags": pa.array([[f"t{i % 5}", f"t{i % 7}"] if i % 3 else None for i in range(rows)], pa.list_(pa.string())),
        "address": pa.array(
            [None if i % 6 == 0 else {"city": f"city-{i % 10}", "zip": 10000 + i} for i in range(rows)],
            pa.struct([("city", pa.string()), ("zip", pa.int32())]),
        ),
        "props": pa.array([None if i % 4 == 0 else [("a", i), ("b", i * 2)] for i in range(rows)], pa.map_(pa.string(), pa.int64())),
        "flag": pa.array([i % 2 == 0 for i in range(rows)]),
    }
)
pq.write_table(table, path, row_group_size=max(1, rows // 4), compression="zstd")
print(f"wrote {path}: {rows} rows")
