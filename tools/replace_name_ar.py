from pathlib import Path
import subprocess

OLD = b"name" + b"_ar"
NEW = b"name"

patterns = (
    (OLD, NEW),
    (OLD.decode("ascii").encode("utf-16-le"), NEW.decode("ascii").encode("utf-16-le")),
    (OLD.decode("ascii").encode("utf-16-be"), NEW.decode("ascii").encode("utf-16-be")),
)

tracked = subprocess.check_output(
    ["git", "ls-files", "-z"],
    text=False
).split(b"\0")

changed_files = 0
total_replacements = 0

for raw_path in tracked:
    if not raw_path:
        continue
    path = Path(raw_path.decode("utf-8", errors="surrogateescape"))
    if not path.is_file():
        continue

    original = path.read_bytes()
    updated = original
    count = 0

    for old, new in patterns:
        found = updated.count(old)
        if found:
            updated = updated.replace(old, new)
            count += found

    if count:
        path.write_bytes(updated)
        changed_files += 1
        total_replacements += count
        print(f"UPDATED {path}: {count}")

print(f"FILES_CHANGED={changed_files}")
print(f"REPLACEMENTS={total_replacements}")
