"""Build reproducible VPM (.zip) and Unity (.unitypackage) release artifacts for Screencast Keys."""
import argparse
import gzip
import hashlib
import io
import json
from pathlib import Path
import re
import tarfile
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
ASSET_ROOT = ROOT / "Assets" / "Nyades" / "Screencast Keys"
INSTALL_PREFIX = "Assets/Nyades/Screencast Keys"
FIXED_TIME = (2020, 1, 1, 0, 0, 0)
FIXED_MTIME = 1577836800


def parse_guid(meta_bytes: bytes, label: str) -> str:
    match = re.search(rb"^guid:\s*([0-9a-f]{32})\s*$", meta_bytes, re.M)
    if not match:
        raise ValueError(f"Missing or invalid Unity GUID in {label}")
    return match.group(1).decode("ascii")


def build_vpm_zip(files: dict[str, bytes]) -> bytes:
    buf = io.BytesIO()
    with ZipFile(buf, "w", compression=ZIP_DEFLATED, compresslevel=9) as zf:
        for rel_path, data in sorted(files.items()):
            info = ZipInfo(rel_path, FIXED_TIME)
            info.compress_type = ZIP_DEFLATED
            info.external_attr = 0o100644 << 16
            zf.writestr(info, data)
    return buf.getvalue()


def build_unitypackage(asset_files: dict[str, bytes], folder_metas: dict[str, bytes]) -> bytes:
    entries: dict[str, dict[str, bytes]] = {}

    for folder_path, meta_bytes in sorted(folder_metas.items()):
        guid = parse_guid(meta_bytes, folder_path + ".meta")
        entries[guid] = {
            "pathname": folder_path.encode("utf-8"),
            "asset.meta": meta_bytes,
        }

    for rel_path, data in sorted(asset_files.items()):
        if rel_path.endswith(".meta"):
            continue
        meta_key = rel_path + ".meta"
        if meta_key not in asset_files:
            raise ValueError(f"Missing .meta file for {rel_path}")
        meta_bytes = asset_files[meta_key]
        guid = parse_guid(meta_bytes, meta_key)
        if guid in entries:
            raise ValueError(f"Duplicate GUID {guid} for {rel_path}")
        entries[guid] = {
            "pathname": f"{INSTALL_PREFIX}/{rel_path}".encode("utf-8"),
            "asset": data,
            "asset.meta": meta_bytes,
        }

    tar_buf = io.BytesIO()
    with tarfile.open(fileobj=tar_buf, mode="w", format=tarfile.USTAR_FORMAT) as tf:
        for guid in sorted(entries):
            for name, payload in sorted(entries[guid].items()):
                info = tarfile.TarInfo(name=f"{guid}/{name}")
                info.size = len(payload)
                info.mtime = FIXED_MTIME
                info.mode = 0o644
                tf.addfile(info, io.BytesIO(payload))

    gz_buf = io.BytesIO()
    with gzip.GzipFile(filename="", mode="wb", fileobj=gz_buf, mtime=0) as gz:
        gz.write(tar_buf.getvalue())
    return gz_buf.getvalue()


