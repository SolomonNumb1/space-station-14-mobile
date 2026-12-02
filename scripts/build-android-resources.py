import hashlib
import os
from pathlib import Path
import sys
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


root = Path(__file__).resolve().parents[1]
content = root / "space-station-14"
destination = Path(sys.argv[1])
files = {}
for source in (content / "RobustToolbox" / "Resources", content / "Resources"):
    for path in source.rglob("*"):
        relative = path.relative_to(source)
        if path.is_file() and all(not part.startswith(".") for part in relative.parts):
            files[relative.as_posix()] = path

for required in ("Prototypes/game_presets.yml", "Maps/test-map.yml", "manifest.yml"):
    if required not in files:
        raise SystemExit(f"Resource pack is missing {required}")

entries = sorted(files.items())
fingerprint = hashlib.sha256(Path(__file__).read_bytes())
for name, path in entries:
    stat = path.stat()
    fingerprint.update(f"{name}\0{stat.st_size}\0{stat.st_mtime_ns}\n".encode())

stamp = destination.with_suffix(".stamp")
identity = fingerprint.hexdigest()
if destination.exists() and stamp.exists() and stamp.read_text() == identity:
    raise SystemExit()

destination.parent.mkdir(parents=True, exist_ok=True)
temporary = destination.with_suffix(".tmp")
with ZipFile(temporary, "w", ZIP_DEFLATED, compresslevel=3) as archive:
    for name, path in entries:
        info = ZipInfo(name)
        archive.writestr(info, path.read_bytes(), compress_type=ZIP_DEFLATED, compresslevel=3)
os.replace(temporary, destination)
stamp.write_text(identity)
print(f"Packed {len(entries)} Android resources ({destination.stat().st_size:,} bytes)")
