"""Project Sekai format parsers & codecs driven by config and generated definitions."""

from __future__ import annotations

import hashlib
import mmap
import struct
from pathlib import Path
from typing import Any, BinaryIO

import msgpack
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

from generated.pjsekai_types import (
    AssetBundleElement,
    AssetBundleInfo,
    BundleCryptConstants,
    MasterDataConstants,
)
from src.core.config import GameConfig, load_game_config
from src.core.errors import AssetParseError


def md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def resolve_store_relpath(bundle_name: str, cfg: GameConfig) -> tuple[str, str]:
    prefix_n = int(cfg.raw["formats"]["bundle_container"]["addressing"]["folder_prefix_chars"])
    dirname = bundle_name.rsplit("/", 1)[0] if "/" in bundle_name else ""
    return md5_hex(dirname)[:prefix_n], md5_hex(bundle_name)


def resolve_store_file(bundle_name: str, cfg: GameConfig, *, store_root: Path | None = None) -> Path:
    folder, fname = resolve_store_relpath(bundle_name, cfg)
    root = store_root or cfg.store_root
    if "/" not in bundle_name:
        flat = root / fname
        nested = root / folder / fname
        if flat.is_file() or not nested.is_file():
            return flat
        return nested
    return root / folder / fname


class BundleContainerCodec:
    """Decrypts, encrypts, streams, and validates Project Sekai AssetBundle containers."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()
        bc = self.cfg.raw["formats"]["bundle_container"]
        self.header_size = int(BundleCryptConstants.CRYPT_HEADER_SIZE)
        self.flag_inverse_on = int(BundleCryptConstants.CRYPT_INVERSE_BIT_ON)
        self.flag_inverse_off = int(BundleCryptConstants.CRYPT_INVERSE_BIT_OFF)
        self.protected_bytes = int(BundleCryptConstants.CRYPT_BUFFER_SIZE)
        self.group_size = int(bc["xor_group_size"])
        self.group_active = int(bc["xor_group_active"])
        self.xor_mask = int(bc["xor_mask"])
        magic_ascii = str(bc["inner_magic_ascii"]).encode("ascii")
        self.inner_magic = magic_ascii + (b"\x00" if bc.get("inner_magic_nul") else b"")

    def _invert_inplace(self, buf: bytearray, count: int | None = None) -> None:
        limit = min(self.protected_bytes, len(buf) if count is None else min(count, len(buf)))
        for idx in range(limit):
            if (idx % self.group_size) < self.group_active:
                buf[idx] ^= self.xor_mask

    def decrypt_bytes(self, raw: bytes | memoryview, *, source: str | Path = "<memory>") -> bytes:
        mv = memoryview(raw)
        if bytes(mv[: len(self.inner_magic)]) == self.inner_magic:
            return bytes(mv)
        if len(mv) <= self.header_size:
            raise AssetParseError(
                "BundleContainer.size",
                file=source,
                offset=0,
                expected=f">{self.header_size}",
                actual=len(mv),
            )
        flags = struct.unpack_from("<I", mv, 0)[0]
        if flags not in (self.flag_inverse_on, self.flag_inverse_off):
            raise AssetParseError(
                "BundleContainer.crypt_flags",
                file=source,
                offset=0,
                expected=(self.flag_inverse_on, self.flag_inverse_off),
                actual=flags,
            )
        head_len = min(self.protected_bytes, len(mv) - self.header_size)
        head = bytearray(mv[self.header_size : self.header_size + head_len])
        if flags == self.flag_inverse_on:
            self._invert_inplace(head, head_len)
        if not bytes(head[: len(self.inner_magic)]).startswith(self.inner_magic):
            raise AssetParseError(
                "BundleContainer.inner_magic",
                file=source,
                offset=self.header_size,
                expected=self.inner_magic,
                actual=bytes(head[: len(self.inner_magic)]),
            )
        if len(mv) - self.header_size <= head_len:
            return bytes(head)
        out = bytearray(len(mv) - self.header_size)
        out[:head_len] = head
        out[head_len:] = mv[self.header_size + head_len :]
        return bytes(out)

    def encrypt_bytes(self, payload: bytes, *, obfuscate: bool = True) -> bytes:
        if not payload.startswith(self.inner_magic):
            raise AssetParseError(
                "BundleContainer.encrypt_magic",
                offset=0,
                expected=self.inner_magic,
                actual=payload[: len(self.inner_magic)],
            )
        flag = self.flag_inverse_on if obfuscate else self.flag_inverse_off
        out = bytearray(self.header_size + len(payload))
        struct.pack_into("<I", out, 0, flag)
        out[self.header_size :] = payload
        if obfuscate:
            head = bytearray(payload[: self.protected_bytes])
            self._invert_inplace(head)
            out[self.header_size : self.header_size + len(head)] = head
        return bytes(out)

    def stream_decrypt_file(self, path: Path, out_stream: BinaryIO, chunk_size: int | None = None) -> int:
        """Stream-decrypt a large bundle using chunked/mmap reads without loading whole file at once."""
        csize = chunk_size or int(self.cfg.raw["cache"]["stream_chunk_bytes"])
        if not path.is_file():
            raise FileNotFoundError(f"Bundle file not found: {path}")
        size = path.stat().st_size
        if size <= self.header_size:
            raise AssetParseError("BundleContainer.size", file=path, offset=0, expected=f">{self.header_size}", actual=size)
        written = 0
        with path.open("rb") as fh, mmap.mmap(fh.fileno(), 0, access=mmap.ACCESS_READ) as mm:
            raw_prefix = bytes(mm[: self.header_size + min(self.protected_bytes, size - self.header_size)])
            if raw_prefix.startswith(self.inner_magic):
                pos = 0
            else:
                flags = struct.unpack_from("<I", raw_prefix, 0)[0]
                if flags not in (self.flag_inverse_on, self.flag_inverse_off):
                    raise AssetParseError(
                        "BundleContainer.crypt_flags",
                        file=path,
                        offset=0,
                        expected=(self.flag_inverse_on, self.flag_inverse_off),
                        actual=flags,
                    )
                head = bytearray(raw_prefix[self.header_size :])
                if flags == self.flag_inverse_on:
                    self._invert_inplace(head)
                if not bytes(head[: len(self.inner_magic)]).startswith(self.inner_magic):
                    raise AssetParseError(
                        "BundleContainer.inner_magic",
                        file=path,
                        offset=self.header_size,
                        expected=self.inner_magic,
                        actual=bytes(head[: len(self.inner_magic)]),
                    )
                out_stream.write(head)
                written += len(head)
                pos = self.header_size + len(head)

            while pos < size:
                end = min(size, pos + csize)
                out_stream.write(mm[pos:end])
                written += end - pos
                pos = end
        return written

    def parse_unityfs_header(self, payload: bytes | memoryview, *, source: str | Path = "<memory>") -> dict[str, Any]:
        mv = memoryview(payload)
        mlen = len(self.inner_magic)
        if len(mv) < mlen + 24 or bytes(mv[:mlen]) != self.inner_magic:
            raise AssetParseError(
                "UnityFS.magic",
                file=source,
                offset=0,
                expected=self.inner_magic,
                actual=bytes(mv[:mlen]),
            )
        raw_head = bytes(mv[: min(256, len(mv))])
        pos = mlen
        version = struct.unpack_from(">I", raw_head, pos)[0]
        if version not in (6, 7, 8):
            raise AssetParseError("UnityFS.version", file=source, offset=pos, expected="6..8", actual=version)
        pos += 4

        def read_cstr(cur: int) -> tuple[str, int]:
            nul = raw_head.find(0, cur)
            if nul < 0:
                raise AssetParseError("UnityFS.cstring", file=source, offset=cur, expected="NUL terminator", actual="EOF")
            return raw_head[cur:nul].decode("utf-8", "strict"), nul + 1

        unity_version, pos = read_cstr(pos)
        unity_revision, pos = read_cstr(pos)
        if pos + 20 > len(raw_head):
            raise AssetParseError("UnityFS.header_bounds", file=source, offset=pos, expected=">=20 bytes remaining", actual=len(raw_head) - pos)
        archive_size = struct.unpack_from(">q", raw_head, pos)[0]
        pos += 8
        comp_size, uncomp_size, flags = struct.unpack_from(">III", raw_head, pos)
        pos += 12
        if archive_size <= 0 or archive_size != len(mv):
            raise AssetParseError("UnityFS.archive_size", file=source, offset=pos - 20, expected=len(mv), actual=archive_size)
        if comp_size == 0 or uncomp_size == 0:
            raise AssetParseError("UnityFS.blocks_info", file=source, offset=pos - 12, expected=">0", actual=(comp_size, uncomp_size))
        blocks_offset = ((pos + 15) & ~15) if version >= 7 else pos
        if blocks_offset + comp_size > len(mv):
            raise AssetParseError(
                "UnityFS.blocks_bounds",
                file=source,
                offset=blocks_offset,
                expected=f"<={len(mv)}",
                actual=blocks_offset + comp_size,
            )
        return {
            "version": version,
            "unity_version": unity_version,
            "unity_revision": unity_revision,
            "size": archive_size,
            "blocks_info_compressed": comp_size,
            "blocks_info_uncompressed": uncomp_size,
            "flags": flags,
            "compression_mode": flags & 0x3F,
            "header_size": pos,
            "blocks_info_offset": blocks_offset,
        }


class ManifestParser:
    """Parses and serializes `AssetBundleInfo` MessagePack manifests using generated definitions."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()

    def parse_bytes(self, data: bytes, *, source: str | Path = "<manifest>") -> AssetBundleInfo:
        if not data:
            raise AssetParseError("AssetBundleInfo.empty", file=source, offset=0, expected="MessagePack map", actual=0)
        try:
            doc = msgpack.unpackb(data, raw=False, strict_map_key=False)
        except Exception as exc:
            raise AssetParseError("AssetBundleInfo.msgpack", file=source, offset=0, expected="valid MessagePack", actual=str(exc)) from exc
        if not isinstance(doc, dict):
            raise AssetParseError("AssetBundleInfo.root", file=source, offset=0, expected="dict", actual=type(doc).__name__)
        for req in self.cfg.raw["formats"]["manifest"]["top_keys"]:
            if req not in doc:
                raise AssetParseError("AssetBundleInfo.key", file=source, offset=0, expected=req, actual=sorted(doc.keys()))
        bundles_raw = doc["bundles"]
        if not isinstance(bundles_raw, dict):
            raise AssetParseError("AssetBundleInfo.bundles", file=source, offset=0, expected="dict", actual=type(bundles_raw).__name__)

        parsed_bundles: dict[str, AssetBundleElement] = {}
        for key, entry in bundles_raw.items():
            if not isinstance(entry, dict):
                raise AssetParseError("AssetBundleElement.type", file=source, expected="dict", actual=type(entry).__name__)
            bname = str(entry.get("bundleName") or key)
            fsize = int(entry.get("fileSize", 0))
            if fsize < 0:
                raise AssetParseError("AssetBundleElement.fileSize", file=source, expected=">=0", actual=fsize)
            exp_dir, exp_file = resolve_store_relpath(bname, self.cfg)
            c_dir = str(entry.get("cacheDirectoryName", ""))
            c_file = str(entry.get("cacheFileName", ""))
            if c_file and c_file != exp_file:
                raise AssetParseError("AssetBundleElement.cacheFileName", file=source, expected=exp_file, actual=c_file)
            if c_dir and c_dir != exp_dir:
                raise AssetParseError("AssetBundleElement.cacheDirectoryName", file=source, expected=exp_dir, actual=c_dir)
            parsed_bundles[bname] = AssetBundleElement(
                bundleName=bname,
                cacheFileName=c_file or exp_file,
                cacheDirectoryName=c_dir or exp_dir,
                hash=str(entry.get("hash", "")),
                category=str(entry.get("category", "")),
                crc=int(entry.get("crc", 0)),
                fileSize=fsize,
                dependencies=[str(d) for d in (entry.get("dependencies") or [])],
                paths=[str(p) for p in (entry.get("paths") or [])],
                isBuiltin=bool(entry.get("isBuiltin", False)),
                isRelocate=bool(entry.get("isRelocate", False)),
            )

        return AssetBundleInfo(version=str(doc["version"]), bundles=parsed_bundles)

    def serialize_bytes(self, info: AssetBundleInfo) -> bytes:
        payload = {
            "version": info.version,
            "bundles": {
                k: {
                    "bundleName": el.bundleName,
                    "cacheFileName": el.cacheFileName,
                    "cacheDirectoryName": el.cacheDirectoryName,
                    "hash": el.hash,
                    "category": el.category,
                    "crc": el.crc,
                    "fileSize": el.fileSize,
                    "dependencies": list(el.dependencies),
                    "paths": list(el.paths),
                    "isBuiltin": el.isBuiltin,
                    "isRelocate": el.isRelocate,
                }
                for k, el in info.bundles.items()
            },
        }
        return msgpack.packb(payload, use_bin_type=True)