def main() -> None:
    parser = argparse.ArgumentParser(description="Build Screencast Keys VPM and UnityPackage releases.")
    parser.add_argument("--version", help="Override version in package.json (major.minor.patch)")
    parser.add_argument("--out", default="dist", help="Output directory (default: dist)")
    args = parser.parse_args()

    manifest = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
    version = args.version or manifest["version"]
    if not re.fullmatch(r"(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)", version):
        raise ValueError(f"Invalid SemVer version: {version}")
    manifest["version"] = version
    package_name = manifest["name"]

    # Validate legacyFolders GUID matches Assets/Nyades/Screencast Keys.meta
    root_folder_meta = (ASSET_ROOT.parent / "Screencast Keys.meta").read_bytes()
    root_folder_guid = parse_guid(root_folder_meta, "Assets/Nyades/Screencast Keys.meta")
    legacy_guid = manifest.get("legacyFolders", {}).get(INSTALL_PREFIX)
    if legacy_guid != root_folder_guid:
        raise ValueError(f"legacyFolders GUID {legacy_guid} != {root_folder_guid}")

    # Collect all Editor files and folder metas
    vpm_files: dict[str, bytes] = {}
    asset_files: dict[str, bytes] = {}
    folder_metas: dict[str, bytes] = {INSTALL_PREFIX: root_folder_meta}
    guids_seen: set[str] = {root_folder_guid}

    manifest_bytes = (json.dumps(manifest, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    vpm_files["package.json"] = manifest_bytes
    vpm_files["package.json.meta"] = (ROOT / "package.json.meta").read_bytes()
    vpm_files["README.md"] = (ROOT / "README.md").read_bytes()
    vpm_files["README.md.meta"] = (ROOT / "README.md.meta").read_bytes()
    vpm_files["Editor.meta"] = (ASSET_ROOT / "Editor.meta").read_bytes()
    folder_metas[f"{INSTALL_PREFIX}/Editor"] = vpm_files["Editor.meta"]

    for key in ("package.json.meta", "README.md.meta", "Editor.meta"):
        g = parse_guid(vpm_files[key], key)
        if g in guids_seen:
            raise ValueError(f"Duplicate GUID {g} in {key}")
        guids_seen.add(g)

    editor_dir = ASSET_ROOT / "Editor"
    for path in sorted(editor_dir.rglob("*")):
        rel = path.relative_to(ASSET_ROOT).as_posix()
        if path.is_dir():
            meta_file = path.with_name(path.name + ".meta")
            if not meta_file.is_file():
                raise ValueError(f"Missing folder meta: {meta_file}")
            meta_bytes = meta_file.read_bytes()
            folder_metas[f"{INSTALL_PREFIX}/{rel}"] = meta_bytes
            vpm_files[f"{rel}.meta"] = meta_bytes
            continue
        if path.name.endswith(".meta"):
            target = path.with_name(path.name[:-5])
            if target.is_dir():
                continue  # Handled above
            if not target.is_file():
                raise ValueError(f"Orphan meta file: {rel}")
            meta_bytes = path.read_bytes()
            g = parse_guid(meta_bytes, rel)
            if g in guids_seen:
                raise ValueError(f"Duplicate GUID {g} in {rel}")
            guids_seen.add(g)
            vpm_files[rel] = meta_bytes
            asset_files[rel] = meta_bytes
        else:
            if not path.with_name(path.name + ".meta").is_file():
                raise ValueError(f"Missing .meta for {rel}")
            data = path.read_bytes()
            vpm_files[rel] = data
            asset_files[rel] = data

    # Verify all texture GUIDs referenced by ScreencastKeys.cs exist in the package
    cs_text = vpm_files["Editor/ScreencastKeys.cs"].decode("utf-8")
    referenced_guids = set(re.findall(r'Load\("([0-9a-f]{32})"\)', cs_text))
    missing = referenced_guids - guids_seen
    if missing:
        raise ValueError(f"ScreencastKeys.cs references missing GUIDs: {missing}")
    if "Editor/Nyades.ScreencastKeys.Editor.asmdef" not in vpm_files:
        raise ValueError("Missing Editor assembly definition (.asmdef)")

    out_dir = ROOT / args.out
    out_dir.mkdir(parents=True, exist_ok=True)

    zip_name = f"{package_name}-{version}.zip"
    unitypkg_name = f"ScreencastKeys-v{version}.unitypackage"
    zip_data = build_vpm_zip(vpm_files)
    unitypkg_data = build_unitypackage(asset_files, folder_metas)

    (out_dir / zip_name).write_bytes(zip_data)
    (out_dir / unitypkg_name).write_bytes(unitypkg_data)
    (out_dir / "package.json").write_bytes(manifest_bytes)

    sums = []
    for fname in sorted((zip_name, unitypkg_name, "package.json")):
        digest = hashlib.sha256((out_dir / fname).read_bytes()).hexdigest()
        sums.append(f"{digest}  {fname}")
    (out_dir / "SHA256SUMS.txt").write_text("\n".join(sums) + "\n", encoding="utf-8")

    print(f"Built {zip_name} ({len(zip_data)} bytes)")
    print(f"Built {unitypkg_name} ({len(unitypkg_data)} bytes)")
    print("\n".join(sums))


if __name__ == "__main__":
    main()
