"""Read-only checks outside the timed SFTP transfers."""
import base64
import hashlib
import json
import os
import re
import shutil
import sys

name = json.loads(base64.b64decode(sys.argv[1])).get("file")
home = os.path.expanduser("~")
if name is None:
    client, _, server, _ = os.environ["SSH_CONNECTION"].split()
    result = dict(client=client, server=server, free=shutil.disk_usage(home).free)
else:
    if not re.fullmatch(r"\.frame-bench-[0-9a-f]{32}/sample\.bin", name):
        raise ValueError("Invalid benchmark file")
    digest = hashlib.sha256()
    with open(os.path.join(home, name), "rb") as stream:
        while chunk := stream.read(1024 * 1024):
            digest.update(chunk)
    result = dict(hash=digest.hexdigest())
print(json.dumps(result))