class MasterDataCodec:
    """AES-128-CBC + MessagePack master data decryptor, encryptor, and table normalizer."""

    def __init__(self, cfg: GameConfig | None = None, *, key: bytes | None = None, iv: bytes | None = None) -> None:
        self.cfg = cfg or load_game_config()
        mcfg = self.cfg.raw["formats"]["master_data"]
        self.block_size = int(mcfg["block_size"])
        self._key = key
        self._iv = iv
        self._key_env = str(mcfg["key_env"])
        self._iv_env = str(mcfg["iv_env"])
        self.archive_name = str(MasterDataConstants.temp)
        self.version_name = str(MasterDataConstants.VERSION_DATA_NAME)
        self.snippets_subdir = str(MasterDataConstants.snippetPath)

    def _cipher(self) -> Cipher:
        key = self._key or self.cfg.require_secret_bytes(self._key_env, self.block_size)
        iv = self._iv or self.cfg.require_secret_bytes(self._iv_env, self.block_size)
        return Cipher(algorithms.AES(key), modes.CBC(iv))

    def decrypt_bytes(self, cipher_bytes: bytes, *, source: str | Path = "<master>") -> bytes:
        if len(cipher_bytes) == 0 or (len(cipher_bytes) % self.block_size) != 0:
            raise AssetParseError(
                "MasterData.ciphertext_len",
                file=source,
                offset=0,
                expected=f"positive multiple of {self.block_size}",
                actual=len(cipher_bytes),
            )
        dec = self._cipher().decryptor()
        plain = dec.update(cipher_bytes) + dec.finalize()
        pad = plain[-1]
        if pad < 1 or pad > self.block_size or plain[-pad:] != bytes([pad]) * pad:
            raise AssetParseError(
                "MasterData.pkcs7_padding",
                file=source,
                offset=len(plain) - 1,
                expected=f"1..{self.block_size} uniform pad bytes",
                actual=pad,
            )
        return plain[:-pad]

    def encrypt_bytes(self, plain_bytes: bytes) -> bytes:
        pad = self.block_size - (len(plain_bytes) % self.block_size)
        enc = self._cipher().encryptor()
        return enc.update(plain_bytes + bytes([pad]) * pad) + enc.finalize()

    def decode_tables(self, cipher_bytes: bytes, *, source: str | Path = "<master>") -> dict[str, list[dict[str, Any]]]:
        plain = self.decrypt_bytes(cipher_bytes, source=source)
        try:
            doc = msgpack.unpackb(plain, raw=False, strict_map_key=False, use_list=False)
        except Exception as exc:
            raise AssetParseError("MasterData.msgpack", file=source, offset=0, expected="MessagePack map", actual=str(exc)) from exc
        if not isinstance(doc, dict):
            raise AssetParseError("MasterData.root_type", file=source, offset=0, expected="dict", actual=type(doc).__name__)
        return {str(name): self._normalize_rows(tbl) for name, tbl in doc.items()}

    @classmethod
    def _to_jsonable(cls, val: Any) -> Any:
        if isinstance(val, tuple):
            return [cls._to_jsonable(v) for v in val]
        if isinstance(val, dict):
            return {str(k): cls._to_jsonable(v) for k, v in val.items()}
        return val

    @classmethod
    def _normalize_rows(cls, table: Any) -> list[Any]:
        if table is None:
            return []
        if isinstance(table, dict):
            items = sorted(table.items(), key=lambda kv: (str(type(kv[0])), str(kv[0])))
            return [cls._to_jsonable(v) for _, v in items]
        if isinstance(table, tuple):
            rows = [cls._to_jsonable(v) for v in table]
            # Flatten paged tables such as costume2ds (`[[row, ...], ...]`)
            if rows and all(isinstance(r, list) for r in rows):
                return [item for page in rows for item in page]
            return rows
        return [cls._to_jsonable(table)]


