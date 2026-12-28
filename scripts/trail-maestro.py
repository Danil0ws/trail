#!/usr/bin/env python3
"""Optional external Maestro backend: trail-maestro.py doctor | run FLOW [--device ID] [--env K=V ...]

Maestro is never bundled or linked. Install it from its official source and
point TRAIL_MAESTRO_BIN at it when it is not on PATH. Arguments are passed as
an argv array, never through a shell. Only explicit --env values plus a small
system allowlist reach the subprocess.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys

ALLOWLIST = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "JAVA_HOME", "ANDROID_HOME", "ANDROID_SDK_ROOT")


def maestro_bin():
    configured = os.environ.get("TRAIL_MAESTRO_BIN", "maestro")
    found = shutil.which(configured) if os.sep not in configured else configured
    if not found or not Path(found).is_file():
        raise SystemExit(
            "Maestro not found. Install it from https://maestro.mobile.dev "
            "or set TRAIL_MAESTRO_BIN to its executable."
        )
    return found


def clean_env(extra):
    env = {name: os.environ[name] for name in ALLOWLIST if name in os.environ}
    env.update(extra)
    return env


def run_maestro(arguments, extra_env=None, timeout=None):
    if timeout is None:
        timeout = int(os.environ.get("TRAIL_MAESTRO_TIMEOUT_SECS", "600"))
    try:
        return subprocess.run(
            [maestro_bin(), *arguments],
            env=clean_env(extra_env or {}),
            timeout=timeout,
            check=False,
        ).returncode
    except subprocess.TimeoutExpired:
        print(f"Maestro timed out after {timeout}s", file=sys.stderr)
        return 124


def doctor():
    print(f"maestro: {maestro_bin()}")
    code = run_maestro(["--version"], timeout=30)
    java = shutil.which("java")
    print(f"java: {java or 'not found (Maestro needs Java 17+)'}")
    if java:
        subprocess.run([java, "-version"], env=clean_env({}), check=False)
    return code


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("doctor")
    run = sub.add_parser("run")
    run.add_argument("flow")
    run.add_argument("--device")
    run.add_argument("--env", action="append", default=[], metavar="KEY=VALUE")
    args = parser.parse_args(argv)
    if args.command == "doctor":
        return doctor()
    flow = Path(args.flow)
    if not flow.is_file():
        parser.error(f"flow file not found: {flow}")
    extra = {}
    for item in args.env:
        if "=" not in item:
            parser.error(f"--env expects KEY=VALUE, got: {item}")
        key, value = item.split("=", 1)
        extra[key] = value
    arguments = ["test"]
    if args.device:
        arguments += ["--device", args.device]
    for key, value in extra.items():
        arguments += ["--env", f"{key}={value}"]
    arguments.append(str(flow))
    return run_maestro(arguments, extra)


if __name__ == "__main__":
    raise SystemExit(main())
