import hashlib
import os
from pathlib import Path
import sys
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


root = Path(__file__).resolve().parents[1]
env_bin = os.environ.get("SS14_ACZ_CLIENT_BIN")
clean_work_bin = root.parent / "release-1.4.1-work" / "clean-acz-src" / "bin" / "Content.Client"
if env_bin:
    bin_dir = Path(env_bin)
elif (clean_work_bin / "Content.Client.dll").is_file():
    bin_dir = clean_work_bin
else:
    bin_dir = root / "space-station-14" / "bin" / "Content.Client"
destination = Path(sys.argv[1])
required = ("Content.Shared.Database.dll", "Content.Shared.dll", "Content.Client.dll")

files = {}
for name in required:
    path = bin_dir / name
    if not path.is_file():
        raise SystemExit(f"Missing built client assembly: {path}")
    files[name] = path

fingerprint = hashlib.sha256(Path(__file__).read_bytes())
for name, path in sorted(files.items()):
    stat = path.stat()
    fingerprint.update(f"{name}\0{stat.st_size}\0{stat.st_mtime_ns}\n".encode())

stamp = destination.with_suffix(".stamp")
identity = fingerprint.hexdigest()
if destination.exists() and stamp.exists() and stamp.read_text() == identity:
    raise SystemExit()

destination.parent.mkdir(parents=True, exist_ok=True)
temporary = destination.with_suffix(".tmp")
with ZipFile(temporary, "w", ZIP_DEFLATED, compresslevel=5) as archive:
    for name, path in sorted(files.items()):
        archive.writestr(ZipInfo(name), path.read_bytes(), compress_type=ZIP_DEFLATED, compresslevel=5)
os.replace(temporary, destination)
stamp.write_text(identity)
print(f"Packed {len(files)} client assemblies ({destination.stat().st_size:,} bytes)")