class CriAcbParser:
    """Pure-Python CRI `@UTF` ACB + `AFS2` (AWB) + `HCA` stream header parser & validator."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()
        self.utf_magic = str(self.cfg.raw["formats"]["audio"]["acb_magic_ascii"]).encode("ascii")

    def parse_acb_bytes(self, data: bytes, *, source: str | Path = "<acb>") -> dict[str, Any]:
        if len(data) < 32 or data[:4] != self.utf_magic:
            raise AssetParseError("CRI_ACB.magic", file=source, offset=0, expected=self.utf_magic, actual=data[:4])
        table_size = struct.unpack_from(">I", data, 4)[0]
        if table_size + 8 > len(data):
            raise AssetParseError("CRI_ACB.table_size", file=source, offset=4, expected=len(data) - 8, actual=table_size)
        encoding_type = data[8]
        rows_offset = struct.unpack_from(">H", data, 10)[0] + 8
        strings_offset = struct.unpack_from(">I", data, 12)[0] + 8
        binary_offset = struct.unpack_from(">I", data, 16)[0] + 8
        table_name_off = struct.unpack_from(">I", data, 20)[0]
        num_columns, row_width, num_rows = struct.unpack_from(">HHI", data, 24)

        for label, off in (("rows_offset", rows_offset), ("strings_offset", strings_offset), ("binary_offset", binary_offset)):
            if off > len(data):
                raise AssetParseError(f"CRI_ACB.{label}", file=source, offset=off, expected=f"<={len(data)}", actual=off)

        str_end = data.find(0, strings_offset + table_name_off)
        table_name = (
            data[strings_offset + table_name_off : str_end].decode("utf-8", "replace")
            if str_end > strings_offset + table_name_off
            else ""
        )

        # Locate embedded AFS2 archive inside binary region
        afs2_pos = data.find(b"AFS2", binary_offset)
        awb_info: dict[str, Any] | None = None
        hca_info: dict[str, Any] | None = None
        if afs2_pos >= 0 and afs2_pos + 16 <= len(data):
            ver_byte, offset_size, id_size = data[afs2_pos + 4], data[afs2_pos + 5], data[afs2_pos + 6]
            subfile_count = struct.unpack_from("<I", data, afs2_pos + 8)[0]
            alignment = struct.unpack_from("<H", data, afs2_pos + 12)[0]
            ids_end = afs2_pos + 16 + subfile_count * id_size
            awb_info = {
                "offset": afs2_pos,
                "version": ver_byte,
                "subfile_count": subfile_count,
                "alignment": alignment,
            }
            if subfile_count > 0 and offset_size in (2, 4) and ids_end + (subfile_count + 1) * offset_size <= len(data):
                fmt_ch = "<H" if offset_size == 2 else "<I"
                raw_off0 = struct.unpack_from(fmt_ch, data, ids_end)[0]
                raw_off1 = struct.unpack_from(fmt_ch, data, ids_end + offset_size)[0]
                align = max(alignment, 1)
                start0 = afs2_pos + ((raw_off0 + align - 1) // align) * align if raw_off0 % align else afs2_pos + raw_off0
                end0 = afs2_pos + raw_off1
                if start0 < end0 <= len(data):
                    hca_info = self.parse_hca_header(data[start0 : min(end0, start0 + 128)], source=source, base_offset=start0)

        return {
            "magic": self.utf_magic.decode("ascii"),
            "file_size": len(data),
            "table_size": table_size,
            "encoding_type": encoding_type,
            "table_name": table_name,
            "num_columns": num_columns,
            "row_width": row_width,
            "num_rows": num_rows,
            "awb": awb_info,
            "hca": hca_info,
        }

    @staticmethod
    def parse_hca_header(buf: bytes, *, source: str | Path = "<hca>", base_offset: int = 0) -> dict[str, Any]:
        if len(buf) < 16:
            raise AssetParseError("HCA.size", file=source, offset=base_offset, expected=">=16", actual=len(buf))
        unmasked = bytes(b & 0x7F for b in buf[:4])
        if unmasked != b"HCA\x00":
            raise AssetParseError("HCA.magic", file=source, offset=base_offset, expected=b"HCA\x00", actual=unmasked)
        ver = struct.unpack_from(">H", buf, 4)[0]
        data_offset = struct.unpack_from(">H", buf, 6)[0]
        # Scan chunks (`fmt\0`) up to min(len(buf), data_offset)
        pos = 8
        limit = min(len(buf), data_offset)
        channels = sample_rate = block_count = 0
        while pos + 4 <= limit:
            tag = bytes(b & 0x7F for b in buf[pos : pos + 4])
            if tag == b"fmt\x00" and pos + 16 <= limit:
                channels = buf[pos + 4]
                sample_rate = (buf[pos + 5] << 16) | (buf[pos + 6] << 8) | buf[pos + 7]
                block_count = struct.unpack_from(">I", buf, pos + 8)[0]
                break
            pos += 4
        if sample_rate <= 0 or channels <= 0:
            raise AssetParseError("HCA.fmt", file=source, offset=base_offset + 8, expected="valid fmt chunk", actual=(channels, sample_rate))
        total_samples = block_count * 1024
        duration_sec = round(total_samples / float(sample_rate), 4)
        return {
            "version_hex": f"0x{ver:04X}",
            "header_size": data_offset,
            "channels": channels,
            "sample_rate": sample_rate,
            "block_count": block_count,
            "sample_count": total_samples,
            "duration_sec": duration_sec,
        }


class CriUsmParser:
    """CRI USM (`CRID` / `@SFV`) parser and MPEG elementary stream extractor."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()
        vcfg = self.cfg.raw["formats"]["video_2d_mv"]
        self.file_magic = str(vcfg["magic_ascii"]).encode("ascii")
        self.video_magic = str(vcfg["video_chunk_magic_ascii"]).encode("ascii")
        self.frame_header_size = int(vcfg["cri_frame_header_size"])
        self.mpeg_prefix = bytes.fromhex(str(vcfg["mpeg_start_prefix_hex"]))
        self.mpeg_codes = {int(c) for c in vcfg["mpeg_frame_codes"]}

    def parse_usm(self, data: bytes, *, source: str | Path = "<usm>") -> tuple[dict[str, Any], bytes]:
        if len(data) < 32 or data[:4] != self.file_magic:
            raise AssetParseError("CRI_USM.magic", file=source, offset=0, expected=self.file_magic, actual=data[:4])
        pos = 0
        chunk_counts: dict[str, int] = {}
        video_frames = 0
        elementary = bytearray()

        while pos + 8 <= len(data):
            fourcc_raw = data[pos : pos + 4]
            try:
                fourcc = fourcc_raw.decode("ascii")
            except UnicodeDecodeError as exc:
                raise AssetParseError("CRI_USM.chunk_fourcc", file=source, offset=pos, expected="ASCII FourCC", actual=fourcc_raw) from exc
            chunk_size = struct.unpack_from(">I", data, pos + 4)[0]
            payload_start = pos + 8
            payload_end = payload_start + chunk_size
            if payload_end > len(data):
                raise AssetParseError("CRI_USM.chunk_bounds", file=source, offset=pos + 4, expected=f"<={len(data) - payload_start}", actual=chunk_size)
            chunk_counts[fourcc] = chunk_counts.get(fourcc, 0) + 1

            if fourcc_raw == self.video_magic and chunk_size >= self.frame_header_size + 4:
                data_off = struct.unpack_from(">H", data, payload_start + 2)[0]
                pad_size = struct.unpack_from(">H", data, payload_start + 4)[0]
                payload_type = data[payload_start + 9]
                body_start = payload_start + data_off
                body_end = payload_end - pad_size
                if payload_type == 0 and body_start + 4 <= body_end:
                    body = data[body_start:body_end]
                    if body[:3] == self.mpeg_prefix and body[3] in self.mpeg_codes:
                        elementary.extend(body)
                        video_frames += 1

            pos = payload_end

        if not elementary:
            raise AssetParseError("CRI_USM.video_stream", file=source, offset=0, expected=">=1 MPEG @SFV payload", actual=0)

        meta = {
            "magic": self.file_magic.decode("ascii"),
            "file_size": len(data),
            "chunk_counts": chunk_counts,
            "video_payload_chunks": video_frames,
            "elementary_bytes": len(elementary),
        }
        return meta, bytes(elementary)


class Live2DMocParser:
    """Validates and parses Cubism `.moc3` binary headers and `.model3` JSON metadata."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()
        self.magic = str(self.cfg.raw["formats"]["live2d"]["moc_magic_ascii"]).encode("ascii")

    def parse_moc3_header(self, data: bytes, *, source: str | Path = "<moc3>") -> dict[str, Any]:
        if len(data) < 64 or data[:4] != self.magic:
            raise AssetParseError("Live2D_MOC3.magic", file=source, offset=0, expected=self.magic, actual=data[:4])
        version = data[4]
        is_big_endian = bool(data[5])
        if version < 1 or version > 5:
            raise AssetParseError("Live2D_MOC3.version", file=source, offset=4, expected="1..5", actual=version)
        section_table_offset = struct.unpack_from(">I" if is_big_endian else "<I", data, 64)[0] if len(data) >= 68 else 0
        if section_table_offset >= len(data):
            raise AssetParseError("Live2D_MOC3.section_offset", file=source, offset=64, expected=f"<{len(data)}", actual=section_table_offset)
        return {
            "magic": self.magic.decode("ascii"),
            "version": int(version),
            "big_endian": is_big_endian,
            "byte_length": len(data),
            "first_section_ptr": int(section_table_offset),
        }
