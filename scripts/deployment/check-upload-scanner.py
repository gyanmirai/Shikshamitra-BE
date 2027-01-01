"""Probe the API replica's loopback ClamAV listener using a harmless synthetic file."""

import os
import socket
import struct
import sys


def check(port):
    data = b"ShikshaMitra synthetic upload readiness check"
    expected = b"stream: OK\0"
    with socket.create_connection(("127.0.0.1", port), timeout=3) as client:
        client.sendall(b"zINSTREAM\0" + struct.pack("!I", len(data)) + data + bytes(4))
        with client.makefile("rb") as stream:
            if stream.read(len(expected)) != expected:
                raise ValueError("Scanner did not confirm a clean upload")


if __name__ == "__main__":
    try:
        check(int(os.environ.get("UploadScanning__Port", "3310")))
    except (OSError, ValueError, OverflowError):
        sys.exit("Upload scanner unavailable or unexpected verdict. Hold rollout.")
    print("Local scanner accepted a synthetic stream.")
