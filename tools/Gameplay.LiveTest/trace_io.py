"""Read live JSONL and opt-in, lossless post-run archives through one path."""
import gzip
import hashlib
import shutil


def trace_path(path):
    archive = path.with_suffix('.jsonl.gz')
    return archive if not path.exists() and archive.exists() else path


def lines(path):
    source = trace_path(path)
    if source.is_file():
        opener = gzip.open if source.suffix == '.gz' else open
        with opener(source, 'rt', encoding='utf-8-sig', errors='replace') as stream:
            yield from stream


def compress(folder):
    saved = 0
    for name in ('events', 'client-events', 'client2-events'):
        source = folder / (name + '.jsonl')
        if not source.is_file() or not source.stat().st_size:
            continue
        dest = source.with_suffix('.jsonl.gz')
        tmp = dest.with_suffix('.gz.tmp')
        with source.open('rb') as raw, gzip.open(tmp, 'wb', compresslevel=3) as out:
            shutil.copyfileobj(raw, out)
        with source.open('rb') as raw, gzip.open(tmp, 'rb') as check:
            if hashlib.file_digest(raw, 'sha256').digest() != hashlib.file_digest(check, 'sha256').digest():
                raise OSError('Trace archive verification failed')
        tmp.replace(dest)
        saved += source.stat().st_size - dest.stat().st_size
        source.unlink()
    return saved
