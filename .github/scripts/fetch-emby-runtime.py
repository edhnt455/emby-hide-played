#!/usr/bin/env python3
"""Fetch required Emby 4.10.2.0 assemblies from the official release archive via HTTP Range."""

import argparse
import os
import struct
import sys
import time
import urllib.error
import urllib.request
import zlib

DEFAULT_ARCHIVE_URL = (
    "https://github.com/MediaBrowser/Emby.Releases/releases/download/"
    "4.10.2.0/embyserver-osx-arm64-4.10.2.0.zip"
)

TARGETS = {
    "osx-arm64/EmbyServer.app/Contents/MacOS/Emby.Web.GenericEdit.dll": "Emby.Web.GenericEdit.dll",
    "osx-arm64/EmbyServer.app/Contents/MacOS/MediaBrowser.Common.dll": "MediaBrowser.Common.dll",
    "osx-arm64/EmbyServer.app/Contents/MacOS/MediaBrowser.Controller.dll": "MediaBrowser.Controller.dll",
    "osx-arm64/EmbyServer.app/Contents/MacOS/MediaBrowser.Model.dll": "MediaBrowser.Model.dll",
    "osx-arm64/EmbyServer.app/Contents/MacOS/plugins/NfoMetadata.dll": "plugins/NfoMetadata.dll",
}

USER_AGENT = "emby-hide-played-ci/1.0"


def request_with_retry(url: str, method: str = "GET", headers: dict | None = None, attempts: int = 3) -> tuple[bytes, dict]:
    req_headers = {"User-Agent": USER_AGENT}
    if headers:
        req_headers.update(headers)

    last_error: Exception | None = None
    for attempt in range(1, attempts + 1):
        try:
            req = urllib.request.Request(url, method=method, headers=req_headers)
            with urllib.request.urlopen(req, timeout=60) as resp:
                return resp.read(), dict(resp.headers.items())
        except (urllib.error.URLError, TimeoutError, OSError) as exc:
            last_error = exc
            if attempt < attempts:
                time.sleep(2 ** (attempt - 1))
    raise RuntimeError(f"HTTP request failed after {attempts} attempts for {url}: {last_error}")


def get_remote_size(url: str) -> int:
    try:
        _, headers = request_with_retry(url, method="HEAD")
        for key, value in headers.items():
            if key.lower() == "content-length":
                return int(value)
    except Exception:
        pass

    _, headers = request_with_retry(url, headers={"Range": "bytes=0-0"})
    for key, value in headers.items():
        if key.lower() == "content-range" and "/" in value:
            return int(value.rsplit("/", 1)[1])
    raise RuntimeError(f"Unable to determine archive size for {url}")


def fetch_range(url: str, start: int, end: int) -> bytes:
    data, _ = request_with_retry(url, headers={"Range": f"bytes={start}-{end}"})
    expected = end - start + 1
    if len(data) != expected:
        raise RuntimeError(f"Unexpected range length for bytes={start}-{end}: got {len(data)}, expected {expected}")
    return data


def find_eocd(tail: bytes) -> int:
    search_end = len(tail)
    while True:
        idx = tail.rfind(b"PK\x05\x06", 0, search_end)
        if idx < 0:
            raise RuntimeError("ZIP End of Central Directory signature not found")
        if idx + 22 <= len(tail):
            comment_len = struct.unpack_from("<H", tail, idx + 20)[0]
            if idx + 22 + comment_len == len(tail):
                return idx
        search_end = idx


def all_present(output_dir: str) -> bool:
    for rel_path in TARGETS.values():
        full_path = os.path.join(output_dir, rel_path)
        if not os.path.isfile(full_path) or os.path.getsize(full_path) == 0:
            return False
    return True


