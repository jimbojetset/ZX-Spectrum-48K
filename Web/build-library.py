"""Build the searchable 48K tape catalogue from ZXDB metadata (ODbL 1.0)."""

import csv
import hashlib
import io
import json
import sys
import urllib.request
import zipfile
from collections import defaultdict
from pathlib import Path


revision = "6987b5637d342028b4b3eaed216768a8dba99972"
checksum = "7a63d8665a080e47b3a82c796637fcb49b200b667f51abc5a84fbef71f74ef7c"


def rows():
    if len(sys.argv) > 1:
        data = Path(sys.argv[1]).read_bytes()
    else:
        url = f"https://raw.githubusercontent.com/zxdb/ZXDB/{revision}/ZXDB_mysql.sql.zip"
        with urllib.request.urlopen(url, timeout=90) as response:
            data = response.read()
    if hashlib.sha256(data).hexdigest() != checksum:
        raise ValueError("Unexpected ZXDB archive checksum")

    # The pinned HeidiSQL dump has one tuple per line, with MySQL backslash escapes.
    with zipfile.ZipFile(io.BytesIO(data)) as archive, archive.open("ZXDB_mysql.sql") as sql:
        table = None
        for line in io.TextIOWrapper(sql, encoding="utf-8"):
            if line.startswith("INSERT INTO "):
                table = line.split("`")[1]
            elif table in {"entries", "downloads", "labels", "publishers", "releases"} and line.startswith("\t("):
                yield table, next(csv.reader([line.strip()[1:-2]], quotechar="'", escapechar="\\", skipinitialspace=True))


titles, labels, publishers, years, covers = {}, {}, {}, {}, {}
tapes = defaultdict(list)
# ZXDB machine IDs for 16K, 16K/48K, 48K and dual 48K/128K releases.
compatible = {"1", "2", "3", "4"}
for table, row in rows():
    key = row[0]
    if table == "entries":
        if (row[7] == "A" and row[2] == "0" and row[3] in compatible
                and row[5] != "NULL" and 1 <= int(row[5]) <= 33):
            titles[key] = row[1]
    elif table == "labels":
        labels[key] = row[1]
    elif table == "publishers" and row[1] == "0" and row[3] == "1":
        publishers[key] = row[2]
    elif table == "releases" and row[1] == "0" and row[2] != "NULL":
        years[key] = row[2]
    elif table == "downloads":
        game, release, path = row[1:4]
        if row[7] == "5" and release == "0" and path.startswith(("/pub/", "/zxdb/")):
            covers.setdefault(game, path)
        # Only /pub/ paths exist in the original World of Spectrum mirror.
        if (row[7] != "8" or row[10] != "0" or row[12] not in compatible | {"NULL"}
                or not path.startswith("/pub/sinclair/games/") or "128" in path.split("/")[-1]
                or not path.lower().endswith((".tap.zip", ".tzx.zip", ".tap", ".tzx"))):
            continue
        rank = (row[12] != "3", int(release), ".tap" not in path.lower(), row[9] != "en", "(" in path)
        tapes[game].append((rank, path.removeprefix("/pub/sinclair/games/")))


games = []
for key in sorted(titles.keys() & tapes.keys(), key=lambda k: (titles[k].casefold(), int(k))):
    games.append(dict(id=int(key), title=titles[key], year=years.get(key, ""),
                      publisher=labels.get(publishers.get(key), ""), cover=covers.get(key, ""),
                      tapes=[path for _, path in sorted(tapes[key])[:2]]))

if not any(g["id"] == 4965 and g["tapes"][0] == "s/S.T.U.N.Runner48.tap.zip" for g in games):
    raise ValueError("Expected the dedicated 48K tape for S.T.U.N. Runner")

output = Path(__file__).parent / "wwwroot/games.json"
with output.open("w", encoding="utf-8") as file:
    file.write("[\n")
    file.write(",\n".join(json.dumps(g, ensure_ascii=False, separators=(",", ":")) for g in games))
    file.write("\n]\n")
print(f"Wrote {len(games)} games to {output}")
