import argparse
import multiprocessing
import sys

from .protocol import ProtocolError, Session, open_pipe, serve


def main():
    parser = argparse.ArgumentParser(description="NeveMedia local AI worker v1")
    parser.add_argument("--pipe", required=True)
    parser.add_argument("--token", required=True)
    args = parser.parse_args()
    try:
        Session(args.token)
        with open_pipe(args.pipe) as stream:
            return serve(stream, args.token)
    except (OSError, ProtocolError):
        # Do not print command line, token, path or media content.
        print("AI worker: control pipe unavailable or handshake rejected.", file=sys.stderr)
        return 2


if __name__ == "__main__":
    multiprocessing.freeze_support()
    raise SystemExit(main())
