"""Create one synthetic ZIP64 entry >2 GiB with bounded memory and tiny disk input.

The nested file is a genuine ZIP containing inert zero bytes, not a BIM model.
The outer DEFLATE stream is small. No source/user files are read.
"""
import hashlib
import io
import json
from pathlib import Path
import sys
import zipfile


class DigestWriter:
    def __init__(self, stream):
        self.stream, self.position, self.digest = stream, 0, hashlib.sha256()

    def write(self, data):
        self.digest.update(data)
        written = self.stream.write(data)
        self.position += written
        return written

    def tell(self):
        return self.position

    def seek(self, *args):
        raise io.UnsupportedOperation('stream only')

    def flush(self):
        self.stream.flush()


directory = Path(sys.argv[1]).resolve()
directory.mkdir(parents=True, exist_ok=True)
outer = directory / 'large-outer.zip'
if outer.exists():
    raise ValueError('Use a fresh fixture directory')
payload_size = 2 * 1024**3 + 17
with zipfile.ZipFile(outer, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=1, allowZip64=True) as archive:
    with archive.open('large-model.zip', 'w', force_zip64=True) as target:
        digest_writer = DigestWriter(target)
        with zipfile.ZipFile(digest_writer, 'w', compression=zipfile.ZIP_STORED, allowZip64=True) as inner:
            with inner.open('inert-zeros.bin', 'w', force_zip64=True) as payload:
                zeros = bytes(1024 * 1024)
                remaining = payload_size
                while remaining:
                    count = min(remaining, len(zeros))
                    payload.write(zeros[:count])
                    remaining -= count
        expected = {'entryBytes': digest_writer.position, 'entrySha256': digest_writer.digest.hexdigest(),
                    'payloadBytes': payload_size, 'source': 'Synthetic inert nested ZIP64; no BIM geometry or user model'}
expected['outerBytes'] = outer.stat().st_size
(directory / 'fixture.json').write_text(json.dumps(expected, indent=2), encoding='utf-8')
print('LARGE_NATIVE_FIXTURE READY')
