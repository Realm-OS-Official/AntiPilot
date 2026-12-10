from __future__ import annotations

import sys

from .mcp_server import run_mcp_stdio


def main() -> int:
    args = sys.argv[1:]
    if "--mcp" in args:
        return run_mcp_stdio()

    from .app import run_gui

    start_tray = "--tray" in args
    return run_gui(start_tray=start_tray)


if __name__ == "__main__":
    raise SystemExit(main())
