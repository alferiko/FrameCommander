"""One bounded memory-to-memory transfer on the authenticated SSH path."""
import base64
import contextlib
import json
import os
import signal
import socket
import sys
import time
from concurrent.futures import ThreadPoolExecutor


def transfer(conn, upload, seconds):
    if conn.recv(1) != b"G":
        raise ValueError("Missing start")
    total = 0
    if upload:
        buf = bytearray(128 * 1024)
        while chunk := conn.recv_into(buf):
            total += chunk
    else:
        block = os.urandom(128 * 1024)
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            conn.sendall(block)
            total += len(block)
    conn.shutdown(socket.SHUT_WR)
    return total


def main(opts):
    seconds, streams, upload = opts["seconds"], opts["streams"], opts["upload"]
    if seconds not in (3, 5, 10, 15, 30) or streams not in (1, 2, 4) or type(upload) is not bool:
        raise ValueError("Invalid benchmark options")
    client, _, server, _ = os.environ["SSH_CONNECTION"].split()
    signal.alarm(seconds + 20)
    with contextlib.ExitStack() as stack:
        conns = []
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
            listener.bind((server, 0))
            listener.listen(streams)
            listener.settimeout(8)
            # One disposable ticket per stream, supplied to Commander over SSH.
            tickets = [os.urandom(32) for _ in range(streams)]
            print(json.dumps(dict(port=listener.getsockname()[1],
                                  tickets=[t.hex() for t in tickets])), flush=True)
            for ticket in tickets:
                conn, addr = listener.accept()
                stack.enter_context(conn)
                conn.settimeout(5)
                if addr[0] != client or conn.recv(32, socket.MSG_WAITALL) != ticket:
                    raise ValueError("Unexpected peer")
                conns.append(conn)
                conn.sendall(b"R")
        # The listener is closed before the first byte of test traffic.
        with ThreadPoolExecutor(max_workers=streams) as pool:
            jobs = [pool.submit(transfer, conn, upload, seconds) for conn in conns]
            counts = [job.result() for job in jobs]
    print(json.dumps(counts), flush=True)


if __name__ == "__main__":
    main(json.loads(base64.b64decode(sys.argv[1])))
