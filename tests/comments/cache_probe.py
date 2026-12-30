"""Measure repeated fresh CLI calls and a pinned stdio MCP session. No cache files."""
from __future__ import annotations

import json
from pathlib import Path
import sys
import time

HERE = Path(__file__).resolve()
sys.path.insert(0, str(HERE.parents[2] / "tools" / "set-comments"))
import comments as api


def worker(argv):
    # Instrument the real reader entry point in a child process. Keep protocol
    # stdout intact. Aggregate counters go to the private stderr pipe on exit.
    load, read, serve, query = json.loads, api.read_once, api.serve, api.Snapshot.query
    counters = dict(fileReads=0, snapshotDecodes=0, commentsDecodes=0, rpcDecodes=0)
    measurements = []
    rpc = False

    def loads(*args, **kwargs):
        value = load(*args, **kwargs)
        if rpc:
            counters["rpcDecodes"] += 1
        elif value["format"] == api.VIEW:
            counters["snapshotDecodes"] += 1
        elif value["format"] == api.COMMENTS:
            counters["commentsDecodes"] += 1
        return value

    def source(*args):
        result = read(*args)
        counters["fileReads"] += 1
        return result

    def stdio(*args):
        nonlocal rpc
        rpc = True
        return serve(*args)

    def measure(self, command, params):
        first = self.project_row.cache_info()
        start = time.perf_counter_ns()
        result = query(self, command, params)
        elapsed = time.perf_counter_ns() - start
        last = self.project_row.cache_info()
        measurements.append([command, elapsed, last.hits - first.hits, last.misses - first.misses, last.currsize])
        return result

    json.loads = loads
    api.read_once = source
    api.serve = stdio
    api.Snapshot.query = measure
    api.main(argv)
    sys.stderr.write(json.dumps([counters, measurements], separators=(",", ":")))


if __name__ == "__main__" and sys.argv[1:2] == ["--worker"]:
    try:
        worker(sys.argv[2:])
    except Exception:
        raise SystemExit(2)
    raise SystemExit(0)


import argparse
from collections import Counter
import subprocess


def require(ok):
    if not ok:
        raise ValueError("Reader or protocol mismatch")


def elapsed(start):
    return round((time.perf_counter_ns() - start) / 1e6, 4)


def benchmark(snapshot, comments, number=1, repeat=4):
    require(1 <= repeat <= 10 and 1 <= number <= 60)
    base = [sys.executable, "-I", "-B", "-X", "utf8", str(HERE), "--worker",
            "--snapshot", snapshot, "--comments", comments]
    cli, mcp = {}, {}
    payloads = {}
    identity = {}
    calls = ("summary", "detail")

    def record(target, command, milliseconds, payload, size):
        if command in payloads:
            require(payloads[command] == payload)
        else:
            data = json.loads(payload)
            current = {k: data[k] for k in ("code", "snapshot", "commentsSha256", "source")}
            require(not identity or identity == current)
            identity.update(current)
            payloads[command] = payload
        if command not in target:
            target[command] = dict(firstMs=milliseconds, nextMs=[], responseBytes=len(payload), wireBytes=[])
        else:
            target[command]["nextMs"].append(milliseconds)
        target[command]["wireBytes"].append(size)

    def attach(target, diagnostics):
        counts, measurements = json.loads(diagnostics)
        for command, ns, hits, misses, size in measurements:
            item = target[command]
            item.setdefault("queryMs", []).append(round(ns / 1e6, 4))
            item.setdefault("projectionHits", []).append(hits)
            item.setdefault("projectionMisses", []).append(misses)
            item.setdefault("cacheEntries", []).append(size)
        return counts

    totals = Counter()
    for command in calls:
        argv = [*base, command]
        if command == "detail":
            argv.extend(["--number", str(number)])
        for _ in range(repeat + 1):
            start = time.perf_counter_ns()
            p = subprocess.run(argv, capture_output=True, timeout=120, check=True)
            record(cli, command, elapsed(start), p.stdout.rstrip(b"\r\n"), len(p.stdout))
            totals.update(attach(cli, p.stderr))
    cli["counts"] = dict(totals)

    request_id = 0
    start = time.perf_counter_ns()
    proc = subprocess.Popen([*base, "serve"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    try:
        def send(method, params, notify=False):
            nonlocal request_id
            msg = dict(jsonrpc="2.0", method=method, params=params)
            if not notify:
                request_id += 1
                msg["id"] = request_id
            request = api.compact(msg).encode("utf-8") + b"\n"
            begin = time.perf_counter_ns()
            proc.stdin.write(request)
            proc.stdin.flush()
            if notify:
                return
            line = proc.stdout.readline(128 * 1024)
            duration = elapsed(begin)
            reply = json.loads(line)
            require(reply["id"] == request_id and "result" in reply)
            return reply["result"], duration, len(line)

        send("initialize", dict(protocolVersion=api.PROTOCOL, capabilities={},
                                clientInfo=dict(name="local-probe", version="1")))
        send("notifications/initialized", {}, True)
        mcp["startupMs"] = elapsed(start)
        for command in calls:
            args = dict(number=number) if command == "detail" else {}
            for _ in range(repeat + 1):
                result, duration, length = send("tools/call", dict(name=api.PREFIX + command, arguments=args))
                require(result["isError"] is False)
                record(mcp, command, duration, result["content"][0]["text"].encode("utf-8"), length)
        remaining, diagnostics = proc.communicate(timeout=30)
        require(not remaining and proc.returncode == 0)
        mcp["counts"] = attach(mcp, diagnostics)
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()
        for stream in (proc.stdin, proc.stdout, proc.stderr):
            stream.close()
    return dict(**identity, number=number, runsPerCommand=repeat + 1, cli=cli, mcp=mcp, responsesEqual=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--snapshot", required=True)
    parser.add_argument("--comments", required=True)
    parser.add_argument("--number", type=int, default=1)
    parser.add_argument("--repeat", type=int, default=4, help="Additional calls per method, from 1 to 10.")
    args = parser.parse_args()
    try:
        result = benchmark(args.snapshot, args.comments, args.number, args.repeat)
    except (KeyError, TypeError, ValueError, OSError, subprocess.SubprocessError):
        raise SystemExit("Probe failed. Verify that both fixed inputs match and the comment number exists.") from None
    print(api.compact(result))


if __name__ == "__main__":
    main()