def extract_targets(url: str, output_dir: str) -> None:
    if all_present(output_dir):
        print(f"Emby runtime assemblies already present in {output_dir}")
        return

    archive_size = get_remote_size(url)
    tail_size = min(archive_size, 524288)
    tail_start = archive_size - tail_size
    tail = fetch_range(url, tail_start, archive_size - 1)

    eocd_idx = find_eocd(tail)
    cd_size, cd_offset = struct.unpack_from("<II", tail, eocd_idx + 12)
    if cd_size == 0xFFFFFFFF or cd_offset == 0xFFFFFFFF:
        raise RuntimeError("ZIP64 archives are not supported by range fetcher")

    if cd_offset >= tail_start and (cd_offset - tail_start + cd_size) <= len(tail):
        offset_in_tail = cd_offset - tail_start
        cd = tail[offset_in_tail : offset_in_tail + cd_size]
    else:
        cd = fetch_range(url, cd_offset, cd_offset + cd_size - 1)

    entries: dict[str, tuple[int, int, int, int, int]] = {}
    pos = 0
    while pos < len(cd):
        if cd[pos : pos + 4] != b"PK\x01\x02":
            raise RuntimeError(f"Invalid ZIP central directory signature at offset {pos}")
        method = struct.unpack_from("<H", cd, pos + 10)[0]
        crc, comp_size, uncomp_size, name_len, extra_len, comment_len = struct.unpack_from("<IIIHHH", cd, pos + 16)
        local_offset = struct.unpack_from("<I", cd, pos + 42)[0]
        name = cd[pos + 46 : pos + 46 + name_len].decode("utf-8", "replace")
        if name in TARGETS:
            entries[name] = (method, crc, comp_size, uncomp_size, local_offset)
        pos += 46 + name_len + extra_len + comment_len

    missing = [name for name in TARGETS if name not in entries]
    if missing:
        raise RuntimeError(f"Missing expected assemblies in Emby archive: {missing}")

    os.makedirs(output_dir, exist_ok=True)
    for archive_name, rel_path in TARGETS.items():
        method, crc, comp_size, uncomp_size, local_offset = entries[archive_name]
        header_guess = 30 + len(archive_name.encode("utf-8")) + 512
        chunk_end = min(archive_size - 1, local_offset + header_guess + comp_size - 1)
        chunk = fetch_range(url, local_offset, chunk_end)
        if chunk[:4] != b"PK\x03\x04":
            raise RuntimeError(f"Invalid local file header for {archive_name}")

        local_name_len, local_extra_len = struct.unpack_from("<HH", chunk, 26)
        data_offset = 30 + local_name_len + local_extra_len
        if len(chunk) < data_offset + comp_size:
            extra_needed_start = local_offset + len(chunk)
            extra_needed_end = local_offset + data_offset + comp_size - 1
            chunk += fetch_range(url, extra_needed_start, extra_needed_end)

        compressed = chunk[data_offset : data_offset + comp_size]
        if method == 0:
            payload = compressed
        elif method == 8:
            payload = zlib.decompress(compressed, -zlib.MAX_WBITS)
        else:
            raise RuntimeError(f"Unsupported ZIP compression method {method} for {archive_name}")

        actual_crc = zlib.crc32(payload) & 0xFFFFFFFF
        if len(payload) != uncomp_size or actual_crc != crc:
            raise RuntimeError(
                f"CRC/size mismatch for {archive_name}: "
                f"crc={actual_crc:#010x}/{crc:#010x}, size={len(payload)}/{uncomp_size}"
            )

        dest_path = os.path.join(output_dir, rel_path)
        os.makedirs(os.path.dirname(dest_path), exist_ok=True)
        tmp_path = dest_path + ".tmp"
        with open(tmp_path, "wb") as fh:
            fh.write(payload)
        os.replace(tmp_path, dest_path)
        print(f"Extracted {rel_path} ({len(payload)} bytes, crc={actual_crc:#010x})")


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch Emby 4.10.2.0 runtime DLLs")
    parser.add_argument("output_dir", help="Directory to store extracted Emby assemblies")
    parser.add_argument("--url", default=DEFAULT_ARCHIVE_URL, help="Emby release ZIP URL")
    args = parser.parse_args()

    extract_targets(args.url, os.path.abspath(args.output_dir))
    return 0


if __name__ == "__main__":
    sys.exit(main())
