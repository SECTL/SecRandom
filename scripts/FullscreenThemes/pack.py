"""Pack a flat directory of SecRandom animation sources into a reproducible ZIP."""
import argparse
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    files = [args.source / 'manifest.json', *sorted(args.source.glob('*.js'))]
    with ZipFile(args.output, 'w') as archive:
        for file in files:
            archive.writestr(ZipInfo(file.name), file.read_bytes(), compress_type=ZIP_DEFLATED)


if __name__ == '__main__':
    main()
